using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class HexRiverGeneration
{
    internal static void EnableFresh(HexMapState map)
    {
        if (map.Regional is not { Frontier.Rules.Rivers.MountainHeadwaters: int count } topology) return;
        var tiles = map.Tiles.ToDictionary(tile => tile.Coord);
        if (topology.Frontier.Rules.NorthCoast is { } coast)
        {
            int width = checked(topology.Rules.Width * topology.Rules.Regions.Length);
            for (int q = 0; q < width; q++)
                for (int r = -1; r >= -(coast.LandRows + coast.VariationRows + 1); r--)
                {
                    var cell = new HexCoord(q, r);
                    var tile = CoastTile(topology, cell, coast);
                    tiles.Add(cell, tile);
                    if (HexNavigation.IsWater(tile)) break;
                }
        }

        // Distances from the fixed outlets give each land cell a lower neighbor.
        // A mountain adds relief cost to the incoming route. Every chosen reach
        // follows a lower distance, so routes can merge without forming cycles.
        var distance = new Dictionary<HexCoord, int>();
        var downhill = new Dictionary<HexCoord, HexCoord>();
        var frontier = new PriorityQueue<HexCoord, (int Steps, int Q, int R)>();
        foreach (var outlet in tiles.Values.Where(HexNavigation.IsWater))
        {
            distance.Add(outlet.Coord, 0);
            frontier.Enqueue(outlet.Coord, (0, outlet.Coord.Q, outlet.Coord.R));
        }
        while (frontier.TryDequeue(out var low, out var priority))
        {
            if (distance[low] != priority.Steps) continue;
            foreach (var high in low.Neighbors())
            {
                if (!tiles.TryGetValue(high, out var tile) || HexNavigation.IsWater(tile)) continue;
                int steps = priority.Steps + (tile.Mountain ? 3 : 1);
                if (steps >= distance.GetValueOrDefault(high, int.MaxValue)) continue;
                distance[high] = steps;
                downhill[high] = low;
                frontier.Enqueue(high, (steps, high.Q, high.R));
            }
        }

        var random = new HexChunkGeneration(topology.Seed, topology.GeneratorVersion);
        var courses = new Dictionary<HexCoord, HexCoord>();
        foreach (var source in tiles.Values.Where(tile => tile.Mountain && downhill.ContainsKey(tile.Coord))
            .Select(tile => tile.Coord).OrderBy(random.SampleCell).ThenBy(cell => cell.Q).ThenBy(cell => cell.R).Take(count))
        {
            var cell = source;
            while (downhill.TryGetValue(cell, out var next) && courses.TryAdd(cell, next)) cell = next;
        }
        map.RiverNetwork = new(courses.OrderBy(pair => pair.Key.Q).ThenBy(pair => pair.Key.R)
            .Select(pair => new HexRiverReach(pair.Key, pair.Value)).ToArray());
    }

    internal static void Validate(HexMapState map, IReadOnlyDictionary<HexCoord, HexTile> published)
    {
        if (map.Regional is not { Frontier.Rules.Rivers.MountainHeadwaters: int sources } topology)
        {
            if (map.RiverNetwork is not null) throw new InvalidDataException("River courses without terrain generation rules");
            return;
        }
        var rivers = map.RiverNetwork ?? throw new InvalidDataException("Missing river courses for the saved terrain rules");
        var reaches = new Dictionary<HexCoord, HexCoord>();
        var incoming = new HashSet<HexCoord>();
        foreach (var reach in rivers.Reaches)
        {
            if (reach is null || Tile(reach.From) is not { } origin || HexNavigation.IsWater(origin) ||
                Tile(reach.To) is null || !reach.From.IsAdjacentTo(reach.To) || !reaches.TryAdd(reach.From, reach.To))
                throw new InvalidDataException("Invalid river reach");
            incoming.Add(reach.To);
        }

        var roots = reaches.Keys.Where(cell => !incoming.Contains(cell)).ToArray();
        if (roots.Length > sources || roots.Any(cell => Tile(cell)?.Mountain != true))
            throw new InvalidDataException("Invalid river headwater");
        var explored = new HashSet<HexCoord>();
        foreach (var root in roots)
        {
            var cell = root;
            var path = new HashSet<HexCoord>();
            while (reaches.TryGetValue(cell, out var next) && !explored.Contains(cell))
            {
                if (!path.Add(cell)) throw new InvalidDataException("River course cycle");
                cell = next;
            }
            if (!reaches.ContainsKey(cell) && (Tile(cell) is not { } outlet || !HexNavigation.IsWater(outlet)))
                throw new InvalidDataException("River course ends before reaching a lake or ocean");
            explored.UnionWith(path);
        }
        if (explored.Count != reaches.Count)
            throw new InvalidDataException("Isolated river cycle");

        HexTile? Tile(HexCoord cell)
        {
            if (published.TryGetValue(cell, out var existing)) return existing;
            var frontier = topology.Frontier;
            int width = topology.Rules.Width * topology.Rules.Regions.Length;
            if (frontier.Rules.NorthCoast is not { } coast || cell.Q < 0 || cell.Q >= width ||
                cell.R >= 0 || cell.R < -(coast.LandRows + coast.VariationRows + 1)) return null;
            return CoastTile(topology, cell, coast);
        }
    }

    private static HexTile CoastTile(RegionalWorldState topology, HexCoord cell, FrontierCoastRules coast) =>
        new(cell, RegionalFrontierGeneration.IsOcean(cell, topology.Seed, topology.Frontier!.Rules.ChunkSize, coast)
            ? HexTerrain.Ocean : HexTerrain.Plains);
}
