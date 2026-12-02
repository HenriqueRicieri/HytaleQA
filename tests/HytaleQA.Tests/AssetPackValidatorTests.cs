using HytaleQA.Core.Fixtures;
using HytaleQA.Core.Models;
using HytaleQA.Core.Rules;
using HytaleQA.Core.Validation;

namespace HytaleQA.Tests;

public sealed class AssetPackValidatorTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"hytale-qa-pack-{Guid.NewGuid():N}");

    public AssetPackValidatorTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void SampleValidPack_PassesWithZeroIssues()
    {
        var validPack = Path.Combine(TestPaths.RepoRoot, "samples", "packs", "valid-pack");
        var validator = new AssetPackValidator();

        var report = validator.Validate(validPack);

        Assert.True(report.Passes(new QualityGateOptions(Strict: true)));
        Assert.Empty(report.Issues);
        Assert.True(report.FilesScanned >= 10);
    }

    [Fact]
    public void SampleBrokenPack_DetectsManifestDataRefsCasingPotAndOrphan()
    {
        var brokenPack = Path.Combine(TestPaths.RepoRoot, "samples", "packs", "broken-pack");
        var validator = new AssetPackValidator();

        var report = validator.Validate(brokenPack);

        Assert.False(report.Passes());
        Assert.Contains(report.Issues, i => i.RuleId == RuleCatalog.ManifestInvalidVersion);
        Assert.Contains(report.Issues, i => i.RuleId == RuleCatalog.DataDuplicateId);
        Assert.Contains(report.Issues, i => i.RuleId == RuleCatalog.DataInvalidJson);
        Assert.Contains(report.Issues, i => i.RuleId == RuleCatalog.DataInvalidRange);
        Assert.Contains(report.Issues, i => i.RuleId == RuleCatalog.RefMissingItem);
        Assert.Contains(report.Issues, i => i.RuleId == RuleCatalog.RefMissingAssetFile);
        Assert.Contains(report.Issues, i => i.RuleId == RuleCatalog.RefCaseMismatch);
        Assert.Contains(report.Issues, i => i.RuleId == RuleCatalog.AssetTextureNonPowerOfTwo);
        Assert.Contains(report.Issues, i => i.RuleId == RuleCatalog.AssetOrphanFile);
    }

    [Fact]
    public void KnownExternalItemIds_ResolvesBaseGameIngredients()
    {
        SyntheticPackGenerator.Generate(_tempDir, new SyntheticPackSpec(ItemCount: 2, DropTableCount: 0, NpcCount: 0));
        File.WriteAllText(Path.Combine(_tempDir, "Server", "Drops", "Generated", "base_drop.json"), """
        {
          "Drops": [
            { "ItemId": "Vanilla_Wood_Log", "MinDrop": 1, "MaxDrop": 2, "Chance": 0.5 }
          ]
        }
        """);

        var validator = new AssetPackValidator();
        var withoutAllowlist = validator.Validate(_tempDir);
        Assert.Contains(withoutAllowlist.Issues, i => i.RuleId == RuleCatalog.RefMissingItem);

        var withAllowlist = validator.Validate(
            _tempDir,
            new AssetPackValidationOptions(KnownExternalItemIds: new HashSet<string> { "Vanilla_Wood_Log" }));
        Assert.DoesNotContain(withAllowlist.Issues, i => i.RuleId == RuleCatalog.RefMissingItem);
        Assert.True(withAllowlist.Passes());
    }

    [Fact]
    public void CorruptPngAndEmptyOgg_AreFlaggedAsAssetIntegrityErrors()
    {
        SyntheticPackGenerator.Generate(_tempDir, new SyntheticPackSpec(ItemCount: 1, DropTableCount: 0, NpcCount: 0));
        File.WriteAllBytes(Path.Combine(_tempDir, "Common", "Icons", "Generated", "item_0000.png"), [1, 2, 3, 4]);
        Directory.CreateDirectory(Path.Combine(_tempDir, "Common", "Sounds"));
        File.WriteAllBytes(Path.Combine(_tempDir, "Common", "Sounds", "silent.ogg"), []);

        var validator = new AssetPackValidator();
        var report = validator.Validate(_tempDir);

        Assert.Contains(report.Issues, i => i.RuleId == RuleCatalog.AssetCorruptHeader);
        Assert.Contains(report.Issues, i => i.RuleId == RuleCatalog.AssetEmptyFile);
    }

    [Fact]
    public void EmptyDirectory_FailsQualityGateByDefault()
    {
        var emptyReport = new ValidationReport(_tempDir, "AssetPack", DateTimeOffset.UtcNow, 1, 0, []);

        Assert.False(emptyReport.Passes(new QualityGateOptions(FailOnEmpty: true)));
        Assert.Equal("FAILED_EMPTY", emptyReport.GateStatus(new QualityGateOptions(FailOnEmpty: true)));
        Assert.True(emptyReport.Passes(new QualityGateOptions(FailOnEmpty: false)));
    }
}

internal static class TestPaths
{
    public static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "HytaleQA.sln")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }

            throw new DirectoryNotFoundException("Could not find HytaleQA.sln.");
        }
    }
}
