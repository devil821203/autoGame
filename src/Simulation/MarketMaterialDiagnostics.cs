using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class MarketMaterialDiagnostics
{
    public sealed record Material(string ResourceId, long Required, long Held, long Deficit,
        decimal? LocalReferencePrice, long? BestLocalAsk, bool CanAffordAnAsk);

    public sealed record Specialist(string ActorId, string Profession, string? RegionId, string? Location,
        string? VenueId, int Health, bool SeverelyInjured, bool Hostile, long SpendableMoney,
        Material[] Materials, ActionIntent? ImmediateMarketAction);

    public static IEnumerable<Specialist> Inspect(WorldState world)
    {
        if (world.Time is not { MarketOrders: { } market, DiscreteEvents: { } time } || world.LifeSystem is not { } life) yield break;
        foreach (var actor in world.Characters.Where(actor => actor.Id != world.ControlledCharacterId &&
            actor.TestProfession is TestProfession.Physician or TestProfession.Pharmacist or TestProfession.Smith)
            .OrderBy(actor => actor.Id, StringComparer.Ordinal))
        {
            var venue = market.Settings.Rules.Venues.FirstOrDefault(item => MarketOrders.IsAtVenue(world, actor, item));
            long money = Inventory.Balance(world, actor.Id, "spirit-stone");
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
                actor.Health, actor.SeverelyInjured, actor.Hostile, money, materials,
                MarketOrderDecisions.LocalMaterialOrder(world, actor, DecisionSource.Npc, observe: false));
        }
    }
}
