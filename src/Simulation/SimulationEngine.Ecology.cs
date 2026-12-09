using System.Text.Json;
using Cultivation.Domain;

namespace Cultivation.Simulation;

public sealed partial class SimulationEngine
{
    private sealed record EcologyMigration(string Origin, string Destination, long Count);

    public void SaveLocalConstruction(LocalConstructionSnapshot layout)
    {
        lock (gate)
        {
            var map = state.HexMap ?? throw new InvalidOperationException("Missing construction map.");
            if (!map.Sites.Any(site => site.Id == layout.SiteId))
                throw new InvalidOperationException("Missing construction site.");
            var validated = new LocalConstruction(state, layout).Snapshot();
            map.LocalSites ??= [];
            int index = map.LocalSites.FindIndex(site => site.SiteId == layout.SiteId);
            if (index < 0) map.LocalSites.Add(validated);
            else map.LocalSites[index] = validated;
        }
    }

    public void ScheduleEcologyMigration(string id, long dueAt, string origin, string destination, long count)
    {
        lock (gate)
        {
            if (state.Time?.DiscreteEvents is not { } events || state.HexMap?.Ecology is not { } ecology)
                throw new InvalidOperationException("This world has no scheduled ecology.");
            string key = "ecology-migration:" + id;
            var migration = new EcologyMigration(origin, destination, count);
            if (string.IsNullOrWhiteSpace(id) || events.Versions.ContainsKey(key) || !ValidMigration(ecology, migration))
                throw new ArgumentException("Invalid or reused ecology migration.");
            new EventScheduler(events).Schedule(dueAt, SimulationEventKind.EcologyMigration, key,
                detail: JsonSerializer.Serialize(migration));
        }
    }

    private void ResolveEcologyMigration(SimulationEvent item)
    {
        var map = state.HexMap!;
        var migration = JsonSerializer.Deserialize<EcologyMigration>(item.Detail!)!;
        var ecology = new HexEcology(map.Ecology!);
        bool moved = ecology.Migrate(map, migration.Origin, migration.Destination, migration.Count);
        if (moved) map.Ecology = ecology.Snapshot();
        ActionExecutor.Emit(state, item.CorrelationId, moved ? "EcologyMigrated" : "EcologyMigrationRejected", item.Detail!);
    }

    private static bool ValidMigration(HexEcologySnapshot ecology, EcologyMigration migration) =>
        migration.Count > 0 && migration.Origin != migration.Destination &&
        ecology.Populations.Any(p => p.Id == migration.Origin) && ecology.Populations.Any(p => p.Id == migration.Destination);

    internal static void ValidateEcologyEvents(WorldState world)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in world.Time?.DiscreteEvents?.Pending.Where(e => e.Kind == SimulationEventKind.EcologyMigration) ?? [])
        {
            if (world.HexMap?.Ecology is not { } ecology || item.Detail is null || item.Blocking ||
                !item.CorrelationId.StartsWith("ecology-migration:", StringComparison.Ordinal) ||
                !ids.Add(item.CorrelationId))
                throw new InvalidDataException("Invalid queued ecology migration.");
            try
            {
                if (JsonSerializer.Deserialize<EcologyMigration>(item.Detail) is not { } migration || !ValidMigration(ecology, migration))
                    throw new InvalidDataException("Invalid queued ecology migration.");
            }
            catch (JsonException error) { throw new InvalidDataException("Invalid ecology migration payload.", error); }
        }
    }
}
