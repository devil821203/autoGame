using Cultivation.Domain;

namespace Cultivation.Simulation;

public sealed record DemoDailySettlement(string Id, int Population, int WorkingPopulation);

// Diagnostic data only. A live capture always owns its ledger list.
public sealed record DemoDailySample(long Tick, int Actors, int LivingResidents, DemoDailySettlement[] Settlements,
    MonsterPopulation[]? Ecology, TradeReceipt[] LastTrades, MarketFill[]? LastOrderBookFills, long? Decisions,
    List<LedgerEntry> Ledger)
{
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
        ledger);
}

public sealed partial class SimulationEngine
{
    public DemoDailySample CaptureDemoDailySample()
    {
        lock (gate) return DemoDailySample.Capture(state, new List<LedgerEntry>(state.Ledger));
    }
}
