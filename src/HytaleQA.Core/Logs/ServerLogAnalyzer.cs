using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using HytaleQA.Core.Models;
using HytaleQA.Core.Rules;

namespace HytaleQA.Core.Logs;

public sealed partial class ServerLogAnalyzer
{
    [GeneratedRegex(@"^\[(?<ts>[^\]]+)\]\s+\[(?<lvl>INFO|WARN|WARNING|ERROR|SEVERE|FATAL|DEBUG|TRACE)\]\s+\[(?<ctx>[^\]]+)\]:\s*(?<msg>.*)$")]
    private static partial Regex LegacyBracketLogRegex();

    [GeneratedRegex(@"^\[(?<ts>\d{4}/\d{2}/\d{2}\s+\d{2}:\d{2}:\d{2})\s+(?<lvl>INFO|WARN|WARNING|ERROR|SEVERE|FATAL|DEBUG|TRACE)\]\s+\[(?<ctx>[^\]]+)\]\s+(?<msg>.*)$")]
    private static partial Regex HytaleServerLogRegex();

    [GeneratedRegex(@"^(?<ts>\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}(?:\.\d+)?)\|(?<lvl>INFO|WARN|WARNING|ERROR|SEVERE|FATAL|DEBUG|TRACE)\|(?<ctx>[^|]*)\|(?<msg>.*)$")]
    private static partial Regex HytaleClientNLogRegex();

