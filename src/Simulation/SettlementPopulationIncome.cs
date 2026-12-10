using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class SettlementPopulationIncome
{
    internal const string RulesPath = "settlements/playable-demo-population-income.json";
    internal const string Source = "$population-income";

    private static long Interval(WorldState world, PopulationIncomeRules rules)
    {
        if (world.Time is null || rules.DaysPerPeriod <= 0 || rules.MoneyPerResident <= 0 ||
            rules.ControllerPercent is < 0 or > 100 || world.Time.Rules.TicksPerDay <= 0)
            throw new InvalidDataException("Invalid population income rules");
        return checked((long)world.Time.Rules.TicksPerDay * rules.DaysPerPeriod);
    }

    private static IEnumerable<(string Owner,long Amount)> Payments(SettlementState settlement,
        PopulationIncomeRules rules, PopulationIncomeReceipt receipt)
    {
        long total = checked((long)receipt.Population * rules.MoneyPerResident);
        long share = receipt.ControllerId is null ? 0 : (long)((decimal)total * rules.ControllerPercent / 100);
        if (total > share) yield return (settlement.OrganizationId,total-share);
        if (share > 0) yield return (receipt.ControllerId!,share);
    }

    private static string ActionId(SettlementState settlement,long period) => $"population-income:{settlement.Id}:{period}";

    internal static void Advance(WorldState world, SettlementState settlement)
    {
        if (world.SettlementDailyEconomy?.Income is not { } rules) return;
        long interval = Interval(world,rules), tick = world.Clock.Tick;
        if (tick <= 0 || tick % interval != 0) return;
        long period = tick / interval;
        var history = settlement.PopulationIncome ?? throw new InvalidDataException("Missing population income history");
        if (history.Count == period) return;
        if (history.Count != period-1) throw new InvalidDataException("Missing prior population income period");
        var site = world.HexMap!.Sites.Single(s => s.Id == settlement.SiteId);
        string? controller = world.HexMap.Tiles.Single(t => t.Coord == site.Anchor).LocalOrganizationId;
        var receipt = new PopulationIncomeReceipt(period,tick,settlement.Population,
            controller == settlement.OrganizationId ? null : controller);
        foreach (var (owner,amount) in Payments(settlement,rules,receipt))
        {
            world.Ledger.Add(new(world.NextSequence++,tick,ActionId(settlement,period),Source,owner,"spirit-stone",amount,"PopulationIncome"));
            EventDecisions.OrganizationChanged(world,owner);
        }
        history.Add(receipt);
    }

    internal static void Validate(WorldState world)
    {
        var rows = world.Ledger.Where(e => e.From == Source).GroupBy(e => e.ActionId).ToDictionary(g => g.Key,g => g.ToList());
        if (world.SettlementDailyEconomy?.Income is not { } rules)
        {
            if (rows.Count != 0 || world.Settlements.Any(s => s.PopulationIncome is not null))
                throw new InvalidDataException("Population income without rules");
            return;
        }
        long interval = Interval(world,rules);
        var growth = world.SettlementPopulationGrowth.ToLookup(p => (p.SettlementId,p.Tick));
        foreach (var settlement in world.Settlements)
        {
            var history = settlement.PopulationIncome;
            if (history is null || history.Count != settlement.LastPayrollTick / interval)
                throw new InvalidDataException("Incomplete population income history");
            for (int i = 0; i < history.Count; i++)
            {
                var receipt = history[i];
                if (receipt.Period != i+1L || receipt.Tick != checked(receipt.Period * interval) || receipt.Population < 0 ||
                    receipt.ControllerId is { } owner && (owner == settlement.OrganizationId || !world.Organizations.Any(o => o.Id == owner)) ||
                    world.SettlementDailyEconomy.PopulationGrowth is not null && !growth[(settlement.Id,receipt.Tick)].Any(p => p.PopulationBefore == receipt.Population))
                    throw new InvalidDataException("Invalid population income receipt");
                rows.Remove(ActionId(settlement,receipt.Period),out var issued);
                var expected = Payments(settlement,rules,receipt).ToArray();
                if ((issued?.Count ?? 0) != expected.Length || expected.Any(p => !issued!.Any(e =>
                    e.To == p.Owner && e.Quantity == p.Amount && e.Tick == receipt.Tick && e.ResourceId == "spirit-stone" && e.Reason == "PopulationIncome")))
                    throw new InvalidDataException("Invalid population income payment");
            }
        }
        if (rows.Count != 0) throw new InvalidDataException("Unexpected population income payment");
    }
}
