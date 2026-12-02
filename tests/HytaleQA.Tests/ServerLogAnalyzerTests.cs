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

    [Fact]
    public void HytaleEarlyAccessServerLog_ParsesVersionPluginsTickOverrunsAndFloggerClusters()
    {
        const string sample = """
        [2026/01/24 02:51:57   INFO]           [HytaleServer] Booting up HytaleServer - Version: 2026.01.17-deadbeef0, Revision: deadbeef00000000000000000000000000000000
        [2026/01/24 02:51:57   INFO]          [PluginManager] - Hytale:ItemModule
        [2026/01/24 02:51:57   INFO]          [PluginManager] - Hytale:BlockModule
        [2026/01/24 02:52:10 SEVERE]                     [ChunkStore] Took too long to pre-load process chunk: 53ms 56us 800ns > TICK_STEP, Has GC Run: true, WorldChunk{x=5, z=-4, flags=00000000000000000000000000000100}
        [2026/01/24 02:52:11 SEVERE]                     [ChunkStore] Took too long to pre-load process chunk: 42ms 120us > TICK_STEP, Has GC Run: true, WorldChunk{x=-2, z=11, flags=00000000000000000000000000000100}
        [2026/01/24 02:52:12 SEVERE]                  [World|default] Took too long to run pre-load process hook for chunk: 33ms 435us 300ns > TICK_STEP, WorldChunk{x=6, z=-5, flags=00000000000000000000000000000100}, Hook: com.example.BlockModule$$Lambda/0x000000001e181c00@134ec0f3
        [2026/01/24 02:52:12 SEVERE]                  [World|default] Took too long to run pre-load process hook for chunk: 61ms 10us > TICK_STEP, WorldChunk{x=-1, z=8, flags=00000000000000000000000000000100}, Hook: com.example.BlockModule$$Lambda/0x000000001e181c00@9988aabb
        [2026/01/24 02:52:15 SEVERE]                         [Hytale] Missing replacement interactions for interaction: *Sample_Attack for var Melee_Start on item null [CONTEXT ratelimit_period="1 MINUTES" ]
        [2026/01/24 02:52:18 SEVERE]                         [Hytale] Missing replacement interactions for interaction: *Sample_Attack for var Melee_Start on item null [CONTEXT ratelimit_period="1 MINUTES [skipped: 4]" ]
        """;

        var report = new ServerLogAnalyzer().AnalyzeText("ea-server.log", sample);

        Assert.Equal("2026.01.17-deadbeef0", report.ServerVersion);
        Assert.Contains("Hytale:ItemModule", report.LoadedPlugins);
        Assert.Contains("Hytale:BlockModule", report.LoadedPlugins);
        Assert.Equal(6, report.ErrorCount);
        Assert.Equal(3, report.ErrorClusters.Count);
        Assert.All(report.ErrorClusters, c => Assert.Equal(2, c.Count));
        Assert.Contains(report.Diagnostics, d => d.RuleId == RuleCatalog.LogTickLagSpike);
    }

    [Fact]
    public void HytaleEarlyAccessClientNLog_ParsesPipeDelimitedLinesAndEmptyContext()
    {
        const string sample = """
        2026-09-04 19:56:45.3044|INFO|HytaleClient.Application.Program|HytaleClient v0.6.3 (Windows x64 Release - .NET 10.0.11)
        2026-09-04 19:56:50.9965|WARN||ReceiveLoop: No packets received for 5.0s (total: 1024)
        2026-09-04 19:57:01.1120|ERROR|HytaleClient.Networking.PacketHandler|SocketException while reading frame 42
        2026-09-04 19:57:02.1120|FATAL|HytaleClient.Networking.PacketHandler|SocketException while reading frame 99
        """;

        var report = new ServerLogAnalyzer().AnalyzeText("ea-client.log", sample);

        Assert.Equal("0.6.3", report.ServerVersion);
        Assert.Equal(4, report.ParsedEntries);
        Assert.Equal(1, report.InfoCount);
        Assert.Equal(1, report.WarningCount);
        Assert.Equal(2, report.ErrorCount);
        var cluster = Assert.Single(report.ErrorClusters);
        Assert.Equal(2, cluster.Count);
        Assert.Equal("SocketException", cluster.ExceptionType);
    }
}
