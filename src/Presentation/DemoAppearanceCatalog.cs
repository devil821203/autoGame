using System.Text.Json;
using Godot;

namespace Cultivation.Presentation;

internal sealed record DemoAppearance(string Id, string Name, string PortraitPath);

internal static class DemoAppearanceCatalog
{
    internal const string DefaultId = "wanderer_male";
    private const string Path = "res://ArtDemo/appearances.json";
    private static readonly Lazy<IReadOnlyList<DemoAppearance>> Entries = new(ReadCatalog);

    internal static IReadOnlyList<DemoAppearance> Options => Entries.Value;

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
            return catalog.RootElement.GetProperty("appearances").EnumerateArray()
                .Select(item => new DemoAppearance(
                    item.GetProperty("id").GetString()!,
                    item.GetProperty("name").GetString()!,
                    item.GetProperty("image").GetString()!))
                .Where(item => !string.IsNullOrWhiteSpace(item.Id) && !string.IsNullOrWhiteSpace(item.Name) &&
                               !string.IsNullOrWhiteSpace(item.PortraitPath))
                .ToArray();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            GD.PushWarning("無法載入 Demo 外觀選單：" + error.Message);
            return [];
        }
    }
}
