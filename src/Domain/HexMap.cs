namespace Cultivation.Domain;

public readonly record struct HexCoord(int Q, int R)
{
    private static readonly (int Q, int R)[] NeighborOffsets = [(1, 0), (1, -1), (0, -1), (-1, 0), (-1, 1), (0, 1)];

    internal static int NeighborCount => NeighborOffsets.Length;

    internal bool TryNeighbor(int index, out HexCoord neighbor)
    {
        var offset = NeighborOffsets[index];
        long q = (long)Q + offset.Q;
        long r = (long)R + offset.R;
        if (q is >= int.MinValue and <= int.MaxValue && r is >= int.MinValue and <= int.MaxValue)
        {
            neighbor = new((int)q, (int)r);
            return true;
        }
        neighbor = default;
        return false;
    }

    public IEnumerable<HexCoord> Neighbors()
    {
        for (int index = 0; index < NeighborCount; index++)
            if (TryNeighbor(index, out var neighbor)) yield return neighbor;
    }

    public long DistanceTo(HexCoord other)
    {
        long dq = (long)Q - other.Q;
        long dr = (long)R - other.R;
        return (Math.Abs(dq) + Math.Abs(dr) + Math.Abs(dq + dr)) / 2;
    }

    public bool IsAdjacentTo(HexCoord other) => DistanceTo(other) == 1;

    public override string ToString() => $"hex:{Q}:{R}";
}

// Chunk coordinates address storage, independently of the world's gameplay regions.
public readonly record struct HexChunkAddress(int ChunkQ, int ChunkR, int LocalQ, int LocalR)
{
    public static HexChunkAddress FromCell(HexCoord cell, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var (q, localQ) = SplitAxis(cell.Q, width);
        var (r, localR) = SplitAxis(cell.R, height);
        return new(q, r, localQ, localR);
    }

    private static (int Chunk, int Local) SplitAxis(int coordinate, int size)
    {
        int chunk = Math.DivRem(coordinate, size, out int local);
        return local < 0 ? (chunk - 1, local + size) : (chunk, local);
    }
}
public enum HexTerrain { Plains, Desert, Lake, Ocean }
// Keep existing numeric IDs: removed country kind 0 is deliberately not reused.
public enum OrganizationKind { Sect = 1, Gang = 2, Stronghold = 3, MerchantGuild = 4, School = 5, Clan = 6 }
public sealed record HexTile(HexCoord Coord, HexTerrain Terrain = HexTerrain.Plains, bool Mountain = false,
    bool Forest = false, string? Settlement = null, string? PlaceId = null,
    string? LocalOrganizationId = null);
