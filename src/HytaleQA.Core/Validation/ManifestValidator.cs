using System.Text.Json;
using System.Text.RegularExpressions;
using HytaleQA.Core.Models;
using HytaleQA.Core.Rules;

namespace HytaleQA.Core.Validation;

public sealed partial class ManifestValidator
{
    [GeneratedRegex(@"^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$")]
    private static partial Regex SemVerRegex();

    [GeneratedRegex(@"^[a-zA-Z_][a-zA-Z0-9_]*(\.[a-zA-Z_][a-zA-Z0-9_]*)+$")]
    private static partial Regex JavaClassRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_.-]+:[A-Za-z0-9_.-]+$")]
    private static partial Regex DependencyKeyRegex();

    public IReadOnlyList<ValidationIssue> Validate(string packRoot, out bool manifestFound)
    {
        var issues = new List<ValidationIssue>();
        var manifestPath = Path.Combine(packRoot, "manifest.json");
        manifestFound = File.Exists(manifestPath);

        if (!manifestFound)
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.ManifestMissing,
                IssueSeverity.Error,
                "Manifest",
                "manifest.json",
                "Pack root is missing manifest.json.",
                Suggestion: "Add a manifest.json declaring Group, Name, Version, and ServerVersion."));
            return issues;
        }

        JsonDocument doc;
        try
        {
            using var stream = File.OpenRead(manifestPath);
            doc = JsonDocument.Parse(stream);
        }
        catch (JsonException ex)
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.ManifestInvalidJson,
                IssueSeverity.Error,
                "Manifest",
                "manifest.json",
                $"Invalid JSON in manifest.json: {ex.Message}",
                Line: ex.LineNumber is long ln ? (int)ln + 1 : null,
                Suggestion: "Fix the JSON syntax error before packaging or loading the pack."));
            return issues;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.ManifestInvalidJson,
                    IssueSeverity.Error,
                    "Manifest",
                    "manifest.json",
                    "manifest.json root element must be a JSON object."));
                return issues;
            }

            var root = doc.RootElement;
            RequireNonEmptyString(root, "Group", issues);
            RequireNonEmptyString(root, "Name", issues);
            var version = RequireNonEmptyString(root, "Version", issues);
            RequireNonEmptyString(root, "ServerVersion", issues);

            if (!string.IsNullOrWhiteSpace(version) && !SemVerRegex().IsMatch(version))
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.ManifestInvalidVersion,
                    IssueSeverity.Error,
                    "Manifest",
                    "manifest.json",
                    $"Version '{version}' does not follow semantic versioning (MAJOR.MINOR.PATCH).",
                    Suggestion: "Use a SemVer value such as '1.0.0' or '1.2.0-beta.1'."));
            }

            if (root.TryGetProperty("Main", out var mainProp) && mainProp.ValueKind == JsonValueKind.String)
            {
                var mainVal = mainProp.GetString();
                if (!string.IsNullOrWhiteSpace(mainVal) && !JavaClassRegex().IsMatch(mainVal))
                {
                    issues.Add(new ValidationIssue(
                        RuleCatalog.ManifestInvalidMainClass,
                        IssueSeverity.Error,
                        "Manifest",
                        "manifest.json",
                        $"Main entry point '{mainVal}' is not a valid fully-qualified Java class name.",
                        Suggestion: "Use a package-qualified class name such as 'com.example.mod.MyPlugin'."));
                }
            }

            ValidateDependencies(root, "Dependencies", issues);
            ValidateDependencies(root, "OptionalDependencies", issues);

            var hasContentDirs = Directory.Exists(Path.Combine(packRoot, "Server"))
                || Directory.Exists(Path.Combine(packRoot, "Common"));

            if (root.TryGetProperty("IncludesAssetPack", out var includesProp) &&
                includesProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                var includesAssets = includesProp.GetBoolean();
                if (includesAssets && !hasContentDirs)
                {
                    issues.Add(new ValidationIssue(
                        RuleCatalog.ManifestAssetPackMismatch,
                        IssueSeverity.Warning,
                        "Manifest",
                        "manifest.json",
                        "IncludesAssetPack is true, but neither Server/ nor Common/ exists in the pack.",
                        Suggestion: "Set IncludesAssetPack to false or add the missing asset directories."));
                }
                else if (!includesAssets && hasContentDirs)
                {
                    issues.Add(new ValidationIssue(
                        RuleCatalog.ManifestAssetPackMismatch,
                        IssueSeverity.Warning,
                        "Manifest",
                        "manifest.json",
                        "Server/ or Common/ assets exist, but IncludesAssetPack is false.",
                        Suggestion: "Set IncludesAssetPack to true so the server loads bundled data assets."));
                }
            }
        }

        return issues;
    }

    private static string? RequireNonEmptyString(JsonElement root, string propertyName, List<ValidationIssue> issues)
    {
        if (!root.TryGetProperty(propertyName, out var prop) ||
            prop.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(prop.GetString()))
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.ManifestMissingField,
                IssueSeverity.Error,
                "Manifest",
                "manifest.json",
                $"Required manifest field '{propertyName}' is missing or empty.",
                Suggestion: $"Add a non-empty string for '{propertyName}' in manifest.json."));
            return null;
        }

        return prop.GetString();
    }

    private static void ValidateDependencies(JsonElement root, string propertyName, List<ValidationIssue> issues)
    {
        if (!root.TryGetProperty(propertyName, out var deps))
        {
            return;
        }

        if (deps.ValueKind != JsonValueKind.Object)
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.ManifestInvalidDependency,
                IssueSeverity.Error,
                "Manifest",
                "manifest.json",
                $"'{propertyName}' must be a JSON object mapping 'Group:Name' to a version constraint."));
            return;
        }

        foreach (var dep in deps.EnumerateObject())
        {
            if (!DependencyKeyRegex().IsMatch(dep.Name))
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.ManifestInvalidDependency,
                    IssueSeverity.Error,
                    "Manifest",
                    "manifest.json",
                    $"Dependency key '{dep.Name}' in '{propertyName}' must use 'Group:Name' format.",
                    Suggestion: "Format dependency identifiers as 'Namespace:PackName', e.g. 'Hytale:Core'."));
            }

            if (dep.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(dep.Value.GetString()))
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.ManifestInvalidDependency,
                    IssueSeverity.Error,
                    "Manifest",
                    "manifest.json",
                    $"Dependency '{dep.Name}' in '{propertyName}' must specify a non-empty version constraint."));
            }
        }
    }
}
