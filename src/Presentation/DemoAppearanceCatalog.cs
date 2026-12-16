using System.Text.Json;
using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

internal sealed record DemoAppearance(string Id, string Name, string PortraitPath, DemoAppearanceVariant? Variant = null);

internal static class DemoAppearanceCatalog
{
    internal const string DefaultId = "wanderer_male";
    private const string Path = "res://ArtDemo/appearances.json";
    private static readonly Lazy<IReadOnlyList<DemoAppearance>> Entries = new(ReadCatalog);
    private static readonly Lazy<Dictionary<string, DemoAppearance>> ById =
        new(() => Entries.Value.ToDictionary(appearance => appearance.Id, StringComparer.Ordinal));

    internal static IReadOnlyList<DemoAppearance> Options => Entries.Value;
    internal static DemoAppearanceVariant? Variant(string id) => ById.Value.GetValueOrDefault(id)?.Variant;
    internal static string BaseId(string id) => Variant(id)?.BaseAppearanceId ?? id;

    internal static Texture2D? Portrait(string? id)
    {
        var appearance = ById.Value.GetValueOrDefault(id ?? DefaultId);
        return appearance is not null && ResourceLoader.Exists(appearance.PortraitPath, "Texture2D")
            ? GD.Load<Texture2D>(appearance.PortraitPath) : null;
    }

    private static IReadOnlyList<DemoAppearance> ReadCatalog()
    {
        if (!Godot.FileAccess.FileExists(Path)) return [];
        try
        {
            using var catalog = JsonDocument.Parse(Godot.FileAccess.GetFileAsString(Path));
            var appearances = catalog.RootElement.GetProperty("appearances").EnumerateArray()
                .Select(item => new DemoAppearance(
                    item.GetProperty("id").GetString()!,
                    item.GetProperty("name").GetString()!,
                    item.GetProperty("image").GetString()!))
                .Where(item => !string.IsNullOrWhiteSpace(item.Id) && !string.IsNullOrWhiteSpace(item.Name) &&
                               !string.IsNullOrWhiteSpace(item.PortraitPath))
                .ToList();
            var variants = GameConfiguration.Find().Read<DemoAppearanceVariant[]>(DemoNpcAppearance.VariantConfigurationPath);
            DemoNpcAppearance.ValidateVariants(variants);
            bool hasParts = catalog.RootElement.TryGetProperty("parts", out var assetParts) &&
                assetParts.ValueKind == JsonValueKind.Object;
            foreach (var choice in variants)
            {
                var original = appearances.FirstOrDefault(item => item.Variant is null && item.Id == choice.BaseAppearanceId);
                if (original is null || !hasParts || choice.PartIds.Any(part => !assetParts.TryGetProperty(part, out _)) ||
                    appearances.Any(item => item.Id == choice.Id))
                {
                    GD.PushWarning($"外觀 {choice.Id} 缺少有效的底圖或部件。");
                    continue;
                }
                appearances.Add(new(choice.Id, choice.Name, original.PortraitPath, choice));
            }
            return appearances;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or InvalidDataException)
        {
            GD.PushWarning("無法載入 Demo 外觀選單：" + error.Message);
            return [];
        }
    }
}
