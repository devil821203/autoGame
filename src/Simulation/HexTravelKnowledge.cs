using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class HexTravelKnowledge
{
    // Movement commands use the normal shortest path. Pick the furthest waypoint on
    // a known detour whose actual dispatched route also stays inside observed cells.
    public static HexCoord? Waypoint(HexMapState map, HexCoord from, HexCoord destination, IReadOnlySet<HexCoord> known)
    {
        if (!known.Contains(destination)) return null;
        var direct = HexNavigation.Path(map, from, destination);
        if (direct is null) return null;
        if (direct.All(known.Contains)) return destination;

        var unknown = map.Tiles.Where(tile => !known.Contains(tile.Coord)).Select(tile => tile.Coord).ToHashSet();
        var detour = HexNavigation.Path(map, from, destination, out _, unknown);
        if (detour is null) return null;
        for (int index = detour.Count - 2; index >= 0; index--)
        {
            var waypoint = detour[index];
            if (HexNavigation.Path(map, from, waypoint) is { } segment && segment.All(known.Contains))
                return waypoint;
        }
        return null;
    }
    public static IReadOnlySet<HexCoord> Observe(WorldState world, string actorId)
    {
        if (world.HexMap is not { } map ||
            world.Characters.SingleOrDefault(actor => actor.Id == actorId) is not { } observer)
            return new HashSet<HexCoord>();

        var position = HexNavigation.Position(map, observer);
        var known = position.Neighbors().ToHashSet();
        known.Add(position);
        string prefix = actorId + ":hex:";
        foreach (var entry in world.Events)
        {
            if (entry.Kind != "HexArrived" || !entry.Detail.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var coordinate = entry.Detail.AsSpan(prefix.Length);
            int separator = coordinate.IndexOf(':');
            if (separator >= 0 && int.TryParse(coordinate[..separator], out int q) &&
                int.TryParse(coordinate[(separator + 1)..], out int r))
                known.Add(new(q, r));
        }
        known.IntersectWith(map.Tiles.Select(tile => tile.Coord));
        return known;
    }
}
