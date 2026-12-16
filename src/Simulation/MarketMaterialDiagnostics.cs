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

    public sealed record CommissionRejection(string Reason, int Quotes);
    public sealed record CommissionService(string Service, int ProspectiveClients, int ValidClients,
        CommissionRejection[] RejectedQuotes, int SettledServices, int RefundedServices, long MoneyReceived);
    public sealed record SmithCommissionDemand(string SmithId, string RegionId, int LocalResidents, CommissionService[] Services);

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

    public static SmithCommissionDemand[]? InspectSmithCommissions(WorldState world)
    {
        if (world.PaidServiceRules is not { } rules) return null;
        var nearbyClients = world.Characters.Where(actor => actor.Id != world.ControlledCharacterId &&
            actor.MonsterKind == MonsterKind.None && !actor.Hostile && actor.Health > 0)
            .ToLookup(actor => (actor.RegionId, actor.DemoLocationId, actor.HexPosition));
        var receipts = world.PaidServiceReceipts.ToLookup(receipt => (receipt.Contract.ProviderId, receipt.Contract.ServiceId));
        string[] services = rules.LaborFees.Keys.Where(service => PaidLifeServices.Matches(TestProfession.Smith, service))
            .OrderBy(service => service, StringComparer.Ordinal).ToArray();
        return world.Characters.Where(actor => actor.TestProfession == TestProfession.Smith && !actor.Hostile &&
                actor.Health > 0 && actor.Id != world.ControlledCharacterId)
            .OrderBy(actor => actor.Id, StringComparer.Ordinal).Select(smith =>
            {
                var clients = nearbyClients[(smith.RegionId, smith.DemoLocationId, smith.HexPosition)];
                var requests = clients.SelectMany(client => PaidLifeServices.Evaluate(world, client, DecisionSource.Npc, [smith]))
                    .Select(choice => (choice.Intent, Rejection: ActionValidator.Validate(world, choice.Intent)))
                    .ToLookup(entry => entry.Intent.ResourceId, StringComparer.Ordinal);
                var outcomes = services.Select(service =>
                {
                    var interested = requests[service];
                    var actual = receipts[(smith.Id, service)];
                    var rejected = interested.Where(entry => entry.Rejection is not null)
                        .GroupBy(entry => entry.Rejection!, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal)
                        .Select(group => new CommissionRejection(group.Key, group.Count())).ToArray();
                    return new CommissionService(service,
                        interested.Select(entry => entry.Intent.ActorId).Distinct(StringComparer.Ordinal).Count(),
                        interested.Where(entry => entry.Rejection is null).Select(entry => entry.Intent.ActorId)
                            .Distinct(StringComparer.Ordinal).Count(), rejected, actual.Count(receipt => receipt.Success),
                        actual.Count(receipt => !receipt.Success), actual.Where(receipt => receipt.Success).Sum(receipt => receipt.Contract.Fee));
                }).ToArray();
                return new SmithCommissionDemand(smith.Id, smith.RegionId, clients.Count(client => client.Id != smith.Id), outcomes);
            }).ToArray();
    }

    private static void Record(Dictionary<string, MoneyFlow> flows, LedgerEntry entry, bool credit)
    {
        var current = flows.GetValueOrDefault(entry.Reason) ?? new(entry.Reason, 0, 0, null, null);
        flows[entry.Reason] = credit
            ? current with { Credits = checked(current.Credits + entry.Quantity), LastCreditTick = Math.Max(current.LastCreditTick ?? entry.Tick, entry.Tick) }
            : current with { Debits = checked(current.Debits + entry.Quantity), LastDebitTick = Math.Max(current.LastDebitTick ?? entry.Tick, entry.Tick) };
    }
}
