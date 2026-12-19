using Cultivation.Domain;

namespace Cultivation.Simulation;

internal sealed class WorldSpatialIndex(WorldState world, IReadOnlyDictionary<string, CharacterState>? charactersById = null)
{
    private ILookup<string, CharacterState>? byRegion;
    private Dictionary<string, HexCoord>? paidWorkplaces;

    internal IReadOnlyDictionary<string, CharacterState> ById { get; } = charactersById ?? world.Characters.ToDictionary(c => c.Id, StringComparer.Ordinal);
    internal ILookup<string, CharacterState> ByRegion => byRegion ??= world.Characters.ToLookup(c => c.RegionId, StringComparer.Ordinal);
    internal ILookup<(string Region, string Location), CharacterState> ByLocation { get; } = world.Characters.ToLookup(c => (c.RegionId, c.DemoLocationId));
    internal HashSet<string> ScheduledActors { get; } = world.Scheduled.Select(s => s.Intent.ActorId).ToHashSet(StringComparer.Ordinal);

    internal HexCoord? LastPaidWorkplace(string actorId)
    {
        if (paidWorkplaces is null)
        {
            paidWorkplaces = new(StringComparer.Ordinal);
            foreach (var receipt in world.PaidServiceReceipts)
                if (receipt.Success && receipt.Contract.Position is { } position)
                    paidWorkplaces[receipt.Contract.ProviderId] = position;
        }
        return paidWorkplaces.TryGetValue(actorId, out var workplace) ? workplace : null;
    }

    internal static Dictionary<string, long> LatestNotifications(WorldState w)
    {
        var latest = new Dictionary<string, long>(StringComparer.Ordinal);
        if (w.Notifications.Count == 0) return latest;

        var remaining = w.Notifications.Select(notification => notification.EventSequence).ToHashSet();
        var ticks = new Dictionary<long, long>(remaining.Count);
        foreach (var e in w.Events)
        {
            if (!remaining.Remove(e.Sequence)) continue;
            ticks.Add(e.Sequence, e.Tick);
            if (remaining.Count == 0) break;
        }
        foreach (var notification in w.Notifications)
        {
            long tick = ticks.GetValueOrDefault(notification.EventSequence, -1);
            if (!latest.TryGetValue(notification.RecipientId, out long previous) || tick > previous)
                latest[notification.RecipientId] = tick;
        }
        return latest;
    }
}
