using System.Buffers.Binary;
using System.Text.Json;

namespace HytaleQA.Core.Fixtures;

public sealed record SyntheticPackSpec(
    int ItemCount = 100,
    int DropTableCount = 20,
    int NpcCount = 10,
    int InjectedFaults = 0,
    int Seed = 1337);

public static class SyntheticPackGenerator
{
    private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };

    public static void Generate(string outputDir, SyntheticPackSpec? spec = null)
    {
        var s = spec ?? new SyntheticPackSpec();
        var rng = new Random(s.Seed);

        if (Directory.Exists(outputDir))
        {
            Directory.Delete(outputDir, recursive: true);
        }

        var itemsDir = Path.Combine(outputDir, "Server", "Item", "Items");
        var dropsDir = Path.Combine(outputDir, "Server", "Drops", "Generated");
        var npcsDir = Path.Combine(outputDir, "Server", "NPC", "Roles");
        var iconsDir = Path.Combine(outputDir, "Common", "Icons", "Generated");
        var modelsDir = Path.Combine(outputDir, "Common", "Items", "Generated");

        Directory.CreateDirectory(itemsDir);
        Directory.CreateDirectory(dropsDir);
        Directory.CreateDirectory(npcsDir);
        Directory.CreateDirectory(iconsDir);
        Directory.CreateDirectory(modelsDir);

        var manifest = new
        {
            Group = "com.hytaleqa",
            Name = "SyntheticBenchPack",
            Version = "1.0.0",
            Description = "Deterministic synthetic Hytale asset pack generated for QA validation and scale benchmarking.",
            Authors = new[] { new { Name = "HytaleQA", Email = "qa@example.com" } },
            ServerVersion = "*",
            Dependencies = new Dictionary<string, string> { ["Hytale:Core"] = ">=1.0.0" },
            OptionalDependencies = new Dictionary<string, string>(),
            DisabledByDefault = false,
            IncludesAssetPack = true
        };
        File.WriteAllText(
            Path.Combine(outputDir, "manifest.json"),
            JsonSerializer.Serialize(manifest, PrettyJson));

        var png16 = CreateMinimalPngBytes(16, 16);
        var modelJson = "{\"nodes\":[{\"id\":\"root\",\"position\":[0,0,0]}]}";

        var itemIds = new List<string>(s.ItemCount);
        for (var i = 0; i < s.ItemCount; i++)
        {
            var itemId = $"Bench_Item_{i:D4}";
            itemIds.Add(itemId);

            var iconFile = $"item_{i:D4}.png";
            var modelFile = $"item_{i:D4}.blockymodel";
            File.WriteAllBytes(Path.Combine(iconsDir, iconFile), png16);
            File.WriteAllText(Path.Combine(modelsDir, modelFile), modelJson);

            var injectMissingAsset = i < s.InjectedFaults;
            var iconRef = injectMissingAsset
                ? $"Icons/Generated/missing_{i:D4}.png"
                : $"Icons/Generated/{iconFile}";

            var inputs = i > 0
                ? new[] { new { ItemId = itemIds[i - 1], Quantity = rng.Next(1, 5) } }
                : Array.Empty<object>();

            var itemObj = new
            {
                Id = itemId,
                TranslationProperties = new
                {
                    Name = $"Bench Item {i}",
                    Description = "Generated synthetic test item."
                },
                Icon = iconRef,
                Model = $"Items/Generated/{modelFile}",
                Texture = iconRef,
                Quality = "Common",
                MaxStack = 64,
                ItemLevel = (i % 50) + 1,
                Categories = new[] { "Items.Generated" },
                Recipe = inputs.Length > 0
                    ? new { TimeSeconds = 1.5, Input = inputs }
                    : null
            };

            File.WriteAllText(
                Path.Combine(itemsDir, $"item_{i:D4}.json"),
                JsonSerializer.Serialize(itemObj, PrettyJson));
        }

        for (var d = 0; d < s.DropTableCount; d++)
        {
            var picked = itemIds.Count > 0 ? itemIds[rng.Next(itemIds.Count)] : "Missing_Item";
            var dropObj = new
            {
                Drops = new[]
                {
                    new
                    {
                        ItemId = picked,
                        MinDrop = 1,
                        MaxDrop = 3,
                        Chance = Math.Round(0.1 + (rng.NextDouble() * 0.8), 2)
                    }
                }
            };
            File.WriteAllText(
                Path.Combine(dropsDir, $"drop_{d:D4}.json"),
                JsonSerializer.Serialize(dropObj, PrettyJson));
        }

        for (var n = 0; n < s.NpcCount; n++)
        {
            var favoredItem = itemIds.Count > 0 ? itemIds[rng.Next(itemIds.Count)] : "Missing_Item";
            var npcObj = new
            {
                Id = $"Bench_Npc_{n:D4}",
                Model = "npc/bench_guard",
                Role = new
                {
                    States = new[]
                    {
                        new
                        {
                            Name = "Idle",
                            Instructions = new object[]
                            {
                                new
                                {
                                    Sensor = new
                                    {
                                        Type = "Player",
                                        Range = 8,
                                        Filters = new[]
                                        {
                                            new { Type = "ItemInHand", Items = new[] { favoredItem } }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            };
            File.WriteAllText(
                Path.Combine(npcsDir, $"npc_{n:D4}.json"),
                JsonSerializer.Serialize(npcObj, PrettyJson));
        }
    }

    public static byte[] CreateMinimalPngBytes(int width, int height)
    {
        var bytes = new byte[33];
        ReadOnlySpan<byte> sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        sig.CopyTo(bytes);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8, 4), 13);
        bytes[12] = (byte)'I';
        bytes[13] = (byte)'H';
        bytes[14] = (byte)'D';
        bytes[15] = (byte)'R';
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20, 4), height);
        bytes[24] = 8;
        bytes[25] = 6;
        return bytes;
    }
}
