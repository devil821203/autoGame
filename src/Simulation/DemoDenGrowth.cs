using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class DemoDenGrowth
{
    private const string Prefix = "wild-den:";

    internal static void Advance(WorldState world)
    {
        if (world.HexMap is not { Regional.Frontier: not null, NodeHistory: { } history, Ecology: { } ecology,
                DemoWildlifeDanger: { DenGrowth: { } growth, HuntEncounter: { } predators } danger } map ||
            world.Time is not { } time || world.Clock.Tick <= 0 || world.Clock.Tick % time.Rules.TicksPerDay != 0)
            return;

        var dens = history.Where(node => node.Kind == HexWorldNodeKind.MonsterDen).ToArray();
        if (dens.Any(node => node.CreatedAt == world.Clock.Tick && node.Id.StartsWith(Prefix, StringComparison.Ordinal)))
            return;

        var established = dens.Where(node => node.ClosedAt is null).ToArray();
        var occupied = dens.Select(node => node.Anchor).Concat(ecology.Populations.Select(population => population.Cell))
            .Concat(map.Sites.Select(site => site.Anchor)).ToHashSet();
        var regionDens = established.ToLookup(node => RegionGeometry.At(map, node.Anchor)?.Id);
        var livingSources = ecology.Populations.Where(population => population.Count > 0)
            .Select(population => population.Id).ToHashSet(StringComparer.Ordinal);
        var nearby = established.Where(source => livingSources.Contains(source.SourceId))
            .SelectMany(source => source.Anchor.Neighbors()).Where(cell => !occupied.Contains(cell)).ToHashSet();
        long day = world.Clock.Tick / time.Rules.TicksPerDay;
        bool checkAmbient = growth.Ambient is { } ambient && day % ambient.CheckEveryDays == 0;
        if (nearby.Count == 0 && !checkAmbient) return;

        var candidate = map.Tiles.Where(tile => (checkAmbient || nearby.Contains(tile.Coord)) && tile.Terrain == HexTerrain.Plains &&
                HexNavigation.Passable(tile) && tile.PlaceId is null && tile.Settlement is null && tile.LocalOrganizationId is null &&
                !occupied.Contains(tile.Coord))
            .Select(tile => (Tile: tile, Region: RegionGeometry.At(map, tile.Coord)))
            .Where(site => site.Region is not null && regionDens[site.Region.Id].Count() < growth.MaximumActiveDensPerRegion)
            .Select(site =>
            {
                int spread = nearby.Contains(site.Tile.Coord) ? DemoWildlifeDanger.At(world, site.Tile) ?? 0 : 0;
                int ambientDanger = checkAmbient ? DemoWildlifeDanger.AmbientAt(map, site.Tile, danger, day) : 0;
                return (site.Tile, RegionId: site.Region!.Id, Spread: spread, Ambient: ambientDanger);
            })
            .Where(site => site.Spread >= growth.MinimumDanger ||
                checkAmbient && site.Ambient >= growth.Ambient!.MinimumDanger)
            .OrderByDescending(site => site.Spread >= growth.MinimumDanger)
            .ThenByDescending(site => Math.Max(site.Spread, site.Ambient))
            .ThenBy(site => site.Tile.Coord.Q).ThenBy(site => site.Tile.Coord.R)
            .FirstOrDefault();
        if (candidate.Tile is not { } tile) return;

        string id = Prefix + tile.Coord;
        string eventId = id + ":founded";
        var pack = new MonsterPopulation(DemoPredatorEncounterRules.PopulationId(tile.Coord), "wolf", tile.Coord, 1, 1);
        if (!new HexWorldNodes(history).EstablishDen(world, pack, id, eventId)) return;
        DemoPredatorEncounters.AddWolf(world, map, tile.Coord, candidate.RegionId,
            RegionGeometry.LocalPlace(map, tile.Coord), predators, useLocalSpirit: true);
        ActionExecutor.Emit(world, eventId, "WildDenFounded", id);
    }

    internal static void Validate(WorldState world, HexMapState map, IEnumerable<HexWorldNode> history)
    {
        foreach (var node in history.Where(item => item.Id.StartsWith(Prefix, StringComparison.Ordinal)))
        {
            if (map.DemoWildlifeDanger?.DenGrowth is null || world.Time is not { Rules.TicksPerDay: > 0 } time ||
                node.Id != Prefix + node.Anchor || node.Kind != HexWorldNodeKind.MonsterDen || node.OwnerId is not null ||
                node.CreatedAt <= 0 || node.CreatedAt % time.Rules.TicksPerDay != 0 ||
                node.CreationEvent != node.Id + ":founded" ||
                node.SourceId != DemoPredatorEncounterRules.PopulationId(node.Anchor) ||
                map.EcologyCombatants?.GetValueOrDefault("hunt-wolf:" + node.Anchor) != node.SourceId ||
                map.Ecology?.Populations.Any(population => population.Id == node.SourceId &&
                    population.Cell == node.Anchor && population.Species == "wolf" && population.Capacity == 1) != true)
                throw new InvalidDataException("Invalid grown wolf den");
        }
    }
}
