using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class ScheduledEventIntegrity
{
    internal static void Validate(WorldState w)
    {
        var work=w.Scheduled.Select(t=>(t.Sequence,t.DueAtSeconds,t.Intent,Kind:SimulationEventKind.ScheduledWork))
            .Concat(w.Time?.Deferred.Select(t=>(t.Sequence,t.DueAtSeconds,t.Intent,Kind:SimulationEventKind.DeferredWork))??[]).ToArray();
        if(w.Time?.IndependentScheduledEvents!=true){if(work.Any(t=>t.DueAtSeconds is not null))throw new InvalidDataException("Seconds scheduled work requires current mode");return;}
        if(!w.Time.IndependentLifeEvents||w.Time.DiscreteEvents is not {} events)throw new InvalidDataException("Invalid independent work mode");
        if (work.Length == 0) return;
        var current = new Dictionary<(SimulationEventKind Kind, string Id, string? Detail, long Due), int>();
        foreach (var item in events.Pending)
        {
            if (item.Kind is not (SimulationEventKind.ScheduledWork or SimulationEventKind.DeferredWork) ||
                item.Version != events.Versions[item.CorrelationId]) continue;
            var key = (item.Kind, item.CorrelationId, item.Detail, item.DueAt);
            current[key] = current.GetValueOrDefault(key) + 1;
        }
        foreach(var task in work){
            if(task.Sequence<=0||task.Sequence>=w.NextSequence||task.DueAtSeconds is not {} due||due<events.WorldTime||
                current.GetValueOrDefault((task.Kind, task.Intent.Id, task.Sequence.ToString(System.Globalization.CultureInfo.InvariantCulture), due)) != 1)
                throw new InvalidDataException("Scheduled work deadline/event mismatch");
        }
    }
}
