using HytaleQA.Core.Models;
using HytaleQA.Core.Rules;
using HytaleQA.Core.Validation;

namespace HytaleQA.Tests;

public sealed class ManifestValidatorTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"hytale-qa-man-{Guid.NewGuid():N}");

    public ManifestValidatorTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void MissingManifest_ReportsError()
    {
        var validator = new ManifestValidator();
        var issues = validator.Validate(_tempDir, out var found);

        Assert.False(found);
        Assert.Contains(issues, i => i.RuleId == RuleCatalog.ManifestMissing && i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void ValidManifest_ReturnsNoIssues()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "Server"));
        File.WriteAllText(Path.Combine(_tempDir, "manifest.json"), """
        {
          "Group": "com.example",
          "Name": "ValidPack",
          "Version": "1.2.3-beta.1",
          "Main": "com.example.valid.ValidPlugin",
          "ServerVersion": ">=1.0.0",
          "Dependencies": { "Hytale:Core": ">=1.0.0" },
          "IncludesAssetPack": true
        }
        """);

        var validator = new ManifestValidator();
        var issues = validator.Validate(_tempDir, out var found);

        Assert.True(found);
        Assert.Empty(issues);
    }

    [Fact]
    public void InvalidVersionMainAndDependency_ReportsAllErrors()
    {
        File.WriteAllText(Path.Combine(_tempDir, "manifest.json"), """
        {
          "Group": "com.example",
          "Name": "BrokenPack",
          "Version": "v1",
          "Main": "BadClassName",
          "ServerVersion": "*",
          "Dependencies": { "NoColon": "" },
          "IncludesAssetPack": true
        }
        """);

        var validator = new ManifestValidator();
        var issues = validator.Validate(_tempDir, out _);

        Assert.Contains(issues, i => i.RuleId == RuleCatalog.ManifestInvalidVersion);
        Assert.Contains(issues, i => i.RuleId == RuleCatalog.ManifestInvalidMainClass);
        Assert.Contains(issues, i => i.RuleId == RuleCatalog.ManifestInvalidDependency);
        Assert.Contains(issues, i => i.RuleId == RuleCatalog.ManifestAssetPackMismatch && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void MalformedJson_ReportsSyntaxErrorWithLine()
    {
        File.WriteAllText(Path.Combine(_tempDir, "manifest.json"), "{\n  \"Group\": \"a\",\n}");

        var validator = new ManifestValidator();
        var issues = validator.Validate(_tempDir, out _);

        var err = Assert.Single(issues);
        Assert.Equal(RuleCatalog.ManifestInvalidJson, err.RuleId);
        Assert.NotNull(err.Line);
    }
}
