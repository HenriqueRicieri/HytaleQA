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

    [Fact]
    public void HytaleEarlyAccessSaveLayout_PassesStrictGateWithArrayGroupsAndUsersMap()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"hytale-qa-srv-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(tempDir, "universe", "worlds", "default"));
            File.WriteAllText(Path.Combine(tempDir, "config.json"), """{ "Mods": {} }""");
            File.WriteAllText(Path.Combine(tempDir, "permissions.json"), """
            {
              "users": {
                "00000000-0000-4000-8000-000000000001": {
                  "groups": ["Adventure"]
                }
              },
              "groups": {
                "Default": [],
                "OP": ["*"]
              }
            }
            """);
            File.WriteAllText(Path.Combine(tempDir, "universe", "worlds", "default", "config.json"), """
            {
              "Version": 4,
              "IsSavingChunks": true,
              "DaytimeDurationSeconds": 1728,
              "NighttimeDurationSeconds": 1151,
              "Death": {
                "ItemsAmountLossPercentage": 50.0,
                "ItemsDurabilityLossPercentage": 10.0
              }
            }
            """);

            var report = new ServerConfigValidator().Validate(tempDir);

            Assert.True(report.Passes(new QualityGateOptions(Strict: true)));
            Assert.Empty(report.Issues);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void HytaleEarlyAccessSaveLayout_FlagsInvalidUserUuidAndOutOfRangeDeathLoss()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"hytale-qa-srv-bad-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(tempDir, "universe", "worlds", "default"));
            File.WriteAllText(Path.Combine(tempDir, "config.json"), """{ "Mods": {} }""");
            File.WriteAllText(Path.Combine(tempDir, "permissions.json"), """
            {
              "users": {
                "not-a-uuid": { "groups": ["OP"] }
              },
              "groups": {
                "OP": ["*"]
              }
            }
            """);
            File.WriteAllText(Path.Combine(tempDir, "universe", "worlds", "default", "config.json"), """
            {
              "DaytimeDurationSeconds": 0,
              "Death": {
                "ItemsAmountLossPercentage": 150.0
              }
            }
            """);

            var report = new ServerConfigValidator().Validate(tempDir);

            Assert.False(report.Passes());
            Assert.Contains(report.Issues, i => i.RuleId == RuleCatalog.ServerInvalidPermission);
            Assert.Contains(report.Issues, i => i.RuleId == RuleCatalog.ServerUnsafeSetting && i.Message.Contains("DaytimeDurationSeconds"));
            Assert.Contains(report.Issues, i => i.RuleId == RuleCatalog.ServerUnsafeSetting && i.Message.Contains("ItemsAmountLossPercentage"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
