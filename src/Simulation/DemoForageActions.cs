using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoForageActions
{
    internal const string Source = "$demo-forage";
    internal const string Reward = "WildFoodGathered";

    public static int? Available(WorldState world, string actorId, HexCoord cell)
    {
        if (world.HexMap is not { DemoForage: not null } map || world.Time is null ||
            world.Characters.SingleOrDefault(actor => actor.Id == actorId)?.HexPosition != cell ||
            map.Tiles.FirstOrDefault(tile => tile.Coord == cell) is not { } ground)
            return null;
        return RemainingAt(world, ground);
    }

    internal static int? RemainingAt(WorldState world, HexTile ground)
    {
        if (world.HexMap is not { DemoForage: { } forage } map || world.Time is not { } time) return 0;
        int limit = Capacity(map, ground, forage.Rules);
        if (limit == 0) return null;
        long firstTick = world.Clock.Tick / time.Rules.TicksPerDay * time.Rules.TicksPerDay;
        for (int index = forage.Harvests.Count - 1; index >= 0 && forage.Harvests[index].Tick >= firstTick; index--)
            if (forage.Harvests[index].Site == ground.Coord) limit--;
        return Math.Max(0, limit);
    }

    internal static string? Validate(WorldState world, ActionIntent intent)
    {
        var actor = world.Characters.Single(character => character.Id == intent.ActorId);
        if (actor.HexPosition is not { } cell || intent.TargetId != cell.ToString() || intent.ResourceId != "food" ||
            intent.Quantity != 1 || intent.DurationTicks != 0 || intent.MissionId is not null || intent.OrganizationId is not null ||
            Available(world, actor.Id, cell) is not > 0)
            return "此處沒有可採集的野生食物。";
        return InventoryCapacity.CanReceive(world, actor.Id, "food", 1) ? null : "行囊已滿。";
    }

    internal static void Resolve(WorldState world, ActionIntent intent)
    {
        var cell = world.Characters.Single(actor => actor.Id == intent.ActorId).HexPosition!.Value;
        world.HexMap!.DemoForage!.Harvests.Add(new(intent.Id, intent.ActorId, cell, world.Clock.Tick));
        ActionExecutor.Transfer(world, intent, Source, intent.ActorId, Reward);
        ActionExecutor.Emit(world, intent.Id, Reward, $"{intent.ActorId}:{cell}");
    }

    internal static void ValidateHistory(WorldState world, IReadOnlySet<string> processedIntents)
    {
        if (world.HexMap is not { DemoForage: { } forage } map) return;
        forage.Rules.Validate();
        if (world.Time is not { Rules.TicksPerDay: > 0 } time || time.Costs.GetValueOrDefault(ActionKind.GatherWildFood) != forage.Rules.ActionPoints ||
            forage.Harvests is null) throw new InvalidDataException("Missing wild food calendar, cost or history");
        if (forage.Harvests.Count == 0) return;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var actors = world.Characters.Select(actor => actor.Id).ToHashSet(StringComparer.Ordinal);
        var terrain = map.Tiles.ToDictionary(tile => tile.Coord);
        var awards = world.Ledger.Where(entry => entry.From == Source || entry.Reason == Reward).ToLookup(entry => entry.ActionId);
        var quantities = new Dictionary<(HexCoord Cell, long Day), int>();
        var capacities = new Dictionary<HexCoord, int>();
        var sites = (map.NodeHistory ?? []).Where(node => node.Kind == HexWorldNodeKind.OrganizationSite).ToArray();
        var recordedSiteIds = sites.Select(node => node.SourceId).ToHashSet(StringComparer.Ordinal);
        var fixedSites = map.Sites.Where(site => !recordedSiteIds.Contains(site.Id)).Select(site => site.Anchor).ToHashSet();
        var siteHistory = sites.ToLookup(node => node.Anchor);
        // Receipts and site lifecycles store ticks, so operations in the same tick are ordered by their live checks.
        long previousTick = 0;
        foreach (var harvest in forage.Harvests)
        {
            if (harvest.Tick < previousTick || harvest.Tick > world.Clock.Tick || !ids.Add(harvest.ActionId) ||
                !processedIntents.Contains(harvest.ActionId) || !actors.Contains(harvest.ActorId) || !terrain.TryGetValue(harvest.Site, out var ground) ||
                fixedSites.Contains(harvest.Site) || siteHistory[harvest.Site].Any(site => site.CreatedAt < harvest.Tick &&
                    (site.ClosedAt is null || site.ClosedAt > harvest.Tick)))
                throw new InvalidDataException("Invalid wild food harvest");
            previousTick = harvest.Tick;
            var key = (harvest.Site, harvest.Tick / time.Rules.TicksPerDay);
            quantities[key] = quantities.GetValueOrDefault(key) + 1;
            if (!capacities.TryGetValue(harvest.Site, out int capacity))
                capacities[harvest.Site] = capacity = HabitatCapacity(map, ground, forage.Rules);
            if (quantities[key] > capacity || awards[harvest.ActionId].Count() != 1 ||
                !awards[harvest.ActionId].Any(entry => entry.ResourceId == "food" && entry.Quantity == 1 && entry.From == Source &&
                    entry.To == harvest.ActorId && entry.Tick == harvest.Tick && entry.Reason == Reward))
                throw new InvalidDataException("Wild food exceeded its local supply or did not settle exactly once");
        }
        if (awards.Count != ids.Count) throw new InvalidDataException("Unbacked wild food issuance");
    }

    private static int Capacity(HexMapState map, HexTile ground, DemoForageRules rules) =>
        map.Sites.Any(site => site.Anchor == ground.Coord) ? 0 : HabitatCapacity(map, ground, rules);

    private static int HabitatCapacity(HexMapState map, HexTile ground, DemoForageRules rules)
    {
        if (!HexNavigation.Passable(ground) || ground.Settlement is not null || ground.PlaceId is not null)
            return 0;
        int forest = ground.Forest
            ? rules.ForestDailyLimit + (FreshWater.At(map, ground.Coord) == FreshWaterLevel.Abundant ? rules.AbundantWaterBonus : 0)
            : 0;
        int shore = rules.Shore is { } water ? ShoreCapacity(map, ground.Coord, water) : 0;
        return Math.Max(forest, shore);
    }

    private static int ShoreCapacity(HexMapState map, HexCoord cell, DemoShoreForageRules rules)
    {
        int maximum = Math.Max(rules.RiverDailyLimit, Math.Max(rules.LakeDailyLimit, rules.CoastDailyLimit));
        int capacity = 0;
        if (maximum == 0) return capacity;
        foreach (var tile in map.Tiles)
        {
            if (!cell.IsAdjacentTo(tile.Coord)) continue;
            int neighborCapacity = tile.Terrain switch
            {
                HexTerrain.Lake => rules.LakeDailyLimit,
                HexTerrain.Ocean => rules.CoastDailyLimit,
                _ => RegionGeometry.HasRiverEdge(map, cell, tile.Coord) ? rules.RiverDailyLimit : 0
            };
            capacity = Math.Max(capacity, neighborCapacity);
            if (capacity == maximum) break;
        }
        return capacity;
    }
}
