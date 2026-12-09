using System.Text.Json;
using Cultivation.Domain;

namespace Cultivation.Simulation;

public sealed record HexEcologyScenarioSnapshot(HexEcologySnapshot Ecology, DiscreteEventState Events);
public sealed record EcologyEventResult(string Id, long At, bool Applied);

// Independent scenario using the same event ordering and queue limits as the simulation engine.
public sealed class HexEcologyScenario
{
    private sealed record PopulationChange(string PopulationId, string? DestinationId, long Births, long Deaths, long Migrants);
    private readonly HexMapState map;
    private readonly DiscreteEventState events;
    private readonly EventScheduler scheduler;
    public HexEcology Ecology { get; }

    public HexEcologyScenario(HexMapState map, HexEcologySnapshot ecology, EventQueueRules rules)
        : this(map, new HexEcologyScenarioSnapshot(ecology, new() { Rules = rules })) { }

    public HexEcologyScenario(HexMapState map, HexEcologyScenarioSnapshot snapshot)
    {
        this.map = map;
        Ecology = new(snapshot.Ecology);
        events = CopyEvents(snapshot.Events);
        scheduler = new(events);
        foreach (var item in events.Pending) ValidateChange(item);
    }

    public HexEcologyScenarioSnapshot Snapshot() => new(Ecology.Snapshot(), CopyEvents(events));

    public void SchedulePopulationChange(string eventId, long at, string populationId, long births, long deaths) =>
        Schedule(eventId, at, new(populationId, null, births, deaths, 0));

    public void ScheduleMigration(string eventId, long at, string populationId, string destinationId, long count) =>
        Schedule(eventId, at, new(populationId, destinationId, 0, 0, count));

    private void Schedule(string eventId, long at, PopulationChange change)
    {
        ValidateChange(change);
        if (events.Versions.ContainsKey(eventId))
            throw new ArgumentException("Ecology event ID has already been used.", nameof(eventId));
        scheduler.Schedule(at, SimulationEventKind.Signal, eventId, detail: JsonSerializer.Serialize(change));
    }

    public AdvanceResult AdvanceTo(long at, ICollection<EcologyEventResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        return scheduler.AdvanceTo(at, item =>
        {
            var change = ValidateChange(item);
            bool applied = change.DestinationId is { } destination
                ? Ecology.Migrate(map, change.PopulationId, destination, change.Migrants)
                : Ecology.UpdateNumbers(change.PopulationId, change.Births, change.Deaths);
            results.Add(new(item.CorrelationId, item.DueAt, applied));
        });
    }

    private PopulationChange ValidateChange(SimulationEvent item)
    {
        if (item.Kind != SimulationEventKind.Signal || item.Detail is null || item.Blocking)
            throw new InvalidDataException("Invalid ecology event.");
        var change = JsonSerializer.Deserialize<PopulationChange>(item.Detail)
            ?? throw new InvalidDataException("Ecology event has no population change.");
        ValidateChange(change);
        return change;
    }

    private void ValidateChange(PopulationChange change)
    {
        _ = Ecology.Population(change.PopulationId);
        if (change.DestinationId is { } destination)
        {
            _ = Ecology.Population(destination);
            if (destination == change.PopulationId || change.Migrants <= 0 || change.Births != 0 || change.Deaths != 0)
                throw new ArgumentException("Invalid migration request.");
        }
        else if (change.Births < 0 || change.Deaths < 0 || change.Migrants != 0)
            throw new ArgumentException("Invalid population change.");
    }

    private static DiscreteEventState CopyEvents(DiscreteEventState state) => new()
    {
        FormatVersion = state.FormatVersion,
        Rules = state.Rules,
        WorldTime = state.WorldTime,
        NextSequence = state.NextSequence,
        Pending = [.. state.Pending],
        Versions = new(state.Versions, StringComparer.Ordinal),
        ConsumedEventIds = [.. state.ConsumedEventIds]
    };
}
