using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class MarketMaterialDiagnostics
{
    public sealed record Material(string ResourceId, long Required, long Held, long Deficit,
        decimal? LocalReferencePrice, long? BestLocalAsk, bool CanAffordAnAsk);

    public sealed record MoneyFlow(string Reason, long Credits, long Debits, long? LastCreditTick, long? LastDebitTick);

    public sealed record Specialist(string ActorId, string Profession, string? RegionId, string? Location,
        string? VenueId, int Health, bool SeverelyInjured, bool Hostile, long SpendableMoney,
        MoneyFlow[] MoneyFlows, Material[] Materials, ActionIntent? ImmediateMarketAction);

    public static IEnumerable<Specialist> Inspect(WorldState world, bool includeControlled = false)
    {
        if (world.Time is not { MarketOrders: { } market, DiscreteEvents: { } time } || world.LifeSystem is not { } life) yield break;
        var specialists = world.Characters.Where(actor => (includeControlled || actor.Id != world.ControlledCharacterId) &&
            actor.TestProfession is TestProfession.Physician or TestProfession.Pharmacist or TestProfession.Smith)
            .OrderBy(actor => actor.Id, StringComparer.Ordinal).ToArray();
        var moneyByActor = specialists.ToDictionary(actor => actor.Id,
            _ => new Dictionary<string, MoneyFlow>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var entry in world.Ledger)
        {
            if (entry.ResourceId != "spirit-stone") continue;
            if (moneyByActor.TryGetValue(entry.From, out var debits)) Record(debits, entry, credit: false);
            if (moneyByActor.TryGetValue(entry.To, out var credits)) Record(credits, entry, credit: true);
        }
        foreach (var actor in specialists)
        {
            var venue = market.Settings.Rules.Venues.FirstOrDefault(item => MarketOrders.IsAtVenue(world, actor, item));
            long money = Inventory.Balance(world, actor.Id, "spirit-stone");
            var flows = moneyByActor[actor.Id].Values.OrderBy(flow => flow.Reason, StringComparer.Ordinal).ToArray();
            var materials = DemoMarketTransport.MaterialRequirements(world, actor, life)
                .OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair =>
                {
                    long held = Inventory.Balance(world, actor.Id, pair.Key);
                    decimal? price = venue is null || !market.Settings.BasePrices.ContainsKey(pair.Key) ? null :
                        MarketOrders.Reference(world, venue.Id, pair.Key);
                    long? ask = venue is null ? null : market.Orders.Values.Where(order =>
                        order.VenueId == venue.Id && order.ResourceId == pair.Key && order.Side == MarketOrderSide.Sell &&
                        order.Phase == MarketOrderPhase.Open && order.ExpiresAt > time.WorldTime && order.OwnerId != actor.Id)
                        .Select(order => (long?)order.LimitPrice).Min();
                    return new Material(pair.Key, pair.Value, held, Math.Max(0, pair.Value - held), price, ask, ask is long cost && money >= cost);
                }).ToArray();
            yield return new(actor.Id, actor.TestProfession.ToString(), actor.RegionId, actor.DemoLocationId, venue?.Id,
                actor.Health, actor.SeverelyInjured, actor.Hostile, money, flows, materials,
                actor.Id == world.ControlledCharacterId ? null : MarketOrderDecisions.LocalMaterialOrder(world, actor, DecisionSource.Npc, observe: false));
        }
    }

    private static void Record(Dictionary<string, MoneyFlow> flows, LedgerEntry entry, bool credit)
    {
        var current = flows.GetValueOrDefault(entry.Reason) ?? new(entry.Reason, 0, 0, null, null);
        flows[entry.Reason] = credit
            ? current with { Credits = checked(current.Credits + entry.Quantity), LastCreditTick = Math.Max(current.LastCreditTick ?? entry.Tick, entry.Tick) }
            : current with { Debits = checked(current.Debits + entry.Quantity), LastDebitTick = Math.Max(current.LastDebitTick ?? entry.Tick, entry.Tick) };
    }
}
