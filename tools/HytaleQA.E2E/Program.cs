using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using HytaleQA.App;
using HytaleQA.App.ViewModels;
using HytaleQA.App.Views;

namespace HytaleQA.E2E;

public static class Program
{
    public static int Main(string[] args)
    {
        var repoRoot = ResolveRepoRoot(args.FirstOrDefault());
        var outDir = args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "e2e-artifacts");
        Directory.CreateDirectory(outDir);

        var failures = new List<string>();
        void AssertCheck(bool condition, string label)
        {
            if (condition)
            {
                Console.WriteLine($"[PASS] {label}");
            }
            else
            {
                Console.Error.WriteLine($"[FAIL] {label}");
                failures.Add(label);
            }
        }

        AppBuilder.Configure<HytaleQA.App.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .SetupWithoutStarting();

        var vm = new MainWindowViewModel();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        FlushLayout();

        var brokenPack = Path.Combine(repoRoot, "samples", "packs", "broken-pack");
        vm.PackPath = brokenPack;
        vm.ValidatePackCommand.Execute(null);
        FlushLayout();

        AssertCheck(vm.FilteredIssues.Count >= 5, $"Broken pack populated >= 5 UI findings (actual: {vm.FilteredIssues.Count})");
        AssertCheck(vm.SummaryMetrics.Contains("Gate: FAILED", StringComparison.Ordinal), $"Summary bar reports FAILED gate ({vm.SummaryMetrics})");

        CaptureWindow(window, Path.Combine(outDir, "validator-broken-pack.png"));

        vm.SeverityFilter = "Error";
        FlushLayout();
        var errorOnlyCount = vm.FilteredIssues.Count;
        AssertCheck(errorOnlyCount > 0 && vm.FilteredIssues.All(i => i.Severity == HytaleQA.Core.Models.IssueSeverity.Error),
            $"Severity filter 'Error' isolates errors only ({errorOnlyCount} shown)");

        vm.SeverityFilter = "All";
        var validPack = Path.Combine(repoRoot, "samples", "packs", "valid-pack");
        vm.PackPath = validPack;
        vm.ValidatePackCommand.Execute(null);
        FlushLayout();
        AssertCheck(vm.FilteredIssues.Count == 0, $"Valid pack shows 0 findings (actual: {vm.FilteredIssues.Count})");
        AssertCheck(vm.SummaryMetrics.Contains("Gate: PASSED", StringComparison.Ordinal), $"Valid pack reports PASSED gate ({vm.SummaryMetrics})");

        vm.SelectedTabIndex = 1;
        vm.LogFilePath = Path.Combine(repoRoot, "samples", "logs", "crash-session.log");
        vm.AnalyzeLogCommand.Execute(null);
        FlushLayout();

        AssertCheck(vm.LogClusters.Count >= 2, $"Log analyzer grouped >= 2 error clusters (actual: {vm.LogClusters.Count})");
        AssertCheck(vm.BugReportMarkdown.Contains("# Hytale Server Bug Report", StringComparison.Ordinal), "Bug report Markdown rendered in preview");

        CaptureWindow(window, Path.Combine(outDir, "log-analyzer-report.png"));

        var exportedMd = Path.Combine(outDir, "exported-bug-report.md");
        AssertCheck(vm.ExportCurrentReport(exportedMd) && File.Exists(exportedMd), "ExportCurrentReport wrote Markdown bug report");

        window.Close();

        Console.WriteLine($"E2E completed with {failures.Count} failure(s). Artifacts in {outDir}");
        return failures.Count == 0 ? 0 : 1;
    }

    private static void FlushLayout()
    {
        Dispatcher.UIThread.RunJobs();
    }

    private static void CaptureWindow(MainWindow window, string pngPath)
    {
        try
        {
            var pixelSize = new PixelSize(Math.Max(1, (int)window.Width), Math.Max(1, (int)window.Height));
            using var rtb = new RenderTargetBitmap(pixelSize, new Vector(96, 96));
            rtb.Render(window);
            rtb.Save(pngPath, PngBitmapEncoderOptions.Default);
            Console.WriteLine($"[ARTIFACT] Saved screenshot: {pngPath}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[INFO] Skipped headless bitmap capture on this platform: {ex.Message}");
        }
    }

    private static string ResolveRepoRoot(string? explicitRoot)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot) && Directory.Exists(explicitRoot))
        {
            return explicitRoot;
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "HytaleQA.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate HytaleQA.sln in parent directories.");
    }
}
