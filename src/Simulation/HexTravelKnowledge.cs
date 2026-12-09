using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class HexTravelKnowledge
{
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
