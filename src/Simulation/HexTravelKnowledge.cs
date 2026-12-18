using Cultivation.Domain;

namespace Cultivation.Simulation;

public readonly record struct HexTravelEstimate(long DurationTicks, long? ActionPoints, long? Stamina,
    long? Rations = null, int? HighestPredatorChance = null);

public static class HexTravelKnowledge
{
    public static HexTravelEstimate? Estimate(WorldState world, CharacterState actor, string destination, bool nearbyOnly)
    {
        if (world.HexMap is not { } map || RegionGeometry.Resolve(map, actor, destination) is not { } target)
            return null;

        var from = HexNavigation.Position(map, actor);
        var burden = DemoTravelLoad.For(world, actor)?.Burden;
        var route = HexNavigation.Path(map, from, target, out long duration, null, burden?.StepTicks ?? 0);
        if (route is not { Count: > 0 } || nearbyOnly && route.Any(cell => from.DistanceTo(cell) > 1)) return null;

        long? stamina = null;
        if (world.StaminaRules is { } rules && actor.Stamina is not null)
        {
            long amount = StaminaCalculator.Cost(world, actor, ActionKind.Travel, rules);
            var previous = from;
            foreach (var cell in route)
            {
                amount += HexNavigation.CrossingStamina(map, previous, cell) + (burden?.StepStamina ?? 0);
                previous = cell;
            }
            stamina = amount;
        }
        long? rations = world.Time?.TravelRations?.Needed(actor.Id, route.Count);
        int? highestPredatorChance = null;
        if (map.DemoWildlifeDanger?.HuntEncounter is { TravelMaximumChancePercent: not null } predators)
        {
            var cells = route.ToHashSet();
            highestPredatorChance = map.Tiles.Where(tile => cells.Contains(tile.Coord))
                .Max(tile => DemoPredatorEncounters.LocalChance(world, map, tile, predators, travel: true));
        }
        return new(duration, world.Time is null ? null : duration, stamina,
            rations is > 0 ? rations : null, highestPredatorChance);
    }

    // Movement commands use the normal shortest path. Pick the furthest waypoint on
    // a known detour whose actual dispatched route also stays inside observed cells.
    public static HexCoord? Waypoint(HexMapState map, HexCoord from, HexCoord destination, IReadOnlySet<HexCoord> known, int extraStepTicks = 0)
    {
        if (!known.Contains(destination)) return null;
        var direct = HexNavigation.Path(map, from, destination, out _, null, extraStepTicks);
        if (direct is null) return null;
        if (direct.All(known.Contains)) return destination;

        var unknown = map.Tiles.Where(tile => !known.Contains(tile.Coord)).Select(tile => tile.Coord).ToHashSet();
        var detour = HexNavigation.Path(map, from, destination, out _, unknown, extraStepTicks);
        if (detour is null) return null;
        for (int index = detour.Count - 2; index >= 0; index--)
        {
            var waypoint = detour[index];
            if (HexNavigation.Path(map, from, waypoint, out _, null, extraStepTicks) is { } segment && segment.All(known.Contains))
                return waypoint;
        }
        return null;
    }
    public static IReadOnlySet<HexCoord> Observe(WorldState world, string actorId, int radius = 1)
    {
        if (world.HexMap is not { } map ||
            world.Characters.SingleOrDefault(actor => actor.Id == actorId) is not { } observer)
            return new HashSet<HexCoord>();

        var position = HexNavigation.Position(map, observer);
        var known = radius == 1 ? position.Neighbors().Append(position).ToHashSet() :
            map.Tiles.Where(tile => position.DistanceTo(tile.Coord) <= radius).Select(tile => tile.Coord).ToHashSet();
        string prefix = actorId + ":hex:";
        foreach (var entry in world.Events)
            if (Arrival(entry, prefix) is { } cell) known.Add(cell);
        known.IntersectWith(map.Tiles.Select(tile => tile.Coord));
        return known;
    }

    internal static bool KnowsRoute(WorldState world, string actorId, HexCoord here, IReadOnlyList<HexCoord> path)
    {
        HashSet<HexCoord>? distantCells = null;
        for (int index = 0; index < path.Count; index++)
            if (here.DistanceTo(path[index]) > 1) (distantCells ??= []).Add(path[index]);
        if (distantCells is null) return true;
        string prefix = actorId + ":hex:";
        for (int index = world.Events.Count - 1; index >= 0; index--)
            if (Arrival(world.Events[index], prefix) is { } cell && distantCells.Remove(cell) && distantCells.Count == 0)
                return true;
        return false;
    }

    internal static bool HasArrived(WorldState world, string actorId, HexCoord target)
    {
        string prefix = actorId + ":hex:";
        return world.Events.Any(entry => Arrival(entry, prefix) == target);
    }

    internal static IEnumerable<(string ActorId, HexCoord Cell)> PastArrivals(WorldState world)
    {
        foreach (var entry in world.Events)
        {
            if (entry.Kind != "HexArrived") continue;
            int marker = entry.Detail.LastIndexOf(":hex:", StringComparison.Ordinal);
            if (marker <= 0) continue;
            if (Arrival(entry, entry.Detail[..(marker + 5)]) is { } cell)
                yield return (entry.Detail[..marker], cell);
        }
    }

    private static HexCoord? Arrival(WorldEvent entry, string prefix)
    {
        if (entry.Kind != "HexArrived" || !entry.Detail.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var coordinate = entry.Detail.AsSpan(prefix.Length);
        int separator = coordinate.IndexOf(':');
        return separator >= 0 && int.TryParse(coordinate[..separator], out int q) &&
            int.TryParse(coordinate[(separator + 1)..], out int r) ? new(q, r) : null;
    }
}
