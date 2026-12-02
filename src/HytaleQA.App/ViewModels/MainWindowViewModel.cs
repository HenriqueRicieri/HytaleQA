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

    [ObservableProperty]
    private string _gateLabel = "Idle";

    [ObservableProperty]
    private string _gateState = "Idle";

    public ObservableCollection<ValidationIssue> FilteredIssues { get; } = [];
    public ObservableCollection<ErrorCluster> LogClusters { get; } = [];
    public ObservableCollection<LogDiagnostic> LogDiagnostics { get; } = [];

    public IReadOnlyList<string> SeverityOptions { get; } = ["All", "Error", "Warning", "Info"];

    public bool IsValidatorSelected => SelectedTabIndex == 0;
    public bool IsLogAnalyzerSelected => SelectedTabIndex == 1;

    public bool IsFilterAll => SeverityFilter.Equals("All", StringComparison.OrdinalIgnoreCase);
    public bool IsFilterError => SeverityFilter.Equals("Error", StringComparison.OrdinalIgnoreCase);
    public bool IsFilterWarning => SeverityFilter.Equals("Warning", StringComparison.OrdinalIgnoreCase);
    public bool IsFilterInfo => SeverityFilter.Equals("Info", StringComparison.OrdinalIgnoreCase);

    public int TotalIssueCount => _allIssues.Count;
    public int ErrorIssueCount => _allIssues.Count(i => i.Severity == IssueSeverity.Error);
    public int WarningIssueCount => _allIssues.Count(i => i.Severity == IssueSeverity.Warning);
    public int InfoIssueCount => _allIssues.Count(i => i.Severity == IssueSeverity.Info);

    public string AllFilterLabel => $"All ({TotalIssueCount})";
    public string ErrorFilterLabel => $"Errors ({ErrorIssueCount})";
    public string WarningFilterLabel => $"Warnings ({WarningIssueCount})";
    public string InfoFilterLabel => $"Info ({InfoIssueCount})";

    public string FilteredCountSummary => _lastValidationReport is null
        ? "No scan run yet"
        : $"{FilteredIssues.Count} of {TotalIssueCount} shown";

    public string ClusterHeaderSummary => _lastLogReport is null
        ? "No log analyzed"
        : $"{LogClusters.Count} unique cluster(s) from {_lastLogReport.TotalLines} lines";

    public bool HasNoFilteredIssues => FilteredIssues.Count == 0;

    public string EmptyStateTitle => _lastValidationReport is null
        ? "No validation run yet"
        : TotalIssueCount == 0
            ? "All checks passed"
            : "No findings match current filter";

    public string EmptyStateSubtitle => _lastValidationReport is null
        ? "Select an asset pack folder or dedicated server directory above to run static QA checks."
        : TotalIssueCount == 0
            ? $"Scanned {_lastValidationReport.FilesScanned} files in {_lastValidationReport.DurationMs} ms with zero errors or warnings."
            : "Clear the search box or switch the severity filter back to All to see every finding.";

    partial void OnSelectedTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsValidatorSelected));
        OnPropertyChanged(nameof(IsLogAnalyzerSelected));
    }

    partial void OnSeverityFilterChanged(string value)
    {
        ApplyIssueFilter();
        NotifyFilterStateChanged();
    }

    partial void OnSearchQueryChanged(string value) => ApplyIssueFilter();

    [RelayCommand]
    public void SelectValidatorTab() => SelectedTabIndex = 0;

    [RelayCommand]
    public void SelectLogAnalyzerTab() => SelectedTabIndex = 1;

    [RelayCommand]
    public void SetSeverityFilter(string severity)
    {
        if (!string.IsNullOrWhiteSpace(severity))
        {
            SeverityFilter = severity;
        }
    }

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
        GateLabel = report.ErrorCount > 0 ? $"{report.ErrorClusters.Count} clusters" : "Log clean";
        GateState = report.ErrorCount > 0 ? "Failed" : "Passed";
        OnPropertyChanged(nameof(ClusterHeaderSummary));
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
        GateLabel = gate.Equals("PASSED", StringComparison.OrdinalIgnoreCase) ? "Gate passed" : "Gate failed";
        GateState = gate.Equals("PASSED", StringComparison.OrdinalIgnoreCase) ? "Passed" : "Failed";
        NotifyCountsChanged();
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

        OnPropertyChanged(nameof(FilteredCountSummary));
        OnPropertyChanged(nameof(HasNoFilteredIssues));
        OnPropertyChanged(nameof(EmptyStateTitle));
        OnPropertyChanged(nameof(EmptyStateSubtitle));
    }

    private void NotifyCountsChanged()
    {
        OnPropertyChanged(nameof(TotalIssueCount));
        OnPropertyChanged(nameof(ErrorIssueCount));
        OnPropertyChanged(nameof(WarningIssueCount));
        OnPropertyChanged(nameof(InfoIssueCount));
        OnPropertyChanged(nameof(AllFilterLabel));
        OnPropertyChanged(nameof(ErrorFilterLabel));
        OnPropertyChanged(nameof(WarningFilterLabel));
        OnPropertyChanged(nameof(InfoFilterLabel));
    }

    private void NotifyFilterStateChanged()
    {
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterError));
        OnPropertyChanged(nameof(IsFilterWarning));
        OnPropertyChanged(nameof(IsFilterInfo));
    }
}
