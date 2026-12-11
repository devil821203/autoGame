using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private void VerifyMapBookmarks(HexCoord origin, HexCoord destination)
    {
        var world = engine.Snapshot();
        string initial = WorldCodec.Digest(world);
        string directory = $"user://map-bookmark-test-{Guid.NewGuid():N}";
        var known = HexTravelKnowledge.Observe(world, world.ControlledCharacterId);
        var unknown = world.HexMap!.Tiles.First(tile => tile.Coord.DistanceTo(destination) > 2 &&
            !known.Contains(tile.Coord)).Coord;
        HexMapPanel NewPanel()
        {
            var panel = new HexMapPanel
            {
                ReadWorld = () => world,
                BookmarkDirectory = directory,
                Visible = false
            };
            AddChild(panel);
            panel.Refresh(world);
            return panel;
        }

        var first = NewPanel();
        first.Select(destination);
        var toggle = first.FindChild("ToggleMapBookmark", true, false) as Button
            ?? throw new InvalidOperationException("Bookmark control missing");
        if (toggle.Disabled) throw new InvalidOperationException("Known arrival cannot be bookmarked");
        toggle.EmitSignal(BaseButton.SignalName.Pressed);
        first.Select(unknown);
        toggle.EmitSignal(BaseButton.SignalName.Pressed);
        if (!toggle.Disabled || first.Canvas.MapBookmarks.Count != 1 || !first.Canvas.MapBookmarks.Contains(destination))
            throw new InvalidOperationException("Bookmark control accepted an unknown tile or lost the known bookmark");

        var originalWorld = world;
        world = WorldCodec.Clone(world);
        world.ControlledCharacterId = world.Characters.First(character => character.Id != world.ControlledCharacterId).Id;
        var otherActor = NewPanel();
        if (otherActor.Canvas.MapBookmarks.Count != 0)
            throw new InvalidOperationException("Another controlled character inherited the player's bookmark");
        world = originalWorld;

        var restored = NewPanel();
        var choices = restored.FindChild("ChooseMapBookmark", true, false) as OptionButton
            ?? throw new InvalidOperationException("Bookmark picker missing");
        restored.Select(origin);
        if (choices.Disabled || choices.ItemCount != 2)
            throw new InvalidOperationException("A new map view did not read the persisted bookmark");
        choices.EmitSignal(OptionButton.SignalName.ItemSelected, 1L);
        if (restored.Selection != destination || restored.Canvas.FollowPlayer)
            throw new InvalidOperationException("Bookmark selection did not focus the saved location");

        restored.Select(origin);
        restored.ReadKnownCells = _ => new HashSet<HexCoord> { origin };
        choices.EmitSignal(OptionButton.SignalName.ItemSelected, 1L);
        if (restored.Selection != origin)
            throw new InvalidOperationException("A stale bookmark bypassed the current knowledge check");
        restored.Refresh(world);
        if (!choices.Disabled || choices.ItemCount != 1)
            throw new InvalidOperationException("An unavailable bookmark remained visible");
        restored.Select(destination);
        var remove = restored.FindChild("ToggleMapBookmark", true, false) as Button
            ?? throw new InvalidOperationException("Bookmark removal control missing");
        if (!remove.Disabled || remove.Text != "標記地塊")
            throw new InvalidOperationException("The disabled button disclosed an unavailable bookmark");
        restored.ReadKnownCells = null;
        restored.Select(destination);
        remove.EmitSignal(BaseButton.SignalName.Pressed);

        var cleared = NewPanel();
        if (cleared.Canvas.MapBookmarks.Count != 0 || WorldCodec.Digest(engine.Snapshot()) != initial)
            throw new InvalidOperationException("Bookmark removal did not persist or changed simulation state");
        first.QueueFree();
        otherActor.QueueFree();
        restored.QueueFree();
        cleared.QueueFree();
        GD.Print("MAP_BOOKMARKS_PASS mark=true focus=true persisted=true knowledge=true actor_scope=true removed=true");
    }
}
