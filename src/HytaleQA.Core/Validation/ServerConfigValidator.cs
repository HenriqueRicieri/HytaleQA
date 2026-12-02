using System.Diagnostics;
using System.Text.Json;
using HytaleQA.Core.Models;
using HytaleQA.Core.Rules;

namespace HytaleQA.Core.Validation;

public sealed class ServerConfigValidator
{
    public ValidationReport Validate(string serverRoot)
    {
        var started = DateTimeOffset.UtcNow;
        var sw = Stopwatch.StartNew();
        var issues = new List<ValidationIssue>();
        var filesScanned = 0;

        if (!Directory.Exists(serverRoot))
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.ServerMissingConfig,
                IssueSeverity.Error,
                "ServerConfig",
                serverRoot,
                $"Server directory does not exist: '{serverRoot}'."));
            sw.Stop();
            return new ValidationReport(serverRoot, "ServerConfig", started, sw.ElapsedMilliseconds, 0, issues);
        }

        var configPath = Path.Combine(serverRoot, "config.json");
        if (!File.Exists(configPath))
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.ServerMissingConfig,
                IssueSeverity.Error,
                "ServerConfig",
                "config.json",
                "Dedicated server root is missing config.json."));
        }
        else
        {
            filesScanned++;
            ValidateRootConfig(configPath, issues);
        }

        var permissionsPath = Path.Combine(serverRoot, "permissions.json");
        if (File.Exists(permissionsPath))
        {
            filesScanned++;
            ValidatePermissions(permissionsPath, issues);
        }

        foreach (var listFile in new[] { "whitelist.json", "bans.json" })
        {
            var path = Path.Combine(serverRoot, listFile);
            if (!File.Exists(path))
            {
                continue;
            }

            filesScanned++;
            ValidateJsonSyntaxOnly(path, listFile, issues);
        }

        var worldsDir = Path.Combine(serverRoot, "universe", "worlds");
        if (Directory.Exists(worldsDir))
        {
            foreach (var worldDir in Directory.EnumerateDirectories(worldsDir))
            {
                var worldConfig = Path.Combine(worldDir, "config.json");
                if (!File.Exists(worldConfig))
                {
                    continue;
                }

                filesScanned++;
                var relPath = Path.GetRelativePath(serverRoot, worldConfig).Replace('\\', '/');
                ValidateWorldConfig(worldConfig, relPath, issues);
            }
        }

        sw.Stop();
        return new ValidationReport(serverRoot, "ServerConfig", started, sw.ElapsedMilliseconds, filesScanned, issues);
    }

    private static void ValidateRootConfig(string fullPath, List<ValidationIssue> issues)
    {
        if (!TryParseObject(fullPath, "config.json", issues, out var doc))
        {
            return;
        }

        using (doc)
        {
            var root = doc.RootElement;
            var hasServerNameProp = root.TryGetProperty("ServerName", out var nameProp);
            var isDedicatedConfig = hasServerNameProp ||
                root.TryGetProperty("MaxPlayers", out _) ||
                root.TryGetProperty("MaxViewRadius", out _) ||
                root.TryGetProperty("Version", out _) ||
                root.TryGetProperty("MOTD", out _);

            if (isDedicatedConfig &&
                (!hasServerNameProp ||
                 nameProp.ValueKind != JsonValueKind.String ||
                 string.IsNullOrWhiteSpace(nameProp.GetString())))
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.ServerUnsafeSetting,
                    IssueSeverity.Warning,
                    "ServerConfig",
                    "config.json",
                    "ServerName is empty or missing."));
            }

            if (root.TryGetProperty("MaxPlayers", out var maxPlayersProp))
            {
                if (!maxPlayersProp.TryGetInt32(out var maxPlayers) || maxPlayers <= 0)
                {
                    issues.Add(new ValidationIssue(
                        RuleCatalog.ServerUnsafeSetting,
                        IssueSeverity.Error,
                        "ServerConfig",
                        "config.json",
                        "MaxPlayers must be a positive integer."));
                }
                else if (maxPlayers > 500)
                {
                    issues.Add(new ValidationIssue(
                        RuleCatalog.ServerUnsafeSetting,
                        IssueSeverity.Warning,
                        "ServerConfig",
                        "config.json",
                        $"MaxPlayers is set to {maxPlayers}; verify JVM heap and tick budget under load."));
                }
            }

            if (root.TryGetProperty("MaxViewRadius", out var viewProp))
            {
                if (!viewProp.TryGetInt32(out var radius) || radius < 2)
                {
                    issues.Add(new ValidationIssue(
                        RuleCatalog.ServerUnsafeSetting,
                        IssueSeverity.Error,
                        "ServerConfig",
                        "config.json",
                        "MaxViewRadius must be an integer >= 2."));
                }
                else if (radius > 32)
                {
                    issues.Add(new ValidationIssue(
                        RuleCatalog.ServerUnsafeSetting,
                        IssueSeverity.Warning,
                        "ServerConfig",
                        "config.json",
                        $"MaxViewRadius ({radius}) exceeds 32 chunks and can trigger OOM crashes during chunk generation.",
                        Suggestion: "Keep MaxViewRadius at 32 or lower unless running a high-memory benchmark host."));
                }
            }
        }
    }

    private static void ValidatePermissions(string fullPath, List<ValidationIssue> issues)
    {
        if (!TryParseObject(fullPath, "permissions.json", issues, out var doc))
        {
            return;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.TryGetProperty("operators", out var opsProp) && opsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var op in opsProp.EnumerateArray())
                {
                    if (op.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (!op.TryGetProperty("uuid", out var uuidProp) ||
                        uuidProp.ValueKind != JsonValueKind.String ||
                        !Guid.TryParse(uuidProp.GetString(), out _))
                    {
                        issues.Add(new ValidationIssue(
                            RuleCatalog.ServerInvalidPermission,
                            IssueSeverity.Error,
                            "ServerConfig",
                            "permissions.json",
                            $"Operator entry has invalid UUID '{(uuidProp.ValueKind == JsonValueKind.String ? uuidProp.GetString() : "<missing>")}'.",
                            Suggestion: "Use a valid RFC 4122 UUID for each operator."));
                    }

                    if (op.TryGetProperty("level", out var lvlProp) &&
                        (!lvlProp.TryGetInt32(out var lvl) || lvl < 0 || lvl > 4))
                    {
                        issues.Add(new ValidationIssue(
                            RuleCatalog.ServerInvalidPermission,
                            IssueSeverity.Error,
                            "ServerConfig",
                            "permissions.json",
                            $"Operator permission level must be between 0 and 4 (found {lvlProp})."));
                    }
                }
            }

            if (root.TryGetProperty("users", out var usersProp))
            {
                if (usersProp.ValueKind != JsonValueKind.Object)
                {
                    issues.Add(new ValidationIssue(
                        RuleCatalog.ServerInvalidPermission,
                        IssueSeverity.Error,
                        "ServerConfig",
                        "permissions.json",
                        "'users' must be a JSON object mapping player UUIDs to permission entries."));
                }
                else
                {
                    foreach (var user in usersProp.EnumerateObject())
                    {
                        if (!Guid.TryParse(user.Name, out _))
                        {
                            issues.Add(new ValidationIssue(
                                RuleCatalog.ServerInvalidPermission,
                                IssueSeverity.Error,
                                "ServerConfig",
                                "permissions.json",
                                $"User entry key '{user.Name}' is not a valid RFC 4122 UUID.",
                                Suggestion: "Use a valid RFC 4122 UUID as the key under 'users'."));
                        }

                        if (user.Value.ValueKind != JsonValueKind.Object)
                        {
                            issues.Add(new ValidationIssue(
                                RuleCatalog.ServerInvalidPermission,
                                IssueSeverity.Error,
                                "ServerConfig",
                                "permissions.json",
                                $"User entry '{user.Name}' must be a JSON object."));
                            continue;
                        }

                        if (user.Value.TryGetProperty("groups", out var userGroupsProp))
                        {
                            if (userGroupsProp.ValueKind != JsonValueKind.Array ||
                                userGroupsProp.EnumerateArray().Any(g => g.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(g.GetString())))
                            {
                                issues.Add(new ValidationIssue(
                                    RuleCatalog.ServerInvalidPermission,
                                    IssueSeverity.Error,
                                    "ServerConfig",
                                    "permissions.json",
                                    $"User entry '{user.Name}' has an invalid 'groups' array."));
                            }
                        }
                    }
                }
            }

            if (root.TryGetProperty("groups", out var groupsProp) && groupsProp.ValueKind == JsonValueKind.Object)
            {
                foreach (var group in groupsProp.EnumerateObject())
                {
                    if (group.Value.ValueKind == JsonValueKind.Array)
                    {
                        if (group.Value.EnumerateArray().Any(p => p.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.GetString())))
                        {
                            issues.Add(new ValidationIssue(
                                RuleCatalog.ServerInvalidPermission,
                                IssueSeverity.Error,
                                "ServerConfig",
                                "permissions.json",
                                $"Permission group '{group.Name}' contains a non-string or empty permission entry."));
                        }
                    }
                    else if (group.Value.ValueKind == JsonValueKind.Object &&
                             group.Value.TryGetProperty("permissions", out var permsProp) &&
                             permsProp.ValueKind == JsonValueKind.Array)
                    {
                        if (permsProp.EnumerateArray().Any(p => p.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.GetString())))
                        {
                            issues.Add(new ValidationIssue(
                                RuleCatalog.ServerInvalidPermission,
                                IssueSeverity.Error,
                                "ServerConfig",
                                "permissions.json",
                                $"Permission group '{group.Name}' contains a non-string or empty permission entry."));
                        }
                    }
                    else
                    {
                        issues.Add(new ValidationIssue(
                            RuleCatalog.ServerInvalidPermission,
                            IssueSeverity.Error,
                            "ServerConfig",
                            "permissions.json",
                            $"Permission group '{group.Name}' must be an array of permission strings or an object with a 'permissions' array."));
                    }
                }
            }
        }
    }

    private static void ValidateWorldConfig(string fullPath, string relPath, List<ValidationIssue> issues)
    {
        if (!TryParseObject(fullPath, relPath, issues, out var doc))
        {
            return;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.TryGetProperty("IsSavingChunks", out var saveProp) &&
                saveProp.ValueKind == JsonValueKind.False)
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.ServerWorldSaveDisabled,
                    IssueSeverity.Warning,
                    "ServerConfig",
                    relPath,
                    "IsSavingChunks is false; block and world edits will be lost on restart.",
                    Suggestion: "Set IsSavingChunks to true for persistent worlds, or keep false only for ephemeral test arenas."));
            }

            if (root.TryGetProperty("TimeSettings", out var timeProp) &&
                timeProp.ValueKind == JsonValueKind.Object &&
                timeProp.TryGetProperty("TimeSpeedMultiplier", out var multProp) &&
                multProp.TryGetDouble(out var mult) &&
                mult < 0)
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.ServerUnsafeSetting,
                    IssueSeverity.Error,
                    "ServerConfig",
                    relPath,
                    $"TimeSpeedMultiplier cannot be negative ({mult})."));
            }

            foreach (var durationField in new[] { "DaytimeDurationSeconds", "NighttimeDurationSeconds" })
            {
                if (root.TryGetProperty(durationField, out var durProp) &&
                    (durProp.ValueKind != JsonValueKind.Number || !durProp.TryGetDouble(out var dur) || dur <= 0))
                {
                    issues.Add(new ValidationIssue(
                        RuleCatalog.ServerUnsafeSetting,
                        IssueSeverity.Error,
                        "ServerConfig",
                        relPath,
                        $"{durationField} must be a positive number."));
                }
            }

            if (root.TryGetProperty("Death", out var deathProp) && deathProp.ValueKind == JsonValueKind.Object)
            {
                foreach (var pctField in new[] { "ItemsAmountLossPercentage", "ItemsDurabilityLossPercentage" })
                {
                    if (deathProp.TryGetProperty(pctField, out var pctProp) &&
                        pctProp.ValueKind == JsonValueKind.Number &&
                        pctProp.TryGetDouble(out var pct) &&
                        (pct < 0.0 || pct > 100.0))
                    {
                        issues.Add(new ValidationIssue(
                            RuleCatalog.ServerUnsafeSetting,
                            IssueSeverity.Error,
                            "ServerConfig",
                            relPath,
                            $"Death.{pctField} ({pct}) must be between 0 and 100."));
                    }
                }
            }
        }
    }

    private static void ValidateJsonSyntaxOnly(string fullPath, string relPath, List<ValidationIssue> issues)
    {
        try
        {
            using var stream = File.OpenRead(fullPath);
            using var _ = JsonDocument.Parse(stream);
        }
        catch (JsonException ex)
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.ServerInvalidJson,
                IssueSeverity.Error,
                "ServerConfig",
                relPath,
                $"Invalid JSON syntax in {relPath}: {ex.Message}",
                Line: ex.LineNumber is long ln ? (int)ln + 1 : null));
        }
    }

    private static bool TryParseObject(
        string fullPath,
        string relPath,
        List<ValidationIssue> issues,
        out JsonDocument doc)
    {
        try
        {
            using var stream = File.OpenRead(fullPath);
            doc = JsonDocument.Parse(stream);
        }
        catch (JsonException ex)
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.ServerInvalidJson,
                IssueSeverity.Error,
                "ServerConfig",
                relPath,
                $"Invalid JSON in {relPath}: {ex.Message}",
                Line: ex.LineNumber is long ln ? (int)ln + 1 : null));
            doc = null!;
            return false;
        }

        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            doc.Dispose();
            issues.Add(new ValidationIssue(
                RuleCatalog.ServerInvalidJson,
                IssueSeverity.Error,
                "ServerConfig",
                relPath,
                $"{relPath} root must be a JSON object."));
            doc = null!;
            return false;
        }

        return true;
    }
}
