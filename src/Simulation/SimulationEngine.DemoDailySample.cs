using Cultivation.Domain;

namespace Cultivation.Simulation;

public sealed record DemoDailySettlement(string Id, int Population, int WorkingPopulation);
public sealed record DemoDailyWildlife(SmallGameCoverage[] SmallGame, int ActiveDens, int RankedWolves, int MaximumWolfRank);
public sealed record DemoSoakCounters(int LivingNpcs, int LedgerRows, int HistoryEvents, int PendingEvents,
    int ConsumedEventIds, int CompletedActions, long Decisions);

// Diagnostic data only. A live capture always owns its ledger list.
public sealed record DemoDailySample(long Tick, int Actors, int LivingResidents, DemoDailySettlement[] Settlements,
    MonsterPopulation[]? Ecology, TradeReceipt[] LastTrades, MarketFill[]? LastOrderBookFills, long? Decisions,
    List<LedgerEntry> Ledger)
{
    public DemoDailyWildlife? Wildlife { get; init; }

    public static DemoDailySample FromSnapshot(WorldState snapshot) => Capture(snapshot, snapshot.Ledger);

    internal static DemoDailySample Capture(WorldState world, List<LedgerEntry> ledger) => new(
        world.Clock.Tick,
        world.Characters.Count(actor => actor.Health > 0),
        world.Characters.Count(actor => actor.Health > 0 && actor.MonsterKind == MonsterKind.None &&
            actor.Id != world.ControlledCharacterId),
        world.Settlements.Select(settlement => new DemoDailySettlement(settlement.Id, settlement.Population,
            settlement.WorkingPopulation)).ToArray(),
        world.HexMap?.Ecology?.Populations.ToArray(),
        world.Trades.GroupBy(trade => (trade.MarketId, trade.ResourceId)).Select(group => group.Last()).ToArray(),
        world.Time?.MarketOrders?.Fills.GroupBy(fill => (fill.VenueId, fill.ResourceId))
            .Select(group => group.Last()).ToArray(),
        world.Time?.EventDecisions?.Evaluations,
        ledger)
    {
        Wildlife = world.HexMap?.DemoWildHunting?.Rules.AuditRegionalCoverage == true
            ? ReadWildlife(world) : null
    };

    private static DemoDailyWildlife ReadWildlife(WorldState world)
    {
        var map = world.HexMap!;
        int dens = (map.NodeHistory ?? []).Count(node => node.Kind == HexWorldNodeKind.MonsterDen && node.ClosedAt is null);
        int ranked = 0, maximum = 0;
        foreach (var actor in world.Characters)
        {
            if (actor is not { MonsterKind: MonsterKind.Wolf, Health: > 0, DemoWolfRank: > 0 }) continue;
            ranked++;
            maximum = Math.Max(maximum, actor.DemoWolfRank);
        }
        return new(DemoWildHuntingActions.SummarizeForAudit(world), dens, ranked, maximum);
    }
}

public sealed partial class SimulationEngine
{
    public DemoSoakCounters CaptureDemoSoakCounters()
    {
        lock (gate)
        {
            var time = state.Time ?? throw new InvalidOperationException("The soak needs discrete time.");
            var events = time.DiscreteEvents!;
            return new(state.Characters.Count(actor => actor.Health > 0 && actor.Id != state.ControlledCharacterId &&
                    actor.MonsterKind == MonsterKind.None),
                state.Ledger.Count, state.Events.Count, events.Pending.Count, events.ConsumedEventIds.Count,
                time.ActionRuntime?.Actions.Values.Count(value => value.Phase == ActionPhase.Completed) ?? 0,
                time.EventDecisions?.Evaluations ?? 0);
        }
    }

    public DemoDailySample CaptureDemoDailySample() => CaptureDemoDailySample(0);

    // Within a continuous soak run, the engine only appends to the ledger.
    // The caller can capture its unread suffix without exposing the engine's list.
    public DemoDailySample CaptureDemoDailySample(int ledgerOffset)
    {
        lock (gate)
        {
            if (ledgerOffset < 0 || ledgerOffset > state.Ledger.Count)
                throw new ArgumentOutOfRangeException(nameof(ledgerOffset));
            return DemoDailySample.Capture(state, state.Ledger.GetRange(ledgerOffset, state.Ledger.Count - ledgerOffset));
        }
    }
}