    [GeneratedRegex(@"(?:Starting Hytale Server version\s+|Booting up HytaleServer\s+-\s+Version:\s*|HytaleClient\s+v)(?<ver>[^\s,(]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ServerVersionRegex();

    [GeneratedRegex(@"(?:Loaded|Enabling|Plugin)\s+'(?<name>[^']+)'", RegexOptions.IgnoreCase)]
    private static partial Regex PluginNameRegex();

    [GeneratedRegex(@"^-\s+(?<name>[A-Za-z0-9_.-]+:[A-Za-z0-9_.-]+)\b")]
    private static partial Regex PluginManagerListRegex();

    [GeneratedRegex(@"(?<ex>[a-zA-Z0-9_$.]+(?:Exception|Error))\b")]
    private static partial Regex ExceptionTypeRegex();

    [GeneratedRegex(@"\s*\[CONTEXT\s+ratelimit_period=""[^""]*""\s*\]")]
    private static partial Regex FloggerRateLimitContextRegex();

    [GeneratedRegex(@"\$\$Lambda/0x[0-9a-fA-F]+@[0-9a-fA-F]+")]
    private static partial Regex LambdaAddressRegex();

    [GeneratedRegex(@"(?:\b\d+(?:\.\d+)?\s*(?:ms|us|ns)\b\s*)+")]
    private static partial Regex DurationTupleRegex();

    [GeneratedRegex(@"(?:0x[0-9a-fA-F]+|@[0-9a-fA-F]{6,}|\[[-]?\d+,\s*[-]?\d+\]|(?<![A-Za-z0-9_])-?\d+(?:\.\d+)?)")]
    private static partial Regex VariableTokenRegex();

    public LogAnalysisReport AnalyzeFile(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        Stream effectiveStream = filePath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
            ? new GZipStream(stream, CompressionMode.Decompress)
            : stream;

        using (effectiveStream)
        using (var reader = new StreamReader(effectiveStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            return AnalyzeReader(filePath, reader);
        }
    }

    public LogAnalysisReport AnalyzeText(string sourceName, string content)
    {
        using var reader = new StringReader(content);
        return AnalyzeReader(sourceName, reader);
    }

    private LogAnalysisReport AnalyzeReader(string sourceName, TextReader reader)
    {
        var analyzedUtc = DateTimeOffset.UtcNow;
        var sw = Stopwatch.StartNew();

        var entries = new List<LogEntry>();
        var totalLines = 0;
        LogEntry? current = null;
        List<string>? currentStack = null;

        void CommitCurrent()
        {
            if (current is not null)
            {
                entries.Add(current with { StackTrace = currentStack?.ToArray() ?? [] });
                current = null;
                currentStack = null;
            }
        }

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            totalLines++;
            if (TryParseLogLine(line, out var ts, out var level, out var ctx, out var msg))
            {
                CommitCurrent();
                current = new LogEntry(
                    totalLines,
                    ts,
                    level,
                    ctx,
                    msg,
                    []);
                currentStack = [];
            }
            else if (current is not null && !string.IsNullOrWhiteSpace(line))
            {
                currentStack!.Add(line.TrimEnd());
            }
        }

        CommitCurrent();

        string? serverVersion = null;
        var plugins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var infoCount = 0;
        var warnCount = 0;
        var errorCount = 0;
        var diagnostics = new List<LogDiagnostic>();
        var seenDiagnostics = new HashSet<string>(StringComparer.Ordinal);
        var clusterAccumulators = new Dictionary<string, ClusterAccumulator>(StringComparer.Ordinal);

        foreach (var entry in entries)
        {
            switch (entry.Level)
            {
                case "INFO":
                    infoCount++;
                    break;
                case "WARN":
                    warnCount++;
                    break;
                case "ERROR":
                    errorCount++;
                    break;
            }

            if (serverVersion is null)
            {
                var verMatch = ServerVersionRegex().Match(entry.Message);
                if (verMatch.Success)
                {
                    serverVersion = verMatch.Groups["ver"].Value.TrimEnd('.');
                }
            }

            if (entry.Context.Contains("Plugin", StringComparison.OrdinalIgnoreCase) ||
                entry.Context.Contains("Mod", StringComparison.OrdinalIgnoreCase))
            {
                var plugMatch = PluginNameRegex().Match(entry.Message);
                if (plugMatch.Success)
                {
                    plugins.Add(plugMatch.Groups["name"].Value);
                }
                else
                {
                    var listMatch = PluginManagerListRegex().Match(entry.Message);
                    if (listMatch.Success)
                    {
                        plugins.Add(listMatch.Groups["name"].Value);
                    }
                }
            }

            DetectDiagnostics(entry, diagnostics, seenDiagnostics);

            if (entry.Level == "ERROR")
            {
                var exType = ExtractExceptionType(entry);
                var normalizedMsg = NormalizeErrorMessage(entry.Message);
                var fingerprint = $"{entry.Context}|{exType}|{normalizedMsg}";

                if (!clusterAccumulators.TryGetValue(fingerprint, out var acc))
                {
                    acc = new ClusterAccumulator(
                        fingerprint,
                        entry.Context,
                        exType,
                        entry.Message,
                        entry.LineNumber,
                        entry.Timestamp,
                        entry.StackTrace);
                    clusterAccumulators[fingerprint] = acc;
                }

                acc.Count++;
                acc.LastLine = entry.LineNumber;
                acc.LastTimestamp = entry.Timestamp;
                if (acc.SampleStackTrace.Count == 0 && entry.StackTrace.Count > 0)
                {
                    acc.SampleStackTrace = entry.StackTrace;
                }
            }
        }

        var clusters = clusterAccumulators.Values
            .OrderByDescending(c => c.Count)
            .ThenBy(c => c.FirstLine)
            .Select(c => new ErrorCluster(
                c.Fingerprint,
                c.Context,
                c.ExceptionType,
                c.SampleMessage,
                c.Count,
                c.FirstLine,
                c.LastLine,
                c.FirstTimestamp,
                c.LastTimestamp,
                c.SampleStackTrace))
            .ToArray();

        if (clusters.Length > 0 && diagnostics.All(d => d.RuleId != RuleCatalog.LogUnhandledException))
        {
            var top = clusters[0];
            diagnostics.Add(new LogDiagnostic(
                RuleCatalog.LogUnhandledException,
                IssueSeverity.Error,
                $"Top exception cluster: {top.ExceptionType} ({top.Count}x)",
                $"Context [{top.Context}] at line {top.FirstLine}: {top.SampleMessage}",
                "Attach the deduplicated stack trace below when filing the defect.",
                top.FirstLine));
        }

        sw.Stop();
        return new LogAnalysisReport(
            sourceName,
            analyzedUtc,
            sw.ElapsedMilliseconds,
            totalLines,
            entries.Count,
            serverVersion,
            plugins.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray(),
            infoCount,
            warnCount,
            errorCount,
            clusters,
            diagnostics);
    }

    public static string RenderBugReportMarkdown(LogAnalysisReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Hytale Server Bug Report");
        sb.AppendLine();
        sb.AppendLine("## Environment Summary");
        sb.AppendLine($"- **Log source:** `{Path.GetFileName(report.SourceFile)}`");
        sb.AppendLine($"- **Server version:** `{report.ServerVersion ?? "Unknown"}`");
        sb.AppendLine($"- **Detected plugins/mods:** {(report.LoadedPlugins.Count > 0 ? string.Join(", ", report.LoadedPlugins.Select(p => $"`{p}`")) : "None detected")}");
        sb.AppendLine($"- **Log stats:** {report.TotalLines} lines parsed ({report.InfoCount} INFO, {report.WarningCount} WARN, {report.ErrorCount} ERROR)");
        sb.AppendLine();

        sb.AppendLine("## Automated Diagnostics");
        if (report.Diagnostics.Count == 0)
        {
            sb.AppendLine("No critical server failure signatures detected.");
        }
        else
        {
            foreach (var diag in report.Diagnostics)
            {
                var lineRef = diag.LineNumber is int ln ? $" (line {ln})" : string.Empty;
                sb.AppendLine($"- **[{diag.Severity}] {diag.RuleId}{lineRef}:** {diag.Title}");
                sb.AppendLine($"  - Detail: {diag.Detail}");
                sb.AppendLine($"  - Suggested action: {diag.Recommendation}");
            }
        }
        sb.AppendLine();

        sb.AppendLine("## Deduplicated Error Clusters");
        if (report.ErrorClusters.Count == 0)
        {
            sb.AppendLine("No ERROR entries recorded.");
        }
        else
        {
            sb.AppendLine("| Count | Context | Exception | First Line | Sample Message |");
            sb.AppendLine("|---:|---|---|---:|---|");
            foreach (var cluster in report.ErrorClusters)
            {
                var safeMsg = cluster.SampleMessage.Replace("|", "\\|");
                sb.AppendLine($"| {cluster.Count} | `{cluster.Context}` | `{cluster.ExceptionType}` | {cluster.FirstLine} | {safeMsg} |");
            }

            foreach (var cluster in report.ErrorClusters.Where(c => c.SampleStackTrace.Count > 0).Take(3))
            {
                sb.AppendLine();
                sb.AppendLine($"### Stack Trace: `{cluster.ExceptionType}` in `{cluster.Context}` (first seen line {cluster.FirstLine})");
                sb.AppendLine("```text");
                sb.AppendLine(cluster.SampleMessage);
                foreach (var frame in cluster.SampleStackTrace.Take(15))
                {
                    sb.AppendLine(frame);
                }
                sb.AppendLine("```");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Steps to Reproduce (Fill in by QA)");
        sb.AppendLine("1. Server build / world seed:");
        sb.AppendLine("2. Active mods and reproduction steps:");
        sb.AppendLine("3. Expected behavior:");
        sb.AppendLine("4. Actual behavior:");
        return sb.ToString();
    }

    private static void DetectDiagnostics(
        LogEntry entry,
        List<LogDiagnostic> diagnostics,
        HashSet<string> seen)
    {
        var combined = entry.Message + "\n" + string.Join('\n', entry.StackTrace);

        if (combined.Contains("OutOfMemoryError", StringComparison.OrdinalIgnoreCase) &&
            seen.Add(RuleCatalog.LogOutOfMemory))
        {
            diagnostics.Add(new LogDiagnostic(
                RuleCatalog.LogOutOfMemory,
                IssueSeverity.Error,
                "JVM OutOfMemoryError",
                entry.Message,
                "Increase JVM heap (-Xmx) or reduce MaxViewRadius and check for chunk/entity leaks.",
                entry.LineNumber));
        }

        if ((combined.Contains("oauth.accounts.hytale.com", StringComparison.OrdinalIgnoreCase) ||
             combined.Contains("/auth login", StringComparison.OrdinalIgnoreCase)) &&
            seen.Add(RuleCatalog.LogAuthStall))
        {
            diagnostics.Add(new LogDiagnostic(
                RuleCatalog.LogAuthStall,
                IssueSeverity.Warning,
                "Server waiting for interactive OAuth device login",
                entry.Message,
                "Complete device authorization on the linked Hytale account before starting automated test runs.",
                entry.LineNumber));
        }

        if (combined.Contains("JsonSyntaxException", StringComparison.OrdinalIgnoreCase) &&
            seen.Add(RuleCatalog.LogJsonSyntaxCrash))
        {
            diagnostics.Add(new LogDiagnostic(
                RuleCatalog.LogJsonSyntaxCrash,
                IssueSeverity.Error,
                "JSON syntax failure during asset or config load",
                entry.Message,
                "Run 'hytale-qa validate-pack' and 'hytale-qa validate-server' before restarting the server.",
                entry.LineNumber));
        }

        if ((combined.Contains("Can't keep up", StringComparison.OrdinalIgnoreCase) ||
             combined.Contains("tick took", StringComparison.OrdinalIgnoreCase) ||
             combined.Contains("> TICK_STEP", StringComparison.OrdinalIgnoreCase) ||
             combined.Contains("Took too long to", StringComparison.OrdinalIgnoreCase) ||
             (combined.Contains("behind", StringComparison.OrdinalIgnoreCase) && entry.Level == "WARN")) &&
            seen.Add(RuleCatalog.LogTickLagSpike))
        {
            diagnostics.Add(new LogDiagnostic(
                RuleCatalog.LogTickLagSpike,
                IssueSeverity.Warning,
                "Server tick lag warning detected",
                entry.Message,
                "Inspect entity counts, chunk generation spikes, and GC pauses during this window.",
                entry.LineNumber));
        }

        if (entry.Level == "WARN" &&
            entry.Context.Contains("Plugin", StringComparison.OrdinalIgnoreCase) &&
            seen.Add($"{RuleCatalog.LogPluginWarning}:{entry.Message}"))
        {
            diagnostics.Add(new LogDiagnostic(
                RuleCatalog.LogPluginWarning,
                IssueSeverity.Warning,
                $"Plugin warning in {entry.Context}",
                entry.Message,
                "Verify plugin API target matches ServerVersion in manifest.json.",
                entry.LineNumber));
        }
    }

    private static string ExtractExceptionType(LogEntry entry)
    {
        var m = ExceptionTypeRegex().Match(entry.Message);
        if (m.Success)
        {
            return m.Groups["ex"].Value;
        }

        foreach (var frame in entry.StackTrace)
        {
            var sm = ExceptionTypeRegex().Match(frame);
            if (sm.Success)
            {
                return sm.Groups["ex"].Value;
            }
        }

        return "RuntimeError";
    }

    private static bool TryParseLogLine(
        string line,
        out string timestamp,
        out string level,
        out string context,
        out string message)
    {
        if (line.Length > 0 && line[0] == '[')
        {
            var serverMatch = HytaleServerLogRegex().Match(line);
            if (serverMatch.Success)
            {
                timestamp = serverMatch.Groups["ts"].Value;
                level = NormalizeLevel(serverMatch.Groups["lvl"].Value);
                context = serverMatch.Groups["ctx"].Value.Trim();
                message = serverMatch.Groups["msg"].Value.TrimEnd();
                return true;
            }

            var legacyMatch = LegacyBracketLogRegex().Match(line);
            if (legacyMatch.Success)
            {
                timestamp = legacyMatch.Groups["ts"].Value;
                level = NormalizeLevel(legacyMatch.Groups["lvl"].Value);
                context = legacyMatch.Groups["ctx"].Value.Trim();
                message = legacyMatch.Groups["msg"].Value.TrimEnd();
                return true;
            }
        }
        else if (line.Contains('|'))
        {
            var clientMatch = HytaleClientNLogRegex().Match(line);
            if (clientMatch.Success)
            {
                timestamp = clientMatch.Groups["ts"].Value;
                level = NormalizeLevel(clientMatch.Groups["lvl"].Value);
                var rawCtx = clientMatch.Groups["ctx"].Value.Trim();
                context = string.IsNullOrEmpty(rawCtx) ? "HytaleClient" : rawCtx;
                message = clientMatch.Groups["msg"].Value.TrimEnd();
                return true;
            }
        }

        timestamp = string.Empty;
        level = string.Empty;
        context = string.Empty;
        message = string.Empty;
        return false;
    }

    private static string NormalizeErrorMessage(string message)
    {
        var normalized = FloggerRateLimitContextRegex().Replace(message, string.Empty);
        normalized = LambdaAddressRegex().Replace(normalized, "$$Lambda/<ADDR>");
        normalized = DurationTupleRegex().Replace(normalized, "<DUR> ");
        normalized = VariableTokenRegex().Replace(normalized, "<N>");
        return normalized.Trim();
    }

    private static string NormalizeLevel(string raw) => raw.ToUpperInvariant() switch
    {
        "WARNING" => "WARN",
        "SEVERE" or "FATAL" => "ERROR",
        var other => other
    };

    private sealed class ClusterAccumulator(
        string fingerprint,
        string context,
        string exceptionType,
        string sampleMessage,
        int firstLine,
        string? firstTimestamp,
        IReadOnlyList<string> sampleStackTrace)
    {
        public string Fingerprint { get; } = fingerprint;
        public string Context { get; } = context;
        public string ExceptionType { get; } = exceptionType;
        public string SampleMessage { get; } = sampleMessage;
        public int FirstLine { get; } = firstLine;
        public int LastLine { get; set; } = firstLine;
        public string? FirstTimestamp { get; } = firstTimestamp;
        public string? LastTimestamp { get; set; } = firstTimestamp;
        public int Count { get; set; }
        public IReadOnlyList<string> SampleStackTrace { get; set; } = sampleStackTrace;
    }
}
