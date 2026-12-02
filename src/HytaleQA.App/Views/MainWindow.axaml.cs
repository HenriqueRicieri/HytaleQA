using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using HytaleQA.App.ViewModels;

namespace HytaleQA.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private async void OnBrowsePackClicked(object? sender, RoutedEventArgs e)
    {
        var folder = await PickFolderAsync("Select Hytale Asset Pack Folder");
        if (folder is not null && DataContext is MainWindowViewModel vm)
        {
            vm.PackPath = folder;
        }
    }

    private async void OnBrowseServerClicked(object? sender, RoutedEventArgs e)
    {
        var folder = await PickFolderAsync("Select Hytale Dedicated Server Folder");
        if (folder is not null && DataContext is MainWindowViewModel vm)
        {
            vm.ServerPath = folder;
        }
    }

    private async void OnBrowseLogClicked(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Hytale Server Log",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Server Logs") { Patterns = ["*.log", "*.gz", "*.txt"] }
            ]
        });

        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (path is not null && DataContext is MainWindowViewModel vm)
        {
            vm.LogFilePath = path;
        }
    }

    private async void OnExportClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export QA Report",
            SuggestedFileName = vm.SelectedTabIndex == 1 ? "hytale-bug-report.md" : "hytale-qa-report.md",
            FileTypeChoices =
            [
                new FilePickerFileType("Markdown") { Patterns = ["*.md"] },
                new FilePickerFileType("JSON") { Patterns = ["*.json"] },
                new FilePickerFileType("SARIF") { Patterns = ["*.sarif"] },
                new FilePickerFileType("JUnit XML") { Patterns = ["*.xml"] }
            ]
        });

        var path = file?.TryGetLocalPath();
        if (path is not null)
        {
            vm.ExportCurrentReport(path);
        }
    }

    private async void OnCopyMarkdownClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || string.IsNullOrEmpty(vm.BugReportMarkdown))
        {
            return;
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(vm.BugReportMarkdown);
            vm.StatusHeadline = "Copied Markdown bug report to clipboard.";
        }
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }
}
