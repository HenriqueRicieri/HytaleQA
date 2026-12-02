namespace HytaleQA.Core.Rules;

public sealed record RuleDescriptor(
    string Id,
    string Category,
    string ShortDescription);

public static class RuleCatalog
{
    public const string ManifestMissing = "HYT-MAN-001";
    public const string ManifestInvalidJson = "HYT-MAN-002";
    public const string ManifestMissingField = "HYT-MAN-003";
    public const string ManifestInvalidVersion = "HYT-MAN-004";
    public const string ManifestInvalidMainClass = "HYT-MAN-005";
    public const string ManifestInvalidDependency = "HYT-MAN-006";
    public const string ManifestAssetPackMismatch = "HYT-MAN-007";

    public const string DataInvalidJson = "HYT-DATA-001";
    public const string DataMissingRequiredField = "HYT-DATA-002";
    public const string DataDuplicateId = "HYT-DATA-003";
    public const string DataInvalidRange = "HYT-DATA-004";
    public const string DataEmptyCollection = "HYT-DATA-005";

    public const string RefMissingItem = "HYT-REF-001";
    public const string RefMissingAssetFile = "HYT-REF-002";
    public const string RefCaseMismatch = "HYT-REF-003";

    public const string AssetEmptyFile = "HYT-ASSET-001";
    public const string AssetCorruptHeader = "HYT-ASSET-002";
    public const string AssetTextureNonPowerOfTwo = "HYT-ASSET-003";
    public const string AssetOrphanFile = "HYT-ASSET-004";

    public const string ServerMissingConfig = "HYT-SRV-001";
    public const string ServerInvalidJson = "HYT-SRV-002";
    public const string ServerUnsafeSetting = "HYT-SRV-003";
    public const string ServerInvalidPermission = "HYT-SRV-004";
    public const string ServerWorldSaveDisabled = "HYT-SRV-005";

    public const string LogOutOfMemory = "HYT-LOG-001";
    public const string LogAuthStall = "HYT-LOG-002";
    public const string LogJsonSyntaxCrash = "HYT-LOG-003";
    public const string LogTickLagSpike = "HYT-LOG-004";
    public const string LogPluginWarning = "HYT-LOG-005";
    public const string LogUnhandledException = "HYT-LOG-006";

    public static readonly IReadOnlyDictionary<string, RuleDescriptor> All =
        new RuleDescriptor[]
        {
            new(ManifestMissing, "Manifest", "manifest.json is required at the pack or plugin root"),
            new(ManifestInvalidJson, "Manifest", "manifest.json contains invalid JSON syntax"),
            new(ManifestMissingField, "Manifest", "manifest.json is missing a required field"),
            new(ManifestInvalidVersion, "Manifest", "manifest.json Version must follow semantic versioning"),
            new(ManifestInvalidMainClass, "Manifest", "manifest.json Main must be a valid Java class path"),
            new(ManifestInvalidDependency, "Manifest", "manifest.json dependency entry has an invalid key or version constraint"),
            new(ManifestAssetPackMismatch, "Manifest", "IncludesAssetPack flag disagrees with Server/ or Common/ directory presence"),

            new(DataInvalidJson, "Data", "Server JSON content file contains syntax errors"),
            new(DataMissingRequiredField, "Data", "Server JSON definition is missing a required field"),
            new(DataDuplicateId, "Data", "Duplicate asset Id declared across Server JSON files"),
            new(DataInvalidRange, "Data", "Numeric gameplay value falls outside valid bounds"),
            new(DataEmptyCollection, "Data", "Expected non-empty collection in content definition"),

            new(RefMissingItem, "CrossReference", "Referenced ItemId is not declared in this pack or vanilla allowlist"),
            new(RefMissingAssetFile, "CrossReference", "Referenced file under Common/ does not exist"),
            new(RefCaseMismatch, "CrossReference", "Referenced file path differs in casing from disk (fails on Linux servers)"),

            new(AssetEmptyFile, "AssetIntegrity", "Asset file is zero bytes"),
            new(AssetCorruptHeader, "AssetIntegrity", "Binary asset does not match expected file signature"),
            new(AssetTextureNonPowerOfTwo, "AssetIntegrity", "PNG texture dimensions are not power-of-two"),
            new(AssetOrphanFile, "AssetIntegrity", "File under Common/ is not referenced by any Server/ JSON asset"),

            new(ServerMissingConfig, "ServerConfig", "Expected Hytale dedicated server configuration file is missing"),
            new(ServerInvalidJson, "ServerConfig", "Server configuration JSON contains syntax errors"),
            new(ServerUnsafeSetting, "ServerConfig", "Server setting is out of safe operational bounds"),
            new(ServerInvalidPermission, "ServerConfig", "Operator UUID or permission group entry is malformed"),
            new(ServerWorldSaveDisabled, "ServerConfig", "World IsSavingChunks is disabled and player edits will not persist"),

            new(LogOutOfMemory, "ServerLog", "JVM OutOfMemoryError detected in server log"),
            new(LogAuthStall, "ServerLog", "Server is waiting on interactive OAuth device login"),
            new(LogJsonSyntaxCrash, "ServerLog", "JSON parsing failure reported during server load"),
            new(LogTickLagSpike, "ServerLog", "Server tick lag or overloaded thread warning detected"),
            new(LogPluginWarning, "ServerLog", "Plugin compatibility or API deprecation warning detected"),
            new(LogUnhandledException, "ServerLog", "Unhandled exception cluster recorded in server log")
        }.ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);
}
