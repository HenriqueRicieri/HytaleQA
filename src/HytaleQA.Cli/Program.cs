using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using HytaleQA.Core.Fixtures;
using HytaleQA.Core.Logs;
using HytaleQA.Core.Models;
using HytaleQA.Core.Reporting;
using HytaleQA.Core.Validation;

namespace HytaleQA.Cli;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return 0;
        }

        var command = args[0].ToLowerInvariant();
        var rest = args.Skip(1).ToArray();

        try
        {
            return command switch
            {
                "validate-pack" => RunValidatePack(rest),
                "validate-server" => RunValidateServer(rest),
                "analyze-log" => RunAnalyzeLog(rest),
                "generate-fixture" => RunGenerateFixture(rest),
                "bench" => RunBench(rest),
                _ => UnknownCommand(command)
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[FATAL] {ex.Message}");
            return 2;
        }
    }

    private static int RunValidatePack(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: hytale-qa validate-pack <pack-dir> [options]");
            return 2;
        }

        var target = args[0];
        var opts = ParseOptions(args.Skip(1).ToArray());
        var knownIds = LoadKnownIds(opts.GetValueOrDefault("known-ids"));

        var validator = new AssetPackValidator();
        var report = validator.Validate(target, new AssetPackValidationOptions(
            KnownExternalItemIds: knownIds,
            ReportOrphanAssets: !opts.ContainsKey("no-orphans"),
            CheckTexturePowerOfTwo: !opts.ContainsKey("no-pot-check")));

        var gate = BuildGate(opts);
        EmitValidationOutput(report, gate, opts);
        return report.Passes(gate) ? 0 : 1;
    }

    private static int RunValidateServer(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: hytale-qa validate-server <server-dir> [options]");
            return 2;
        }

        var target = args[0];
        var opts = ParseOptions(args.Skip(1).ToArray());

        var validator = new ServerConfigValidator();
        var report = validator.Validate(target);
        var gate = BuildGate(opts);
        EmitValidationOutput(report, gate, opts);
        return report.Passes(gate) ? 0 : 1;
    }

    private static int RunAnalyzeLog(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: hytale-qa analyze-log <log-file> [options]");
            return 2;
        }

        var file = args[0];
        if (!File.Exists(file))
        {
            Console.Error.WriteLine($"Log file not found: {file}");
            return 2;
        }

        var opts = ParseOptions(args.Skip(1).ToArray());
        var analyzer = new ServerLogAnalyzer();
        var report = analyzer.AnalyzeFile(file);

        var format = opts.GetValueOrDefault("format", "markdown").ToLowerInvariant();
        var output = format switch
        {
            "json" => ReportWriters.ToJson(report),
            _ => ServerLogAnalyzer.RenderBugReportMarkdown(report)
        };

        WriteOutput(output, opts.GetValueOrDefault("out"));

        if (opts.ContainsKey("fail-on-errors") && report.ErrorCount > 0)
        {
            return 1;
        }

        return 0;
    }

    private static int RunGenerateFixture(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: hytale-qa generate-fixture <output-dir> [--items N] [--drops N] [--npcs N] [--faults N] [--seed N]");
            return 2;
        }

        var outDir = args[0];
        var opts = ParseOptions(args.Skip(1).ToArray());
        var spec = new SyntheticPackSpec(
            ItemCount: ParseInt(opts, "items", 100),
            DropTableCount: ParseInt(opts, "drops", 20),
            NpcCount: ParseInt(opts, "npcs", 10),
            InjectedFaults: ParseInt(opts, "faults", 0),
            Seed: ParseInt(opts, "seed", 1337));

        SyntheticPackGenerator.Generate(outDir, spec);
        Console.WriteLine($"Generated synthetic Hytale pack at '{outDir}' ({spec.ItemCount} items, {spec.DropTableCount} drops, {spec.NpcCount} NPCs, {spec.InjectedFaults} injected faults).");
        return 0;
    }

    private static int RunBench(string[] args)
    {
        var opts = ParseOptions(args);
        var items = ParseInt(opts, "items", 600);
        var drops = ParseInt(opts, "drops", 120);
        var npcs = ParseInt(opts, "npcs", 60);
        var maxMs = ParseInt(opts, "max-ms", 15000);
        var workDir = Path.Combine(Path.GetTempPath(), $"hytale-qa-bench-{Guid.NewGuid():N}");

        try
        {
            var genSw = Stopwatch.StartNew();
            SyntheticPackGenerator.Generate(workDir, new SyntheticPackSpec(items, drops, npcs, InjectedFaults: 0, Seed: 2026));
            genSw.Stop();

            GC.Collect();
            GC.WaitForPendingFinalizers();
            var memBefore = GC.GetTotalMemory(forceFullCollection: true);

            var validator = new AssetPackValidator();
            var report = validator.Validate(workDir);

            var memAfter = GC.GetTotalMemory(forceFullCollection: false);
            var deltaKb = Math.Max(0, (memAfter - memBefore) / 1024);
            var filesPerSec = report.DurationMs > 0
                ? Math.Round(report.FilesScanned / (report.DurationMs / 1000.0), 1)
                : report.FilesScanned;

            var passed = report.Passes() && report.DurationMs <= maxMs;
            var payload = new
            {
                passed,
                filesScanned = report.FilesScanned,
                generateMs = genSw.ElapsedMilliseconds,
                validateMs = report.DurationMs,
                maxMsBudget = maxMs,
                filesPerSecond = filesPerSec,
                managedMemoryDeltaKb = deltaKb,
                errorCount = report.ErrorCount,
                warningCount = report.WarningCount
            };

            var format = opts.GetValueOrDefault("format", "markdown").ToLowerInvariant();
            string rendered;
            if (format == "json")
            {
                rendered = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
            }
            else
            {
                rendered =
                    $"# HytaleQA Scale Benchmark\n\n" +
                    $"| Metric | Value |\n|---|---|\n" +
                    $"| Status | `{(passed ? "PASSED" : "FAILED")}` |\n" +
                    $"| Files scanned | {report.FilesScanned} |\n" +
                    $"| Fixture generation | {genSw.ElapsedMilliseconds} ms |\n" +
                    $"| Validation duration | {report.DurationMs} ms (budget: {maxMs} ms) |\n" +
                    $"| Throughput | {filesPerSec.ToString("0.0", CultureInfo.InvariantCulture)} files/sec |\n" +
                    $"| Managed heap delta | {deltaKb} KB |\n" +
                    $"| Findings | {report.ErrorCount} errors, {report.WarningCount} warnings |\n";
            }

            WriteOutput(rendered, opts.GetValueOrDefault("out"));
            return passed ? 0 : 1;
        }
        finally
        {
            if (Directory.Exists(workDir))
            {
                Directory.Delete(workDir, recursive: true);
            }
        }
    }

    private static void EmitValidationOutput(
        ValidationReport report,
        QualityGateOptions gate,
        Dictionary<string, string> opts)
    {
        var format = opts.GetValueOrDefault("format", "markdown").ToLowerInvariant();
        var content = format switch
        {
            "json" => ReportWriters.ToJson(report),
            "sarif" => ReportWriters.ToSarif(report),
            "junit" => ReportWriters.ToJUnitXml(report),
            _ => ReportWriters.ToMarkdown(report, gate)
        };

        WriteOutput(content, opts.GetValueOrDefault("out"));

        if (opts.TryGetValue("sarif-out", out var sarifPath))
        {
            WriteFileEnsuringDir(sarifPath, ReportWriters.ToSarif(report));
        }

        if (opts.TryGetValue("junit-out", out var junitPath))
        {
            WriteFileEnsuringDir(junitPath, ReportWriters.ToJUnitXml(report));
        }

        if (opts.TryGetValue("json-out", out var jsonPath))
        {
            WriteFileEnsuringDir(jsonPath, ReportWriters.ToJson(report));
        }
    }

    private static QualityGateOptions BuildGate(Dictionary<string, string> opts)
    {
        int? maxWarnings = opts.TryGetValue("max-warnings", out var mw) && int.TryParse(mw, out var parsed)
            ? parsed
            : null;

        return new QualityGateOptions(
            Strict: opts.ContainsKey("strict"),
            MaxWarnings: maxWarnings,
            FailOnEmpty: !opts.ContainsKey("allow-empty"));
    }

    private static HashSet<string>? LoadKnownIds(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Known IDs file not found: {path}");
        }

        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in File.ReadAllLines(path))
        {
            var trimmed = raw.Trim();
            if (!string.IsNullOrEmpty(trimmed) && !trimmed.StartsWith('#'))
            {
                set.Add(trimmed);
            }
        }

        return set;
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            var key = arg[2..];
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                result[key] = args[++i];
            }
            else
            {
                result[key] = "true";
            }
        }

        return result;
    }

    private static int ParseInt(Dictionary<string, string> opts, string key, int fallback) =>
        opts.TryGetValue(key, out var val) && int.TryParse(val, out var parsed) ? parsed : fallback;

    private static void WriteOutput(string content, string? outPath)
    {
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            WriteFileEnsuringDir(outPath, content);
        }
        else
        {
            Console.WriteLine(content);
        }
    }

    private static void WriteFileEnsuringDir(string path, string content)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(path, content);
    }

    private static int UnknownCommand(string cmd)
    {
        Console.Error.WriteLine($"Unknown command '{cmd}'. Run 'hytale-qa --help' for usage.");
        return 2;
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            "HytaleQA: Automated QA validation, log diagnostics, and CI tooling for Hytale packs and servers.\n\n" +
            "Commands:\n" +
            "  validate-pack <dir>     Validate manifest.json, Server/ JSON cross-refs, and Common/ assets\n" +
            "  validate-server <dir>   Validate dedicated server config.json, permissions.json, and worlds\n" +
            "  analyze-log <file>      Parse latest.log or .log.gz into deduplicated clusters and a bug report\n" +
            "  generate-fixture <dir>  Generate a deterministic synthetic Hytale asset pack for QA testing\n" +
            "  bench                   Benchmark validator throughput and memory budget on synthetic assets\n\n" +
            "Common options:\n" +
            "  --format <markdown|json|sarif|junit>\n" +
            "  --out <path>            Write primary output to a file instead of stdout\n" +
            "  --sarif-out <path>      Additionally emit SARIF 2.1.0\n" +
            "  --junit-out <path>      Additionally emit JUnit XML\n" +
            "  --json-out <path>       Additionally emit JSON report\n" +
            "  --known-ids <file>      Allowlist of base-game ItemIds (one per line)\n" +
            "  --strict                Fail quality gate on warnings as well as errors\n" +
            "  --max-warnings <N>      Fail quality gate if warning count exceeds N\n" +
            "  --fail-on-errors        Exit 1 from analyze-log when ERROR entries are present");
    }
}
