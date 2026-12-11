using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cultivation.Domain;
using Godot;

namespace Cultivation.Presentation;

public partial class HexMapPanel
{
    internal string BookmarkDirectory { get; set; } = "user://map-bookmarks";
    private (ulong Seed, int Generator, string Actor)? bookmarkOwner;
    private string? bookmarkPath;
    private HashSet<HexCoord> bookmarks = [];
    private HexCoord[] selectableBookmarks = [];
    private Button toggleBookmark = null!;
    private OptionButton chooseBookmark = null!;

    private void AddBookmarkControls(Container row)
    {
        toggleBookmark = Add(row, "標記地塊", ToggleBookmark);
        toggleBookmark.Name = "ToggleMapBookmark";
        chooseBookmark = new OptionButton { Name = "ChooseMapBookmark", Disabled = true };
        chooseBookmark.AddItem("常用位置");
        chooseBookmark.SetItemDisabled(0, true);
        row.AddChild(chooseBookmark);
        chooseBookmark.ItemSelected += ChooseBookmark;
    }

    private static (ulong Seed, int Generator, string Actor)? BookmarkOwner(WorldState world) =>
        world.HexMap?.Regional is { } region ? (region.Seed, region.GeneratorVersion, world.ControlledCharacterId) : null;

    private static HashSet<HexCoord> ReadBookmarks(string path)
    {
        if (!File.Exists(path)) return [];
        try
        {
            return JsonSerializer.Deserialize<HashSet<HexCoord>>(File.ReadAllText(path)) ?? [];
        }
        catch (JsonException)
        {
            GD.PushWarning("無法解析地圖標記紀錄。");
            return [];
        }
    }

    private void RefreshBookmarks(WorldState world, HexCoord? selectedCell)
    {
        var owner = BookmarkOwner(world);
        if (bookmarkOwner != owner)
        {
            bookmarkOwner = owner;
            bookmarkPath = null;
            bookmarks = [];
            if (owner is { } key)
            {
                string identity = FormattableString.Invariant($"{key.Seed}:{key.Generator}:{key.Actor}");
                string file = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))) + ".json";
                bookmarkPath = Path.Combine(ProjectSettings.GlobalizePath(BookmarkDirectory), file);
                try { bookmarks = ReadBookmarks(bookmarkPath); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    GD.PushWarning($"無法讀取地圖標記：{error.Message}");
                }
            }
        }

        canvas.MapBookmarks = bookmarks;
        toggleBookmark.Visible = chooseBookmark.Visible = bookmarkPath is not null;
        var known = canvas.KnownCells;
        toggleBookmark.Disabled = bookmarkPath is null || selectedCell is not { } cell || known?.Contains(cell) == false;
        toggleBookmark.Text = !toggleBookmark.Disabled && selectedCell is { } selected && bookmarks.Contains(selected)
            ? "移除此處標記" : "標記地塊";

        HexCoord[] visible = bookmarks.Count == 0 || world.HexMap is not { } map
            ? []
            : map.Tiles.Select(tile => tile.Coord).Where(location => bookmarks.Contains(location) && known?.Contains(location) != false)
                .OrderBy(location => location.Q).ThenBy(location => location.R).ToArray();
        if (selectableBookmarks.SequenceEqual(visible)) return;
        selectableBookmarks = visible;
        chooseBookmark.Clear();
        chooseBookmark.AddItem("常用位置");
        chooseBookmark.SetItemDisabled(0, true);
        foreach (var location in selectableBookmarks)
            chooseBookmark.AddItem(FormattableString.Invariant($"({location.Q}, {location.R})"));
        chooseBookmark.Select(0);
        chooseBookmark.Disabled = selectableBookmarks.Length == 0;
    }

    private void ToggleBookmark()
    {
        var world = ReadWorld();
        Refresh(world);
        if (toggleBookmark.Disabled || Selection is not { } cell || bookmarkPath is not { } path) return;

        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var lease = File.Open(path + ".lock", FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, FileShare.None);
            var next = ReadBookmarks(path);
            if (!next.Remove(cell)) next.Add(cell);
            File.WriteAllText(temporary, JsonSerializer.Serialize(next));
            File.Move(temporary, path, overwrite: true);
            bookmarks = next;
            Refresh(world);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"無法儲存地圖標記：{error.Message}");
            try { File.Delete(temporary); }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
            {
                GD.PushWarning($"無法移除暫存地圖標記：{cleanupError.Message}");
            }
        }
    }

    private void ChooseBookmark(long index)
    {
        var world = ReadWorld();
        if (BookmarkOwner(world) != bookmarkOwner || index <= 0 || index > selectableBookmarks.Length ||
            !Locate(world, selectableBookmarks[index - 1]))
            Refresh(world);
        chooseBookmark.Select(0);
    }
}
