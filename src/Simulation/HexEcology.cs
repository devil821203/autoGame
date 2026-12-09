using Cultivation.Domain;

namespace Cultivation.Simulation;

public sealed class HexEcology
{
    private readonly Dictionary<string, MonsterPopulation> populations;
    private readonly Dictionary<string, EliteMonster> elites;
    private readonly Dictionary<string, PopulationCombat> combat = new(StringComparer.Ordinal);
    private readonly HashSet<string> resolvedCombat = new(StringComparer.Ordinal);

    public HexEcology(IEnumerable<MonsterPopulation> initial, IEnumerable<EliteMonster> individuals)
    {
        populations = initial.ToDictionary(p => p.Id, StringComparer.Ordinal);
        elites = individuals.ToDictionary(m => m.Id, StringComparer.Ordinal);
        if (populations.Values.Any(p => string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Species) ||
                p.Count < 0 || p.Count > p.Capacity) ||
            elites.Values.Any(m => string.IsNullOrWhiteSpace(m.Id) || string.IsNullOrWhiteSpace(m.Species) || m.Health < 0))
            throw new ArgumentException("Invalid population or individual.");
    }

    public MonsterPopulation Population(string id) => populations[id];
    public EliteMonster Individual(string id) => elites[id];

    public HexEcology(HexEcologySnapshot snapshot) : this(snapshot.Populations, snapshot.Individuals)
    {
        foreach (var id in snapshot.ResolvedCombat)
            if (string.IsNullOrWhiteSpace(id) || !resolvedCombat.Add(id))
                throw new InvalidDataException("Duplicate or empty resolved combat ID.");
        foreach (var (id, reservation) in snapshot.ActiveCombat)
            if (!populations.ContainsKey(reservation.PopulationId) ||
                !ReserveCombat(id, reservation.PopulationId, reservation.Count))
                throw new InvalidDataException("Invalid restored population reservation.");
    }

    public HexEcologySnapshot Snapshot() => new(
        populations.Values.OrderBy(p => p.Id, StringComparer.Ordinal).ToArray(),
        elites.Values.OrderBy(m => m.Id, StringComparer.Ordinal).ToArray(),
        combat.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
        resolvedCombat.Order(StringComparer.Ordinal).ToArray());

    private long Available(MonsterPopulation population) => population.Count -
        combat.Values.Where(r => r.PopulationId == population.Id).Sum(r => r.Count);

    public bool Migrate(HexMapState map, string fromId, string toId, long count)
    {
        var origin = populations[fromId];
        var destination = populations[toId];
        if (fromId == toId || origin.Species != destination.Species || count <= 0 || count > Available(origin) ||
            count > destination.Capacity - destination.Count || !origin.Cell.IsAdjacentTo(destination.Cell) ||
            !map.Tiles.Any(tile => tile.Coord == origin.Cell) || !map.Tiles.Any(tile => tile.Coord == destination.Cell) ||
            !RegionGeometry.Allows(map, origin.Cell, destination.Cell)) return false;
        populations[fromId] = origin with { Count = origin.Count - count };
        populations[toId] = destination with { Count = destination.Count + count };
        return true;
    }

    public bool UpdateNumbers(string id, long births, long deaths)
    {
        var population = populations[id];
        if (births < 0 || deaths < 0 || deaths > Available(population) ||
            births > population.Capacity - (population.Count - deaths)) return false;
        populations[id] = population with { Count = population.Count - deaths + births };
        return true;
    }

    public bool ReserveCombat(string combatId, string populationId, long count) =>
        !string.IsNullOrWhiteSpace(combatId) && count > 0 && !resolvedCombat.Contains(combatId) &&
        count <= Available(populations[populationId]) && combat.TryAdd(combatId, new(populationId, count));

    public bool ResolveCombat(string combatId, long deaths)
    {
        if (!combat.TryGetValue(combatId, out var reservation) || deaths < 0 || deaths > reservation.Count)
            return false;
        var population = populations[reservation.PopulationId];
        populations[population.Id] = population with { Count = population.Count - deaths };
        combat.Remove(combatId);
        resolvedCombat.Add(combatId);
        return true;
    }

    public bool CancelCombat(string combatId) => ResolveCombat(combatId, 0);
}
