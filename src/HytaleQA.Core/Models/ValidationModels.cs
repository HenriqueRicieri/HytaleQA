using System.Text.Json.Serialization;

namespace HytaleQA.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum IssueSeverity
{
    Info,
    Warning,
    Error
}

public sealed record ValidationIssue(
    string RuleId,
    IssueSeverity Severity,
    string Category,
    string FilePath,
    string Message,
    int? Line = null,
    string? Suggestion = null);

public sealed record QualityGateOptions(
    bool Strict = false,
    int? MaxWarnings = null,
    bool FailOnEmpty = true);

public sealed record ValidationReport(
    string TargetPath,
    string TargetKind,
    DateTimeOffset StartedUtc,
    long DurationMs,
    int FilesScanned,
    IReadOnlyList<ValidationIssue> Issues)
{
    public int ErrorCount => Issues.Count(i => i.Severity == IssueSeverity.Error);
    public int WarningCount => Issues.Count(i => i.Severity == IssueSeverity.Warning);
    public int InfoCount => Issues.Count(i => i.Severity == IssueSeverity.Info);

    public bool Passes(QualityGateOptions? options = null)
    {
        var gate = options ?? new QualityGateOptions();
        if (gate.FailOnEmpty && FilesScanned == 0)
        {
            return false;
        }

        if (ErrorCount > 0)
        {
            return false;
        }

        if (gate.Strict && WarningCount > 0)
        {
            return false;
        }

        if (gate.MaxWarnings is int limit && WarningCount > limit)
        {
            return false;
        }

        return true;
    }

    public string GateStatus(QualityGateOptions? options = null)
    {
        var gate = options ?? new QualityGateOptions();
        if (gate.FailOnEmpty && FilesScanned == 0)
        {
            return "FAILED_EMPTY";
        }

        if (!Passes(gate))
        {
            return "FAILED";
        }

        return WarningCount > 0 ? "PASSED_WITH_WARNINGS" : "PASSED";
    }
}
