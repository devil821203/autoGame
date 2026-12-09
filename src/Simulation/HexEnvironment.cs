using Cultivation.Domain;

namespace Cultivation.Simulation;

public enum HexResourceHabitat { Plains, Forest, Mountain, DryLand, Water }

public sealed record HexResourceRule(string ResourceId, HexResourceHabitat Habitat,
    long Capacity, long Regeneration, bool Finite);

public sealed record HexEnvironmentChange(HexTile EffectiveTile, bool PassabilityChanged,
    bool MovementCostChanged, IReadOnlyList<string> AddedResources, IReadOnlyList<string> RemovedResources);

public sealed class HexEnvironment
{
    private readonly Dictionary<string, HexResourceRule> _rules;
    private readonly long _forestThreshold;
    private readonly long _waterThreshold;

    public HexEnvironment(long forestThreshold, long waterThreshold, IEnumerable<HexResourceRule> rules)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(forestThreshold);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(waterThreshold);
        _forestThreshold = forestThreshold;
        _waterThreshold = waterThreshold;
        _rules = new(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            if (string.IsNullOrWhiteSpace(rule.ResourceId) || !Enum.IsDefined(rule.Habitat) ||
                rule.Capacity <= 0 || rule.Regeneration < 0 || (rule.Finite && rule.Regeneration != 0) ||
                !_rules.TryAdd(rule.ResourceId, rule))
                throw new ArgumentException($"Invalid or duplicate resource rule: {rule.ResourceId}", nameof(rules));
        }
    }

    public HexTile Project(HexTile baseTile, long vegetation, long water)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(vegetation);
        ArgumentOutOfRangeException.ThrowIfNegative(water);
        var terrain = water >= _waterThreshold ? HexTerrain.Lake : baseTile.Terrain;
        return baseTile with { Terrain = terrain, Forest = terrain != HexTerrain.Lake && vegetation >= _forestThreshold };
    }

    public IReadOnlyList<string> Resources(HexTile effectiveTile) =>
        _rules.Values.Where(rule => Supports(effectiveTile, rule.Habitat))
            .Select(rule => rule.ResourceId).Order(StringComparer.Ordinal).ToArray();

    public HexEnvironmentChange Update(HexMapState map, HexTile previous, HexTile baseTile, long vegetation, long water)
    {
        if (previous.Coord != baseTile.Coord)
            throw new ArgumentException("Environment update must target the same cell.", nameof(previous));
        var current = Project(baseTile, vegetation, water);
        var before = Resources(previous);
        var after = Resources(current);
        return new(current, HexNavigation.Passable(previous) != HexNavigation.Passable(current),
            HexNavigation.Cost(map, previous) != HexNavigation.Cost(map, current),
            after.Except(before, StringComparer.Ordinal).ToArray(),
            before.Except(after, StringComparer.Ordinal).ToArray());
    }

    // Calculate the quantity a resolved regeneration event may credit to the inventory ledger.
    public long RegenerationAmount(HexTile effectiveTile, string resourceId, long available, long reserved)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(available);
        ArgumentOutOfRangeException.ThrowIfNegative(reserved);
        var rule = _rules[resourceId];
        long remainingCapacity = rule.Capacity - Math.Min(rule.Capacity, available);
        remainingCapacity -= Math.Min(remainingCapacity, reserved);
        return Supports(effectiveTile, rule.Habitat) && !rule.Finite
            ? Math.Min(remainingCapacity, rule.Regeneration)
            : 0;
    }

    internal static bool Supports(HexTile tile, HexResourceHabitat habitat) => habitat switch
    {
        HexResourceHabitat.Water => tile.Terrain == HexTerrain.Lake,
        HexResourceHabitat.Mountain => tile.Mountain && tile.Terrain != HexTerrain.Lake,
        HexResourceHabitat.Forest => tile.Forest && HexNavigation.Passable(tile),
        HexResourceHabitat.Plains => tile.Terrain == HexTerrain.Plains && !tile.Forest && !tile.Mountain,
        HexResourceHabitat.DryLand => tile.Terrain == HexTerrain.Desert && !tile.Forest && !tile.Mountain,
        _ => false
    };
}
