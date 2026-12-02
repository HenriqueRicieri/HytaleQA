namespace HytaleQA.Core.Models;

public sealed record LogEntry(
    int LineNumber,
    string? Timestamp,
    string Level,
    string Context,
    string Message,
    IReadOnlyList<string> StackTrace);

public sealed record ErrorCluster(
    string Fingerprint,
    string Context,
    string ExceptionType,
    string SampleMessage,
    int Count,
    int FirstLine,
    int LastLine,
    string? FirstTimestamp,
    string? LastTimestamp,
    IReadOnlyList<string> SampleStackTrace);

public sealed record LogDiagnostic(
    string RuleId,
    IssueSeverity Severity,
    string Title,
    string Detail,
    string Recommendation,
    int? LineNumber = null);

public sealed record LogAnalysisReport(
    string SourceFile,
    DateTimeOffset AnalyzedUtc,
    long DurationMs,
    int TotalLines,
    int ParsedEntries,
    string? ServerVersion,
    IReadOnlyList<string> LoadedPlugins,
    int InfoCount,
    int WarningCount,
    int ErrorCount,
    IReadOnlyList<ErrorCluster> ErrorClusters,
    IReadOnlyList<LogDiagnostic> Diagnostics);
