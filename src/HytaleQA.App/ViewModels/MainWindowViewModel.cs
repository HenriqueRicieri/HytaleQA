using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HytaleQA.Core.Logs;
using HytaleQA.Core.Models;
using HytaleQA.Core.Reporting;
using HytaleQA.Core.Validation;

namespace HytaleQA.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly AssetPackValidator _packValidator = new();
    private readonly ServerConfigValidator _serverValidator = new();
    private readonly ServerLogAnalyzer _logAnalyzer = new();

    private IReadOnlyList<ValidationIssue> _allIssues = [];
    private ValidationReport? _lastValidationReport;
    private LogAnalysisReport? _lastLogReport;

    [ObservableProperty]
    private string _packPath = string.Empty;

    [ObservableProperty]
    private string _serverPath = string.Empty;

    [ObservableProperty]
    private string _logFilePath = string.Empty;

    [ObservableProperty]
    private string _severityFilter = "All";

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _statusHeadline = "Ready. Choose a Hytale asset pack, server directory, or server log to inspect.";

    [ObservableProperty]
    private string _summaryMetrics = "Files scanned: 0 | Errors: 0 | Warnings: 0 | Gate: IDLE";

    [ObservableProperty]
    private string _bugReportMarkdown = string.Empty;

    [ObservableProperty]
    private int _selectedTabIndex;

    public ObservableCollection<ValidationIssue> FilteredIssues { get; } = [];
    public ObservableCollection<ErrorCluster> LogClusters { get; } = [];
    public ObservableCollection<LogDiagnostic> LogDiagnostics { get; } = [];

    public IReadOnlyList<string> SeverityOptions { get; } = ["All", "Error", "Warning", "Info"];

    partial void OnSeverityFilterChanged(string value) => ApplyIssueFilter();
    partial void OnSearchQueryChanged(string value) => ApplyIssueFilter();

    [RelayCommand]
    public void ValidatePack()
    {
        if (string.IsNullOrWhiteSpace(PackPath))
        {
            StatusHeadline = "Enter or browse to a Hytale asset pack directory first.";
            return;
        }

        var report = _packValidator.Validate(PackPath);
        LoadValidationReport(report);
    }

    [RelayCommand]
    public void ValidateServer()
    {
        if (string.IsNullOrWhiteSpace(ServerPath))
        {
            StatusHeadline = "Enter or browse to a Hytale server directory first.";
            return;
        }

        var report = _serverValidator.Validate(ServerPath);
        LoadValidationReport(report);
    }

    [RelayCommand]
    public void AnalyzeLog()
    {
        if (string.IsNullOrWhiteSpace(LogFilePath) || !File.Exists(LogFilePath))
        {
            StatusHeadline = "Select an existing Hytale server log (.log or .log.gz).";
            return;
        }

        var report = _logAnalyzer.AnalyzeFile(LogFilePath);
        _lastLogReport = report;

        LogClusters.Clear();
        foreach (var cluster in report.ErrorClusters)
        {
            LogClusters.Add(cluster);
        }

        LogDiagnostics.Clear();
        foreach (var diag in report.Diagnostics)
        {
            LogDiagnostics.Add(diag);
        }

        BugReportMarkdown = ServerLogAnalyzer.RenderBugReportMarkdown(report);
        StatusHeadline = $"Analyzed {Path.GetFileName(report.SourceFile)} in {report.DurationMs} ms.";
        SummaryMetrics = $"Lines: {report.TotalLines} | Errors: {report.ErrorCount} | Warnings: {report.WarningCount} | Clusters: {report.ErrorClusters.Count}";
    }

    public bool ExportCurrentReport(string outputPath)
    {
        if (SelectedTabIndex == 1 && _lastLogReport is not null)
        {
            var ext = Path.GetExtension(outputPath).ToLowerInvariant();
            var content = ext == ".json"
                ? ReportWriters.ToJson(_lastLogReport)
                : ServerLogAnalyzer.RenderBugReportMarkdown(_lastLogReport);
            File.WriteAllText(outputPath, content);
            StatusHeadline = $"Exported log report to {outputPath}";
            return true;
        }

        if (_lastValidationReport is null)
        {
            return false;
        }

        var vExt = Path.GetExtension(outputPath).ToLowerInvariant();
        var rendered = vExt switch
        {
            ".json" => ReportWriters.ToJson(_lastValidationReport),
            ".sarif" => ReportWriters.ToSarif(_lastValidationReport),
            ".xml" => ReportWriters.ToJUnitXml(_lastValidationReport),
            _ => ReportWriters.ToMarkdown(_lastValidationReport)
        };

        File.WriteAllText(outputPath, rendered);
        StatusHeadline = $"Exported validation report to {outputPath}";
        return true;
    }

    private void LoadValidationReport(ValidationReport report)
    {
        _lastValidationReport = report;
        _allIssues = report.Issues;
        ApplyIssueFilter();

        var gate = report.GateStatus();
        StatusHeadline = $"{report.TargetKind} scan finished in {report.DurationMs} ms ({gate}).";
        SummaryMetrics = $"Files scanned: {report.FilesScanned} | Errors: {report.ErrorCount} | Warnings: {report.WarningCount} | Gate: {gate}";
    }

    private void ApplyIssueFilter()
    {
        FilteredIssues.Clear();
        var query = SearchQuery?.Trim() ?? string.Empty;

        foreach (var issue in _allIssues)
        {
            if (SeverityFilter != "All" &&
                !issue.Severity.ToString().Equals(SeverityFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (query.Length > 0 &&
                !issue.RuleId.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !issue.FilePath.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !issue.Message.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            FilteredIssues.Add(issue);
        }
    }
}