public sealed record HexMovementRules(int PlainsTicks = 1, int ForestTicks = 2, int DesertTicks = 3);
public sealed record HexBridge(HexCoord A, HexCoord B)
{
    public bool Crosses(HexCoord from, HexCoord to) =>
        (A == from && B == to) || (B == from && A == to);
}
public sealed class HexMapState
{
    public RegionalWorldState? Regional { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HexCoord? HerbEnvironmentCell { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HexEcologySnapshot? Ecology { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoWildlifeDangerRules? DemoWildlifeDanger { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoWildHuntingState? DemoWildHunting { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoForageState? DemoForage { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoSpiritFieldState? DemoSpiritField { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoSpiritGeneratorState? DemoSpiritGenerator { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoSpiritDepositsState? DemoSpiritDeposits { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? EcologyCombatants { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<HexWorldNode>? NodeHistory { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<LocalConstructionSnapshot>? LocalSites { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? DemoCourtyardRadius { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<SiteConstructionOffer>? ConstructionOffers { get; set; }
    public List<SceneSite> Sites { get; set; } = [];
    public int Version { get; set; } = 1;
    public HexMovementRules Movement { get; set; } = new();
    public List<HexTile> Tiles { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<HexBridge>? Bridges { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HexRiverNetwork? RiverNetwork { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoTravelLoadRules? TravelLoadRules { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoStoragePouchRules? DemoStoragePouch { get; set; }
    public List<HexJourney> Journeys { get; set; } = [];
    public List<BuildingDefinition> BuildingDefinitions { get; set; } = [];
    public List<HexBuilding> Buildings { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoAttachedVillageState? DemoAttachedVillages { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoCropState? DemoCrops { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoRegionalReputationState? DemoRegionalReputation { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoClinicRules? DemoClinic { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<PrivateClinicInstallation>? PrivateClinics { get; set; }
}
public sealed record HexJourney(string ActorId, string IntentId, string TargetId, List<HexCoord> Remaining)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HexTravelBurden? Burden { get; init; }
}
public sealed record BuildingDefinition(string Id, string Name, OrganizationKind Kind, long Cost, long Ticks, string? Service = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    Dictionary<string, long>? Materials = null)
{
    public bool AllowsOrganization(OrganizationKind kind) =>
        kind == Kind || (Service is DemoAttachedVillageRules.BuildingId or DemoCropRules.PlotId or DemoClinicRules.BuildingId) && Enum.IsDefined(kind);
}
public enum BuildingStatus { Constructing, Complete, Cancelled, Suspended }
public sealed record HexBuilding(string Id, string DefinitionId, string OrganizationId, HexCoord Coord,
    BuildingStatus Status, long DueTick = 0, string? IntentId = null);

public static class HexNavigation
{
    public static bool IsWater(HexTile tile) => tile.Terrain is HexTerrain.Lake or HexTerrain.Ocean;
    public static bool Passable(HexTile tile) => !tile.Mountain && !IsWater(tile);
    public static int Cost(HexMapState map, HexTile tile) =>
        Cost(map, tile, map.Regional?.Frontier?.Rules.RoadTicks is not null && Passable(tile)
            ? RegionGeometry.At(map, tile.Coord) : null);

    private static int Cost(HexMapState map, HexTile tile, WorldRegion? region)
    {
        int terrain = tile.Forest ? map.Movement.ForestTicks :
            tile.Terrain == HexTerrain.Desert ? map.Movement.DesertTicks : map.Movement.PlainsTicks;
        return map.Regional is { Frontier.Rules.RoadTicks: int road } topology &&
            RegionGeometry.HasRoad(topology, tile, region)
            ? Math.Min(terrain,road) : terrain;
    }
    public static HexCoord? Resolve(HexMapState map, string id)
    {
        var place = map.Tiles.FirstOrDefault(t => t.PlaceId == id);
        if (place is not null) return place.Coord;
        return ParseCoordinate(id) is { } cell && map.Tiles.Any(tile => tile.Coord == cell) ? cell : null;
    }

    public static HexCoord? ParseCoordinate(string id)
    {
        var parts = id.Split(':');
        return parts.Length == 3 && parts[0] == "hex" && int.TryParse(parts[1], out int q) && int.TryParse(parts[2], out int r)
            ? new(q, r) : null;
    }
    public static int StepCost(HexMapState map,HexCoord from,HexTile to) =>
        Cost(map,to) + RiverCrossingCost(map, from, to.Coord);
    public static bool IsUnbridgedRiverCrossing(HexMapState map, HexCoord from, HexCoord to) =>
        RegionGeometry.HasRiverEdge(map, from, to) && map.Bridges?.Any(bridge => bridge.Crosses(from, to)) != true;
    public static int CrossingStamina(HexMapState map, HexCoord from, HexCoord to) =>
        IsUnbridgedRiverCrossing(map, from, to) ? map.Regional!.Frontier!.Rules.Rivers!.CrossingStamina ?? 0 : 0;
    private static int RiverCrossingCost(HexMapState map, HexCoord from, HexCoord to) =>
        IsUnbridgedRiverCrossing(map, from, to)
            ? map.Regional!.Frontier!.Rules.Rivers!.CrossingTicks : 0;
    public static HexCoord Position(HexMapState map, CharacterState actor) => actor.HexPosition ?? Resolve(map, actor.DemoLocationId)
        ?? throw new InvalidDataException("Missing hex position");
    // Stable Dijkstra search: deterministic ties; all costs are positive integer Ticks.
    public static List<HexCoord>? Path(HexMapState map, HexCoord from, HexCoord to) =>
        Path(map,from,to,out _);

    public static List<HexCoord>? Path(HexMapState map, HexCoord from, HexCoord to, out long duration) =>
        Path(map,from,to,out duration,null);

    public static List<HexCoord>? Path(HexMapState map, HexCoord from, HexCoord to, out long duration,
        IReadOnlySet<HexCoord>? avoid, int extraStepTicks = 0) =>
        FindPath(map, from, to, out duration, avoid, null, extraStepTicks);

    private static List<HexCoord>? FindPath(HexMapState map, HexCoord from, HexCoord to, out long duration,
        IReadOnlySet<HexCoord>? avoid, IReadOnlyDictionary<HexCoord, HexTile>? tiles, int extraStepTicks)
    {
        var previous = new Dictionary<HexCoord, HexCoord>();
        duration = Search(map, from, to, avoid, previous, tiles, extraStepTicks);
        if (duration == long.MaxValue) return null;
        var path = new List<HexCoord>();
        for (var at = to; at != from; at = previous[at]) path.Add(at);
        path.Reverse();
        return path;
    }

    private static long Search(HexMapState map, HexCoord from, HexCoord to, IReadOnlySet<HexCoord>? avoid,
        Dictionary<HexCoord, HexCoord>? previous, IReadOnlyDictionary<HexCoord, HexTile>? tiles = null, int extraStepTicks = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(extraStepTicks);
        if (from == to)
        {
            var start = tiles is null ? map.Tiles.FirstOrDefault(tile => tile.Coord == to) : tiles.GetValueOrDefault(to);
            return start is not null && Passable(start) ? 0 : long.MaxValue;
        }
        var topology = map.Regional;
        long minimumStep = topology?.Frontier?.Rules.Rivers?.CrossingTicks is not < 0
            ? Math.Max(0L, (long)Math.Min(Math.Min(map.Movement.PlainsTicks, map.Movement.ForestTicks),
                Math.Min(map.Movement.DesertTicks, topology?.Frontier?.Rules.RoadTicks ?? int.MaxValue)) + extraStepTicks)
            : 0;
        if (minimumStep > 0 && from.IsAdjacentTo(to) && avoid?.Contains(to) != true &&
            (tiles?.GetValueOrDefault(to) ?? map.Tiles.Find(tile => tile.Coord == to)) is { } adjacent &&
            Passable(adjacent) && (tiles?.ContainsKey(from) ?? map.Tiles.Exists(tile => tile.Coord == from)) &&
            RegionGeometry.Allows(map, from, to))
        {
            int direct = checked(StepCost(map, from, adjacent) + extraStepTicks);
            // A longer route needs at least two steps. Strict comparison preserves the established tie order.
            if (direct < 2 * minimumStep)
            {
                if (previous is not null) previous[to] = from;
                return direct;
            }
        }
        tiles ??= map.Tiles.ToDictionary(t => t.Coord);
        if (!tiles.ContainsKey(from) || !tiles.TryGetValue(to, out var goal) || !Passable(goal)) return long.MaxValue;
        var frontier = new PriorityQueue<HexCoord, (long Estimate, int Q, int R)>();
        // The search never edits the topology, so keep each visited cell's region with its cost.
        var costs = new Dictionary<HexCoord, (long Cost, WorldRegion? Region)>
        {
            [from] = (0, topology is null ? null : RegionGeometry.At(map, from))
        };
        // Use a lower bound for estimation only. Recorded paths retain Dijkstra's tie order.
        long Estimate(HexCoord cell, long cost) => previous is not null || minimumStep == 0
            ? cost : checked(cost + minimumStep * cell.DistanceTo(to));
        frontier.Enqueue(from, (Estimate(from, 0), from.Q, from.R));
        while (frontier.TryDequeue(out var at, out var priority))
        {
            var (costAt, origin) = costs[at];
            if (priority.Estimate != Estimate(at, costAt)) continue;
            if (at == to) return costAt;
            for (int direction = 0; direction < HexCoord.NeighborCount; direction++)
            {
                if (!at.TryNeighbor(direction, out var next) || avoid?.Contains(next) == true ||
                    !tiles.TryGetValue(next, out var tile) || !Passable(tile)) continue;
                bool visited = costs.TryGetValue(next, out var old);
                if (visited && old.Cost <= costAt) continue;
                var region = visited ? old.Region : topology is null ? null : RegionGeometry.At(map, next);
                if (topology is not null && !RegionGeometry.Allows(topology, at, next, origin, region)) continue;
                int stepCost = checked(Cost(map, tile, region) + RiverCrossingCost(map, at, next) + extraStepTicks);
                long cost = checked(costAt + stepCost);
                if (visited && old.Cost <= cost) continue;
                costs[next] = (cost, region);
                if (previous is not null) previous[next] = at;
                frontier.Enqueue(next, (Estimate(next, cost), next.Q, next.R));
            }
        }
        return long.MaxValue;
    }
    public static long Duration(HexMapState map, HexCoord from, HexCoord to, IReadOnlySet<HexCoord>? avoid = null) =>
        Search(map, from, to, avoid, null);

    // Keep the estimator local to a batch that does not edit or publish map tiles.
    public sealed class DurationEstimator(HexMapState map, Action<long>? recordPathTicks = null)
    {
        private readonly Dictionary<HexCoord, HexTile> tiles = map.Tiles.ToDictionary(tile => tile.Coord);
        private Dictionary<string, HexCoord>? places;

        public long Estimate(HexCoord from, HexCoord to, IReadOnlySet<HexCoord>? avoid = null) =>
            EstimateRoute(from, to, avoid, 0);

        public List<HexCoord>? Path(HexCoord from, HexCoord to, int extraStepTicks = 0)
        {
            if (recordPathTicks is null) return FindPath(map, from, to, out _, null, tiles, extraStepTicks);
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            var path = FindPath(map, from, to, out _, null, tiles, extraStepTicks);
            recordPathTicks(System.Diagnostics.Stopwatch.GetTimestamp() - started);
            return path;
        }

        public long Estimate(CharacterState actor, string target, int extraStepTicks = 0) =>
            RegionGeometry.Resolve(map, actor, target, Resolve) is { } to
                ? EstimateRoute(actor.HexPosition ?? Resolve(actor.DemoLocationId) ??
                    throw new InvalidDataException("Missing hex position"), to, null, extraStepTicks)
                : long.MaxValue;

        private HexCoord? Resolve(string id)
        {
            if (places is null)
            {
                places = new(StringComparer.Ordinal);
                foreach (var tile in map.Tiles)
                    if (tile.PlaceId is { } place)
                        places.TryAdd(place, tile.Coord);
            }
            if (places.TryGetValue(id, out var coord)) return coord;
            return ParseCoordinate(id) is { } cell && tiles.ContainsKey(cell) ? cell : null;
        }

        private long EstimateRoute(HexCoord from, HexCoord to, IReadOnlySet<HexCoord>? avoid, int extraStepTicks)
        {
            if (recordPathTicks is null) return Search(map, from, to, avoid, null, tiles, extraStepTicks);
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            long duration = Search(map, from, to, avoid, null, tiles, extraStepTicks);
            recordPathTicks(System.Diagnostics.Stopwatch.GetTimestamp() - started);
            return duration;
        }
    }

    public static long Duration(WorldState world, CharacterState actor, string target)
    {
        if (world.HexMap is not { } map) return DemoMap.TravelTicks(actor.DemoLocationId, target, world.MapRules);
        if (RegionGeometry.Resolve(map,actor,target) is not { } to) return long.MaxValue;
        int penalty = DemoTravelLoad.For(world, actor)?.Burden?.StepTicks ?? 0;
        return Search(map, Position(map, actor), to, null, null, extraStepTicks: penalty);
    }
}
