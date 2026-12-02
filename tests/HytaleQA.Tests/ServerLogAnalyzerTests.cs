using System.IO.Compression;
using System.Text;
using HytaleQA.Core.Logs;
using HytaleQA.Core.Rules;

namespace HytaleQA.Tests;

public sealed class ServerLogAnalyzerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"hytale-qa-log-{Guid.NewGuid():N}");

    public ServerLogAnalyzerTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void SampleCrashLog_ClustersDuplicateErrorsAndDetectsKnownFailureModes()
    {
        var logPath = Path.Combine(TestPaths.RepoRoot, "samples", "logs", "crash-session.log");
        var analyzer = new ServerLogAnalyzer();

        var report = analyzer.AnalyzeFile(logPath);

        Assert.Equal("release-1.4.2-ea", report.ServerVersion);
        Assert.Contains("EmeraldFrontierPack", report.LoadedPlugins);
        Assert.Contains("LegacyMinigames", report.LoadedPlugins);
        Assert.Equal(4, report.ErrorCount);
        Assert.Equal(3, report.ErrorClusters.Count);

        var chunkCluster = Assert.Single(report.ErrorClusters, c => c.Context == "ChunkGenerator");
        Assert.Equal(2, chunkCluster.Count);
        Assert.Equal("java.lang.NullPointerException", chunkCluster.ExceptionType);

        Assert.Contains(report.Diagnostics, d => d.RuleId == RuleCatalog.LogOutOfMemory);
        Assert.Contains(report.Diagnostics, d => d.RuleId == RuleCatalog.LogAuthStall);
        Assert.Contains(report.Diagnostics, d => d.RuleId == RuleCatalog.LogJsonSyntaxCrash);
        Assert.Contains(report.Diagnostics, d => d.RuleId == RuleCatalog.LogTickLagSpike);
        Assert.Contains(report.Diagnostics, d => d.RuleId == RuleCatalog.LogPluginWarning);

        var md = ServerLogAnalyzer.RenderBugReportMarkdown(report);
        Assert.Contains("# Hytale Server Bug Report", md);
        Assert.Contains("ChunkGenerator", md);
        Assert.Contains("release-1.4.2-ea", md);
    }

    [Fact]
    public void GzipCompressedLogArchive_IsDecompressedAndParsed()
    {
        var src = Path.Combine(TestPaths.RepoRoot, "samples", "logs", "crash-session.log");
        var gzPath = Path.Combine(_tempDir, "2026-11-28-1.log.gz");

        using (var outStream = File.Create(gzPath))
        using (var gz = new GZipStream(outStream, CompressionLevel.Optimal))
        {
            var bytes = File.ReadAllBytes(src);
            gz.Write(bytes, 0, bytes.Length);
        }

        var report = new ServerLogAnalyzer().AnalyzeFile(gzPath);

        Assert.Equal("release-1.4.2-ea", report.ServerVersion);
        Assert.Equal(4, report.ErrorCount);
    }
}
