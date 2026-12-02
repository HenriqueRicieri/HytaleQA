using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using HytaleQA.Core.Models;
using HytaleQA.Core.Rules;

namespace HytaleQA.Core.Validation;

public sealed record AssetPackValidationOptions(
    IReadOnlySet<string>? KnownExternalItemIds = null,
    bool ReportOrphanAssets = true,
    bool CheckTexturePowerOfTwo = true);

public sealed class AssetPackValidator
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] OggSignature = [0x4F, 0x67, 0x67, 0x53];

    private readonly ManifestValidator _manifestValidator = new();

    public ValidationReport Validate(string packRoot, AssetPackValidationOptions? options = null)
    {
        var opts = options ?? new AssetPackValidationOptions();
        var started = DateTimeOffset.UtcNow;
        var sw = Stopwatch.StartNew();
        var issues = new List<ValidationIssue>();
        var filesScanned = 0;

        if (!Directory.Exists(packRoot))
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.ManifestMissing,
                IssueSeverity.Error,
                "Manifest",
                packRoot,
                $"Pack directory does not exist: '{packRoot}'."));
            sw.Stop();
            return new ValidationReport(packRoot, "AssetPack", started, sw.ElapsedMilliseconds, 0, issues);
        }

        issues.AddRange(_manifestValidator.Validate(packRoot, out var manifestFound));
        if (manifestFound)
        {
            filesScanned++;
        }

        var commonDir = Path.Combine(packRoot, "Common");
        var commonExactPaths = new HashSet<string>(StringComparer.Ordinal);
        var commonIgnoreCaseMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var referencedCommonPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(commonDir))
        {
            foreach (var file in Directory.EnumerateFiles(commonDir, "*", SearchOption.AllDirectories))
            {
                filesScanned++;
                var relCommon = NormalizeRelPath(Path.GetRelativePath(commonDir, file));
                var relPack = "Common/" + relCommon;
                commonExactPaths.Add(relCommon);
                commonIgnoreCaseMap.TryAdd(relCommon, relCommon);

                ValidateBinaryAsset(file, relPack, opts, issues);
            }
        }

        var declaredItems = new Dictionary<string, string>(StringComparer.Ordinal);
        var declaredNpcs = new Dictionary<string, string>(StringComparer.Ordinal);
        var declaredBlocks = new Dictionary<string, string>(StringComparer.Ordinal);
        var itemReferences = new List<(string ItemId, string SourceFile, string Context)>();
        var assetReferences = new List<(string AssetRelPath, string SourceFile, string Property)>();

        var serverDir = Path.Combine(packRoot, "Server");
        if (Directory.Exists(serverDir))
        {
            foreach (var file in Directory.EnumerateFiles(serverDir, "*.json", SearchOption.AllDirectories))
            {
                filesScanned++;
                var relPack = NormalizeRelPath(Path.GetRelativePath(packRoot, file));
                var relServer = NormalizeRelPath(Path.GetRelativePath(serverDir, file));

                JsonDocument doc;
                try
                {
                    using var stream = File.OpenRead(file);
                    doc = JsonDocument.Parse(stream);
                }
                catch (JsonException ex)
                {
                    issues.Add(new ValidationIssue(
                        RuleCatalog.DataInvalidJson,
                        IssueSeverity.Error,
                        "Data",
                        relPack,
                        $"Invalid JSON syntax: {ex.Message}",
                        Line: ex.LineNumber is long ln ? (int)ln + 1 : null,
                        Suggestion: "Fix the malformed JSON before shipping the pack."));
                    continue;
                }

                using (doc)
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        issues.Add(new ValidationIssue(
                            RuleCatalog.DataInvalidJson,
                            IssueSeverity.Error,
                            "Data",
                            relPack,
                            "Server content file root must be a JSON object."));
                        continue;
                    }

                    var root = doc.RootElement;
                    if (IsItemFile(relServer))
                    {
                        InspectItemFile(root, relPack, declaredItems, itemReferences, assetReferences, issues);
                    }
                    else if (IsDropFile(relServer))
                    {
                        InspectDropFile(root, relPack, itemReferences, issues);
                    }
                    else if (IsNpcFile(relServer))
                    {
                        InspectNpcFile(root, relPack, declaredNpcs, itemReferences, assetReferences, issues);
                    }
                    else if (IsBlockFile(relServer))
                    {
                        InspectBlockFile(root, relPack, declaredBlocks, assetReferences, issues);
                    }
                    else
                    {
                        CollectCommonPathFields(root, relPack, assetReferences);
                    }
                }
            }
        }

        foreach (var (itemId, sourceFile, context) in itemReferences)
        {
            if (declaredItems.ContainsKey(itemId) ||
                declaredBlocks.ContainsKey(itemId) ||
                (opts.KnownExternalItemIds?.Contains(itemId) ?? false))
            {
                continue;
            }

            issues.Add(new ValidationIssue(
                RuleCatalog.RefMissingItem,
                IssueSeverity.Error,
                "CrossReference",
                sourceFile,
                $"Unresolved ItemId '{itemId}' referenced in {context}.",
                Suggestion: "Define this item under Server/Item/Items/ or add base-game IDs via --known-ids."));
        }

        foreach (var (rawAssetPath, sourceFile, property) in assetReferences)
        {
            var normalized = NormalizeRelPath(rawAssetPath);
            if (normalized.StartsWith("Common/", StringComparison.OrdinalIgnoreCase))
            {
                normalized = normalized["Common/".Length..];
            }

            referencedCommonPaths.Add(normalized);

            if (commonExactPaths.Contains(normalized))
            {
                continue;
            }

            if (commonIgnoreCaseMap.TryGetValue(normalized, out var actualPath))
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.RefCaseMismatch,
                    IssueSeverity.Error,
                    "CrossReference",
                    sourceFile,
                    $"Property '{property}' references 'Common/{normalized}', but file on disk is 'Common/{actualPath}'.",
                    Suggestion: $"Update the path casing to '{actualPath}' so Linux dedicated servers can load it."));
                continue;
            }

            issues.Add(new ValidationIssue(
                RuleCatalog.RefMissingAssetFile,
                IssueSeverity.Error,
                "CrossReference",
                sourceFile,
                $"Property '{property}' references missing asset 'Common/{normalized}'.",
                Suggestion: "Add the missing asset under Common/ or fix the relative path."));
        }

        if (opts.ReportOrphanAssets && commonExactPaths.Count > 0)
        {
            foreach (var asset in commonExactPaths.OrderBy(p => p, StringComparer.Ordinal))
            {
                if (!referencedCommonPaths.Contains(asset))
                {
                    issues.Add(new ValidationIssue(
                        RuleCatalog.AssetOrphanFile,
                        IssueSeverity.Warning,
                        "AssetIntegrity",
                        "Common/" + asset,
                        $"Asset 'Common/{asset}' is not referenced by any Server/ JSON file.",
                        Suggestion: "Remove unused files to keep pack sync size small or wire it into a Server/ definition."));
                }
            }
        }

        sw.Stop();
        return new ValidationReport(packRoot, "AssetPack", started, sw.ElapsedMilliseconds, filesScanned, issues);
    }

    private static void InspectItemFile(
        JsonElement root,
        string relPack,
        Dictionary<string, string> declaredItems,
        List<(string ItemId, string SourceFile, string Context)> itemReferences,
        List<(string AssetRelPath, string SourceFile, string Property)> assetReferences,
        List<ValidationIssue> issues)
    {
        var id = ReadRequiredId(root, relPack, "Item", declaredItems, issues);
        if (root.TryGetProperty("MaxStack", out var maxStackProp))
        {
            if (maxStackProp.ValueKind != JsonValueKind.Number || !maxStackProp.TryGetInt32(out var maxStack) || maxStack <= 0)
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.DataInvalidRange,
                    IssueSeverity.Error,
                    "Data",
                    relPack,
                    "Item MaxStack must be a positive integer.",
                    Suggestion: "Set MaxStack to 1 or greater (for example 1, 16, or 64)."));
            }
        }

        if (root.TryGetProperty("ItemLevel", out var levelProp) &&
            levelProp.ValueKind == JsonValueKind.Number &&
            levelProp.TryGetInt32(out var itemLevel) &&
            itemLevel < 0)
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.DataInvalidRange,
                IssueSeverity.Error,
                "Data",
                relPack,
                $"Item '{id ?? relPack}' has negative ItemLevel ({itemLevel})."));
        }

        CollectCommonPathFields(root, relPack, assetReferences);

        if (root.TryGetProperty("Recipe", out var recipeProp) && recipeProp.ValueKind == JsonValueKind.Object)
        {
            if (recipeProp.TryGetProperty("TimeSeconds", out var timeProp) &&
                timeProp.ValueKind == JsonValueKind.Number &&
                timeProp.TryGetDouble(out var secs) &&
                secs < 0)
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.DataInvalidRange,
                    IssueSeverity.Error,
                    "Data",
                    relPack,
                    $"Recipe TimeSeconds cannot be negative ({secs})."));
            }

            if (recipeProp.TryGetProperty("Input", out var inputsProp) && inputsProp.ValueKind == JsonValueKind.Array)
            {
                var inputCount = 0;
                foreach (var input in inputsProp.EnumerateArray())
                {
                    inputCount++;
                    if (input.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (input.TryGetProperty("ItemId", out var inputIdProp) &&
                        inputIdProp.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(inputIdProp.GetString()))
                    {
                        itemReferences.Add((inputIdProp.GetString()!, relPack, "Recipe.Input"));
                    }
                    else if (input.TryGetProperty("ResourceTypeId", out var resTypeProp) &&
                             resTypeProp.ValueKind == JsonValueKind.String &&
                             !string.IsNullOrWhiteSpace(resTypeProp.GetString()))
                    {
                        // Hytale Early Access recipes can reference a resource tag/category via ResourceTypeId instead of a specific ItemId.
                    }
                    else
                    {
                        issues.Add(new ValidationIssue(
                            RuleCatalog.DataMissingRequiredField,
                            IssueSeverity.Error,
                            "Data",
                            relPack,
                            "Recipe.Input entry must specify ItemId or ResourceTypeId."));
                    }

                    if (input.TryGetProperty("Quantity", out var qtyProp) &&
                        qtyProp.ValueKind == JsonValueKind.Number &&
                        qtyProp.TryGetInt32(out var qty) &&
                        qty <= 0)
                    {
                        issues.Add(new ValidationIssue(
                            RuleCatalog.DataInvalidRange,
                            IssueSeverity.Error,
                            "Data",
                            relPack,
                            $"Recipe.Input Quantity must be greater than 0 (found {qty})."));
                    }
                }

                if (inputCount == 0)
                {
                    issues.Add(new ValidationIssue(
                        RuleCatalog.DataEmptyCollection,
                        IssueSeverity.Warning,
                        "Data",
                        relPack,
                        "Recipe.Input array is empty."));
                }
            }
        }
    }

    private static void InspectDropFile(
        JsonElement root,
        string relPack,
        List<(string ItemId, string SourceFile, string Context)> itemReferences,
        List<ValidationIssue> issues)
    {
        if (root.TryGetProperty("Container", out var containerProp) && containerProp.ValueKind == JsonValueKind.Object)
        {
            InspectDropContainer(containerProp, relPack, itemReferences, issues);
            return;
        }

        if (!root.TryGetProperty("Drops", out var dropsProp) || dropsProp.ValueKind != JsonValueKind.Array)
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.DataMissingRequiredField,
                IssueSeverity.Error,
                "Data",
                relPack,
                "Drop table file must declare a 'Container' object or a 'Drops' array."));
            return;
        }

        var count = 0;
        foreach (var entry in dropsProp.EnumerateArray())
        {
            count++;
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (entry.TryGetProperty("ItemId", out var itemProp) &&
                itemProp.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(itemProp.GetString()))
            {
                itemReferences.Add((itemProp.GetString()!, relPack, "Drops"));
            }
            else
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.DataMissingRequiredField,
                    IssueSeverity.Error,
                    "Data",
                    relPack,
                    "Drop entry is missing required 'ItemId'."));
            }

            var minDrop = 0;
            var maxDrop = 0;
            var hasMin = entry.TryGetProperty("MinDrop", out var minProp) && minProp.TryGetInt32(out minDrop);
            var hasMax = entry.TryGetProperty("MaxDrop", out var maxProp) && maxProp.TryGetInt32(out maxDrop);
            if (hasMin && minDrop < 0)
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.DataInvalidRange,
                    IssueSeverity.Error,
                    "Data",
                    relPack,
                    $"Drop MinDrop cannot be negative (found {minDrop})."));
            }

            if (hasMin && hasMax && maxDrop < minDrop)
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.DataInvalidRange,
                    IssueSeverity.Error,
                    "Data",
                    relPack,
                    $"Drop MaxDrop ({maxDrop}) is lower than MinDrop ({minDrop})."));
            }

            if (entry.TryGetProperty("Chance", out var chanceProp) &&
                chanceProp.ValueKind == JsonValueKind.Number &&
                chanceProp.TryGetDouble(out var chance) &&
                (chance < 0.0 || chance > 1.0))
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.DataInvalidRange,
                    IssueSeverity.Error,
                    "Data",
                    relPack,
                    $"Drop Chance ({chance}) must be between 0.0 and 1.0."));
            }
        }

        if (count == 0)
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.DataEmptyCollection,
                IssueSeverity.Warning,
                "Data",
                relPack,
                "Drop table 'Drops' array is empty."));
        }
    }

    private static void InspectDropContainer(
        JsonElement container,
        string relPack,
        List<(string ItemId, string SourceFile, string Context)> itemReferences,
        List<ValidationIssue> issues)
    {
        var type = container.TryGetProperty("Type", out var typeProp) && typeProp.ValueKind == JsonValueKind.String
            ? typeProp.GetString()
            : null;

        if (string.IsNullOrWhiteSpace(type))
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.DataMissingRequiredField,
                IssueSeverity.Error,
                "Data",
                relPack,
                "Drop Container entry is missing required string field 'Type'."));
        }

        if (container.TryGetProperty("Weight", out var weightProp) &&
            weightProp.ValueKind == JsonValueKind.Number &&
            weightProp.TryGetDouble(out var weight) &&
            weight < 0)
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.DataInvalidRange,
                IssueSeverity.Error,
                "Data",
                relPack,
                $"Drop Container Weight cannot be negative (found {weight})."));
        }

        if (container.TryGetProperty("Item", out var itemObj) && itemObj.ValueKind == JsonValueKind.Object)
        {
            if (itemObj.TryGetProperty("ItemId", out var itemIdProp) &&
                itemIdProp.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(itemIdProp.GetString()))
            {
                itemReferences.Add((itemIdProp.GetString()!, relPack, "Container.Item"));
            }
            else
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.DataMissingRequiredField,
                    IssueSeverity.Error,
                    "Data",
                    relPack,
                    "Drop Container.Item is missing required 'ItemId'."));
            }

            var minQty = 0;
            var maxQty = 0;
            var hasMin = itemObj.TryGetProperty("QuantityMin", out var minProp) && minProp.TryGetInt32(out minQty);
            var hasMax = itemObj.TryGetProperty("QuantityMax", out var maxProp) && maxProp.TryGetInt32(out maxQty);
            if (hasMin && minQty < 0)
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.DataInvalidRange,
                    IssueSeverity.Error,
                    "Data",
                    relPack,
                    $"Drop QuantityMin cannot be negative (found {minQty})."));
            }

            if (hasMin && hasMax && maxQty < minQty)
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.DataInvalidRange,
                    IssueSeverity.Error,
                    "Data",
                    relPack,
                    $"Drop QuantityMax ({maxQty}) is lower than QuantityMin ({minQty})."));
            }
        }

        if (container.TryGetProperty("Containers", out var childrenProp) && childrenProp.ValueKind == JsonValueKind.Array)
        {
            var childCount = 0;
            foreach (var child in childrenProp.EnumerateArray())
            {
                childCount++;
                if (child.ValueKind == JsonValueKind.Object)
                {
                    InspectDropContainer(child, relPack, itemReferences, issues);
                }
            }

            if (childCount == 0)
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.DataEmptyCollection,
                    IssueSeverity.Warning,
                    "Data",
                    relPack,
                    $"Drop Container '{type ?? "Unknown"}' has an empty 'Containers' array."));
            }
        }
    }

    private static void InspectNpcFile(
        JsonElement root,
        string relPack,
        Dictionary<string, string> declaredNpcs,
        List<(string ItemId, string SourceFile, string Context)> itemReferences,
        List<(string AssetRelPath, string SourceFile, string Property)> assetReferences,
        List<ValidationIssue> issues)
    {
        ReadRequiredId(root, relPack, "NPC", declaredNpcs, issues);
        CollectCommonPathFields(root, relPack, assetReferences);

        if (root.TryGetProperty("Role", out var roleProp) &&
            roleProp.ValueKind == JsonValueKind.Object &&
            roleProp.TryGetProperty("States", out var statesProp) &&
            statesProp.ValueKind == JsonValueKind.Array)
        {
            var stateCount = 0;
            foreach (var state in statesProp.EnumerateArray())
            {
                stateCount++;
                if (state.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (!state.TryGetProperty("Name", out var nameProp) ||
                    nameProp.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(nameProp.GetString()))
                {
                    issues.Add(new ValidationIssue(
                        RuleCatalog.DataMissingRequiredField,
                        IssueSeverity.Error,
                        "Data",
                        relPack,
                        "NPC Role state entry is missing 'Name'."));
                }

                CollectNpcSensorItems(state, relPack, itemReferences);
            }

            if (stateCount == 0)
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.DataEmptyCollection,
                    IssueSeverity.Warning,
                    "Data",
                    relPack,
                    "NPC Role.States array is empty."));
            }
        }
    }

    private static void InspectBlockFile(
        JsonElement root,
        string relPack,
        Dictionary<string, string> declaredBlocks,
        List<(string AssetRelPath, string SourceFile, string Property)> assetReferences,
        List<ValidationIssue> issues)
    {
        ReadRequiredId(root, relPack, "BlockType", declaredBlocks, issues);
        CollectCommonPathFields(root, relPack, assetReferences);
    }

    private static void CollectNpcSensorItems(
        JsonElement element,
        string relPack,
        List<(string ItemId, string SourceFile, string Context)> itemReferences)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in element.EnumerateObject())
            {
                if (prop.Name.Equals("Items", StringComparison.Ordinal) && prop.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in prop.Value.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                        {
                            itemReferences.Add((item.GetString()!, relPack, "NPC.Sensor.Items"));
                        }
                    }
                }
                else
                {
                    CollectNpcSensorItems(prop.Value, relPack, itemReferences);
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
            {
                CollectNpcSensorItems(child, relPack, itemReferences);
            }
        }
    }

    private static string? ReadRequiredId(
        JsonElement root,
        string relPack,
        string kind,
        Dictionary<string, string> registry,
        List<ValidationIssue> issues)
    {
        string id;
        if (root.TryGetProperty("Id", out var idProp))
        {
            if (idProp.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(idProp.GetString()))
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.DataMissingRequiredField,
                    IssueSeverity.Error,
                    "Data",
                    relPack,
                    $"{kind} definition has an empty or non-string 'Id' field."));
                return null;
            }

            id = idProp.GetString()!;
        }
        else
        {
            // Hytale Early Access base assets omit top-level Id and derive it from the filename stem.
            id = Path.GetFileNameWithoutExtension(relPack);
            if (string.IsNullOrWhiteSpace(id))
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.DataMissingRequiredField,
                    IssueSeverity.Error,
                    "Data",
                    relPack,
                    $"{kind} definition is missing required string field 'Id'."));
                return null;
            }
        }

        if (registry.TryGetValue(id, out var existingFile))
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.DataDuplicateId,
                IssueSeverity.Error,
                "Data",
                relPack,
                $"Duplicate {kind} Id '{id}' (already defined in '{existingFile}').",
                Suggestion: "Use unique IDs per content type to avoid silent overwrites on server load."));
        }
        else
        {
            registry[id] = relPack;
        }

        return id;
    }

    private static void CollectCommonPathFields(
        JsonElement root,
        string relPack,
        List<(string AssetRelPath, string SourceFile, string Property)> assetReferences)
    {
        string[] pathProperties = ["Icon", "Texture", "Model", "Sound", "Animation"];
        foreach (var propName in pathProperties)
        {
            if (root.TryGetProperty(propName, out var prop) && prop.ValueKind == JsonValueKind.String)
            {
                var value = prop.GetString();
                if (!string.IsNullOrWhiteSpace(value) && LooksLikeFilePath(value))
                {
                    assetReferences.Add((value, relPack, propName));
                }
            }
        }
    }

    private static bool LooksLikeFilePath(string value)
    {
        return value.Contains('.') && (value.Contains('/') || value.Contains('\\') ||
            value.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
            value.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) ||
            value.EndsWith(".blockymodel", StringComparison.OrdinalIgnoreCase) ||
            value.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
    }

    private static void ValidateBinaryAsset(
        string fullPath,
        string relPack,
        AssetPackValidationOptions opts,
        List<ValidationIssue> issues)
    {
        var info = new FileInfo(fullPath);
        if (info.Length == 0)
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.AssetEmptyFile,
                IssueSeverity.Error,
                "AssetIntegrity",
                relPack,
                $"Asset file '{relPack}' is empty (0 bytes).",
                Suggestion: "Re-export the asset or remove the placeholder file."));
            return;
        }

        var ext = Path.GetExtension(fullPath);
        if (ext.Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            ValidatePng(fullPath, relPack, opts, issues);
        }
        else if (ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase))
        {
            ValidateOgg(fullPath, relPack, issues);
        }
        else if (ext.Equals(".blockymodel", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var stream = File.OpenRead(fullPath);
                using var _ = JsonDocument.Parse(stream);
            }
            catch (JsonException ex)
            {
                issues.Add(new ValidationIssue(
                    RuleCatalog.AssetCorruptHeader,
                    IssueSeverity.Error,
                    "AssetIntegrity",
                    relPack,
                    $"Model file '{relPack}' is not valid JSON: {ex.Message}"));
            }
        }
    }

    private static void ValidatePng(
        string fullPath,
        string relPack,
        AssetPackValidationOptions opts,
        List<ValidationIssue> issues)
    {
        Span<byte> header = stackalloc byte[24];
        using var fs = File.OpenRead(fullPath);
        var read = fs.Read(header);
        if (read < 24 || !header[..8].SequenceEqual(PngSignature))
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.AssetCorruptHeader,
                IssueSeverity.Error,
                "AssetIntegrity",
                relPack,
                $"PNG file '{relPack}' has an invalid or truncated PNG header."));
            return;
        }

        if (!opts.CheckTexturePowerOfTwo)
        {
            return;
        }

        var width = BinaryPrimitives.ReadInt32BigEndian(header.Slice(16, 4));
        var height = BinaryPrimitives.ReadInt32BigEndian(header.Slice(20, 4));
        if (width <= 0 || height <= 0)
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.AssetCorruptHeader,
                IssueSeverity.Error,
                "AssetIntegrity",
                relPack,
                $"PNG file '{relPack}' declares invalid dimensions ({width}x{height})."));
            return;
        }

        if (!IsPowerOfTwo(width) || !IsPowerOfTwo(height))
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.AssetTextureNonPowerOfTwo,
                IssueSeverity.Warning,
                "AssetIntegrity",
                relPack,
                $"Texture '{relPack}' dimensions ({width}x{height}) are not power-of-two.",
                Suggestion: "Resize textures to power-of-two dimensions (e.g. 16x16, 32x32, 64x64) for clean atlas packing."));
        }
    }

    private static void ValidateOgg(string fullPath, string relPack, List<ValidationIssue> issues)
    {
        Span<byte> header = stackalloc byte[4];
        using var fs = File.OpenRead(fullPath);
        var read = fs.Read(header);
        if (read < 4 || !header.SequenceEqual(OggSignature))
        {
            issues.Add(new ValidationIssue(
                RuleCatalog.AssetCorruptHeader,
                IssueSeverity.Error,
                "AssetIntegrity",
                relPack,
                $"Audio file '{relPack}' does not start with an OggS header."));
        }
    }

    private static bool IsPowerOfTwo(int x) => x > 0 && (x & (x - 1)) == 0;

    private static bool IsItemFile(string relServer) =>
        relServer.StartsWith("Item/Items/", StringComparison.OrdinalIgnoreCase) ||
        relServer.StartsWith("Content/Items/", StringComparison.OrdinalIgnoreCase);

    private static bool IsDropFile(string relServer) =>
        relServer.StartsWith("Drops/", StringComparison.OrdinalIgnoreCase) ||
        relServer.StartsWith("Content/LootTables/", StringComparison.OrdinalIgnoreCase);

    private static bool IsNpcFile(string relServer) =>
        relServer.StartsWith("NPC/Roles/", StringComparison.OrdinalIgnoreCase) ||
        relServer.StartsWith("Content/Entities/", StringComparison.OrdinalIgnoreCase);

    private static bool IsBlockFile(string relServer) =>
        relServer.StartsWith("BlockTypes/", StringComparison.OrdinalIgnoreCase) ||
        relServer.StartsWith("Content/BlockTypes/", StringComparison.OrdinalIgnoreCase) ||
        relServer.StartsWith("Item/Block/", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeRelPath(string path) =>
        path.Replace('\\', '/').TrimStart('/');
}
