using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using HytaleQA.Core.Models;
using HytaleQA.Core.Rules;

namespace HytaleQA.Core.Reporting;

public static class ReportWriters
{
    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string ToJson(ValidationReport report) =>
        JsonSerializer.Serialize(report, PrettyJson);

    public static string ToJson(LogAnalysisReport report) =>
        JsonSerializer.Serialize(report, PrettyJson);

    public static string ToMarkdown(ValidationReport report, QualityGateOptions? gateOptions = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# HytaleQA {report.TargetKind} Report");
        sb.AppendLine();
        sb.AppendLine($"- **Target:** `{report.TargetPath}`");
        sb.AppendLine($"- **Gate status:** `{report.GateStatus(gateOptions)}`");
        sb.AppendLine($"- **Files scanned:** {report.FilesScanned}");
        sb.AppendLine($"- **Duration:** {report.DurationMs} ms");
        sb.AppendLine($"- **Findings:** {report.ErrorCount} error(s), {report.WarningCount} warning(s), {report.InfoCount} info");
        sb.AppendLine();

        if (report.Issues.Count == 0)
        {
            sb.AppendLine("All checks passed with zero issues.");
            return sb.ToString();
        }

        sb.AppendLine("| Severity | Rule | File | Message |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var issue in report.Issues)
        {
            var loc = issue.Line is int ln ? $"{issue.FilePath}:{ln}" : issue.FilePath;
            var safeMsg = issue.Message.Replace("|", "\\|");
            sb.AppendLine($"| {issue.Severity} | `{issue.RuleId}` | `{loc}` | {safeMsg} |");
        }

        return sb.ToString();
    }

    public static string ToSarif(ValidationReport report)
    {
        var usedRuleIds = report.Issues
            .Select(i => i.RuleId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var rules = usedRuleIds.Select(id =>
        {
            var desc = RuleCatalog.All.TryGetValue(id, out var meta)
                ? meta.ShortDescription
                : id;
            return new
            {
                id,
                shortDescription = new { text = desc }
            };
        });

        var results = report.Issues.Select(issue => new
        {
            ruleId = issue.RuleId,
            level = issue.Severity switch
            {
                IssueSeverity.Error => "error",
                IssueSeverity.Warning => "warning",
                _ => "note"
            },
            message = new { text = issue.Message },
            locations = new[]
            {
                new
                {
                    physicalLocation = new
                    {
                        artifactLocation = new { uri = issue.FilePath.Replace('\\', '/') },
                        region = issue.Line is int ln ? new { startLine = Math.Max(1, ln) } : null
                    }
                }
            }
        });

        var sarif = new Dictionary<string, object>
        {
            ["$schema"] = "https://json.schemastore.org/sarif-2.1.0.json",
            ["version"] = "2.1.0",
            ["runs"] = new[]
            {
                new
                {
                    tool = new
                    {
                        driver = new
                        {
                            name = "HytaleQA",
                            version = "0.1.0",
                            informationUri = "https://github.com/HenriqueRicieri/HytaleQA",
                            rules
                        }
                    },
                    results
                }
            }
        };

        return JsonSerializer.Serialize(sarif, new JsonSerializerOptions { WriteIndented = true });
    }

    public static string ToJUnitXml(ValidationReport report)
    {
        var suiteName = $"HytaleQA.{report.TargetKind}";
        var grouped = report.Issues
            .GroupBy(i => i.FilePath, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var testCases = new List<XElement>();
        if (grouped.Count == 0)
        {
            testCases.Add(new XElement("testcase",
                new XAttribute("classname", suiteName),
                new XAttribute("name", "all-checks")));
        }
        else
        {
            foreach (var group in grouped)
            {
                foreach (var issue in group)
                {
                    var tc = new XElement("testcase",
                        new XAttribute("classname", $"{suiteName}.{issue.Category}"),
                        new XAttribute("name", $"{issue.RuleId} ({issue.FilePath})"));

                    if (issue.Severity == IssueSeverity.Error)
                    {
                        tc.Add(new XElement("failure",
                            new XAttribute("type", issue.RuleId),
                            new XAttribute("message", issue.Message),
                            issue.Suggestion ?? issue.Message));
                    }
                    else if (issue.Severity == IssueSeverity.Warning)
                    {
                        tc.Add(new XElement("system-out", $"[WARNING] {issue.Message}"));
                    }

                    testCases.Add(tc);
                }
            }
        }

        var suite = new XElement("testsuite",
            new XAttribute("name", suiteName),
            new XAttribute("tests", testCases.Count),
            new XAttribute("failures", report.ErrorCount),
            new XAttribute("errors", 0),
            new XAttribute("time", (report.DurationMs / 1000.0).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)),
            testCases);

        var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), new XElement("testsuites", suite));
        using var sw = new StringWriter();
        doc.Save(sw);
        return sw.ToString();
    }
}
