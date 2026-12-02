using System.Text.Json;
using System.Xml.Linq;
using HytaleQA.Core.Fixtures;
using HytaleQA.Core.Models;
using HytaleQA.Core.Reporting;
using HytaleQA.Core.Validation;

namespace HytaleQA.Tests;

public sealed class FixtureAndReportingTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"hytale-qa-gen-{Guid.NewGuid():N}");

    public FixtureAndReportingTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void SyntheticPackGenerator_CleanPackPassesStrictValidation()
    {
        SyntheticPackGenerator.Generate(_tempDir, new SyntheticPackSpec(ItemCount: 30, DropTableCount: 8, NpcCount: 4, InjectedFaults: 0));
        var report = new AssetPackValidator().Validate(_tempDir);

        Assert.True(report.Passes(new QualityGateOptions(Strict: true)));
        Assert.Empty(report.Issues);
    }

    [Fact]
    public void SyntheticPackGenerator_InjectedFaultsAreCaughtByValidator()
    {
        SyntheticPackGenerator.Generate(_tempDir, new SyntheticPackSpec(ItemCount: 10, DropTableCount: 2, NpcCount: 2, InjectedFaults: 3));
        var report = new AssetPackValidator().Validate(_tempDir);

        Assert.False(report.Passes());
        Assert.True(report.ErrorCount >= 3);
    }

    [Fact]
    public void ReportWriters_ProduceValidJsonSarifJUnitAndMarkdown()
    {
        var brokenPack = Path.Combine(TestPaths.RepoRoot, "samples", "packs", "broken-pack");
        var report = new AssetPackValidator().Validate(brokenPack);

        using var jsonDoc = JsonDocument.Parse(ReportWriters.ToJson(report));
        Assert.Equal("AssetPack", jsonDoc.RootElement.GetProperty("targetKind").GetString());

        using var sarifDoc = JsonDocument.Parse(ReportWriters.ToSarif(report));
        Assert.Equal("2.1.0", sarifDoc.RootElement.GetProperty("version").GetString());
        Assert.True(sarifDoc.RootElement.GetProperty("runs")[0].GetProperty("results").GetArrayLength() > 0);

        var junitXml = XDocument.Parse(ReportWriters.ToJUnitXml(report));
        var suite = junitXml.Root!.Element("testsuite")!;
        Assert.True(int.Parse(suite.Attribute("failures")!.Value) > 0);

        var md = ReportWriters.ToMarkdown(report);
        Assert.Contains("# HytaleQA AssetPack Report", md);
        Assert.Contains("HYT-", md);
    }
}
