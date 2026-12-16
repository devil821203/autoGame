using System.Text.Json;
using Godot;

namespace Cultivation.Presentation;

internal sealed record DemoAppearance(string Id, string Name, string PortraitPath, string? BaseId = null);

internal static class DemoAppearanceCatalog
{
    internal const string DefaultId = "wanderer_male";
    private const string Path = "res://ArtDemo/appearances.json";
    private static readonly Lazy<IReadOnlyList<DemoAppearance>> Entries = new(ReadCatalog);

    internal static IReadOnlyList<DemoAppearance> Options => Entries.Value;
    internal static string BaseId(string id) => Options.FirstOrDefault(item => item.Id == id)?.BaseId ?? id;

    internal static Texture2D? Portrait(string? id)
    {
        var appearance = Options.FirstOrDefault(item => item.Id == (id ?? DefaultId));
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
            if (catalog.RootElement.TryGetProperty("accessory_variants", out var variants))
            {
                foreach (var choice in variants.EnumerateArray())
                {
                    string? id = choice.GetProperty("id").GetString();
                    string? name = choice.GetProperty("name").GetString();
                    string? baseId = choice.GetProperty("base").GetString();
                    var original = appearances.FirstOrDefault(item => item.BaseId is null && item.Id == baseId);
                    if (original is not null && !string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(name) &&
                        !appearances.Any(item => item.Id == id))
                        appearances.Add(new(id, name, original.PortraitPath, original.Id));
                }
            }
            return appearances;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            GD.PushWarning("無法載入 Demo 外觀選單：" + error.Message);
            return [];
        }
    }
}
