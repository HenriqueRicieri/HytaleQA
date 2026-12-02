using HytaleQA.Core.Models;
using HytaleQA.Core.Rules;
using HytaleQA.Core.Validation;

namespace HytaleQA.Tests;

public sealed class ServerConfigValidatorTests
{
    [Fact]
    public void SampleValidServer_PassesStrictGate()
    {
        var dir = Path.Combine(TestPaths.RepoRoot, "samples", "server", "valid-server");
        var validator = new ServerConfigValidator();

        var report = validator.Validate(dir);

        Assert.True(report.Passes(new QualityGateOptions(Strict: true)));
        Assert.Equal(3, report.FilesScanned);
        Assert.Empty(report.Issues);
    }

    [Fact]
    public void SampleBrokenServer_DetectsUnsafeSettingsBadPermissionsAndChunkSaveDisabled()
    {
        var dir = Path.Combine(TestPaths.RepoRoot, "samples", "server", "broken-server");
        var validator = new ServerConfigValidator();

        var report = validator.Validate(dir);

        Assert.False(report.Passes());
        Assert.Contains(report.Issues, i => i.RuleId == RuleCatalog.ServerUnsafeSetting && i.Severity == IssueSeverity.Error);
        Assert.Contains(report.Issues, i => i.RuleId == RuleCatalog.ServerInvalidPermission);
        Assert.Contains(report.Issues, i => i.RuleId == RuleCatalog.ServerWorldSaveDisabled && i.Severity == IssueSeverity.Warning);
    }
}
