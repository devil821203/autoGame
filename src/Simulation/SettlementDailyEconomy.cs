using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class SettlementDailyEconomy
{
    private static bool UsesResidentFunds(WorldState w) => w.SettlementOperationRules is null &&
        w.HexMap?.Regional?.Frontier is not null && w.Characters.Any(actor => actor.DemoRole is not null);

    public static long Reserved(WorldState w, SettlementState s, string item)
    {
        if (w.SettlementDailyEconomy is null) return 0;
        return Reserved(w, s.Level, item);
    }
    private static long Reserved(WorldState w, int level, string item)
    {
        var next = w.SettlementRules!.Levels.SingleOrDefault(l => l.Level == level + 1);
        return item switch { "wood" => next?.Wood ?? 0, "spirit-stone" => next?.Stones ?? 0, _ => 0 };
    }
    public static long Available(WorldState w, SettlementState s, string owner, string item) =>
        Math.Max(0, Inventory.Balance(w, owner, item) - (owner == s.OrganizationId ? Reserved(w, s, item) : 0));

    internal static void Advance(WorldState w, SettlementState s)
    {
        if (w.SettlementDailyEconomy is not { } rules) return;
        SettlementPopulationIncome.Advance(w,s);
        decimal foodCoverage = 0;
        foreach (var rule in rules.Consumption)
        {
            string id = $"settlement-consumption:{s.Id}:{w.Clock.Tick}:{rule.ResourceId}";
            if (w.SettlementConsumption.Any(r => r.Id == id)) continue;
            long before = Inventory.Balance(w, s.OrganizationId, rule.ResourceId);
            long reserve = Reserved(w, s, rule.ResourceId);
            long amount = Math.Min(checked(s.Population * rule.MaximumUnits), Math.Max(0, before - reserve));
            bool funded = UsesResidentFunds(w);
            if (funded) amount = Math.Min(amount, Inventory.Balance(w,s.ResidentsAccountId,"spirit-stone") / rule.MoneyPerUnit);
            long income = checked(amount * rule.MoneyPerUnit);
            if (rule.ResourceId == "food")
                foodCoverage = s.Population == 0 ? 1 : Math.Min(1, amount / ((decimal)s.Population * rule.UnitsPerResident));
            if (amount > 0)
            {
                w.Ledger.Add(new(w.NextSequence++, w.Clock.Tick, id, s.OrganizationId, "consumed", rule.ResourceId, amount, "SettlementDailyConsumption"));
                w.Ledger.Add(new(w.NextSequence++, w.Clock.Tick, id, funded ? s.ResidentsAccountId : "$settlement-residents", s.OrganizationId, "spirit-stone", income, "SettlementConsumptionIncome"));
                EventDecisions.OrganizationChanged(w,s.OrganizationId);
            }
            w.SettlementConsumption.Add(new(id, s.Id, w.Clock.Tick, s.Population, s.Level, rule.ResourceId, before, reserve, amount, income));
            ActionExecutor.Emit(w, id, "SettlementConsumptionCompleted", $"{s.Id}:{rule.ResourceId}={amount}:income={income}:reserved={reserve}");
        }
        SettlementPopulationGrowth.Advance(w,s);
        SettlementMaintenance.Advance(w, s);
        SettlementHappiness.Advance(w, s, foodCoverage);
        SettlementRankProgression.Advance(w, s);
    }

    internal static void Validate(WorldState w, Func<ILookup<string, LedgerEntry>> loadLedgerByAction,
        IEnumerable<LedgerEntry> ledgerInSequence)
    {
        SettlementMaintenance.Validate(w);
        SettlementHappiness.Validate(w);
        if (w.SettlementDailyEconomy is not { } rules)
        {
            if (w.SettlementConsumption.Count > 0) throw new InvalidDataException("Settlement consumption receipts without rules");
            return;
        }
        bool funded = UsesResidentFunds(w);
        rules.FarmWater?.Validate();
        if ((!funded && w.SettlementOperationRules?.FixedDailySettlement != true) || w.Time is null || rules.Consumption is null ||
            rules.Consumption.Count != 2 || rules.Consumption.Any(r => r is null || r.ResourceId is not ("food" or "wood") ||
                r.UnitsPerResident <= 0 || r.MaximumUnits < r.UnitsPerResident || r.MoneyPerUnit <= 0 || r.MaximumUnits > long.MaxValue / int.MaxValue ||
                r.MoneyPerUnit > long.MaxValue / (int.MaxValue * r.MaximumUnits)) ||
            rules.Consumption.Select(r => r.ResourceId).Distinct().Count() != 2)
            throw new InvalidDataException("settlements/daily-economy.json: invalid Consumption ResourceId/UnitsPerResident/MoneyPerUnit or fixed daily settlement unavailable");
        if (w.SettlementConsumption.Select(r => r.Id).Distinct().Count() != w.SettlementConsumption.Count ||
            w.SettlementConsumption.Select(r => (r.SettlementId, r.Tick, r.ResourceId)).Distinct().Count() != w.SettlementConsumption.Count)
            throw new InvalidDataException("Duplicate settlement daily consumption");
        var ledger = loadLedgerByAction();
        var receipts = w.SettlementConsumption.ToDictionary(r => r.Id);
        var budget = funded ? HistoricalBudgets(w, receipts, ledgerInSequence) : null;
        foreach (var r in w.SettlementConsumption)
        {
            var s = w.Settlements.SingleOrDefault(s => s.Id == r.SettlementId);
            var rule = rules.Consumption.SingleOrDefault(c => c.ResourceId == r.ResourceId);
            if (s is null || rule is null || r.Tick <= 0 || r.Tick > w.Clock.Tick || r.Tick % w.Time.Rules.TicksPerDay != 0 ||
                r.Population < 0 || r.SettlementLevel < w.SettlementRules!.InitialLevel ||
                r.SettlementLevel > SettlementRankProgression.HighestLevel(s) || r.StockBefore < 0 ||
                r.ReservedQuantity != Reserved(w, r.SettlementLevel, r.ResourceId) ||
                r.Quantity != Math.Min(Math.Min(checked(r.Population * rule.MaximumUnits), Math.Max(0, r.StockBefore - r.ReservedQuantity)),
                    budget is null ? long.MaxValue : budget.GetValueOrDefault(r.Id,-rule.MoneyPerUnit) / rule.MoneyPerUnit) ||
                r.Income != checked(r.Quantity * rule.MoneyPerUnit))
                throw new InvalidDataException("Invalid settlement daily consumption receipt");
            var entries = ledger[r.Id].ToList();
            if (r.Quantity == 0 ? entries.Count != 0 : entries.Count != 2 ||
                !entries.Any(e => e.Tick == r.Tick && e.From == s.OrganizationId && e.To == "consumed" && e.ResourceId == r.ResourceId && e.Quantity == r.Quantity && e.Reason == "SettlementDailyConsumption") ||
                !entries.Any(e => e.Tick == r.Tick && e.From == (funded ? s.ResidentsAccountId : "$settlement-residents") && e.To == s.OrganizationId && e.ResourceId == "spirit-stone" && e.Quantity == r.Income && e.Reason == "SettlementConsumptionIncome"))
                throw new InvalidDataException("Invalid settlement consumption payment backing");
        }
        var publicAccounts = w.Settlements.Select(s => s.OrganizationId).ToHashSet(StringComparer.Ordinal);
        var balances = new Dictionary<(string Owner, string Item), long>();
        foreach (var e in ledgerInSequence)
        {
            if (e.Reason == "SettlementDailyConsumption")
            {
                if (!receipts.TryGetValue(e.ActionId, out var receipt) || receipt.StockBefore != balances.GetValueOrDefault((e.From, e.ResourceId)))
                    throw new InvalidDataException("Settlement consumption stock history mismatch");
            }
            if (publicAccounts.Contains(e.From)) balances[(e.From, e.ResourceId)] = checked(balances.GetValueOrDefault((e.From, e.ResourceId)) - e.Quantity);
            if (publicAccounts.Contains(e.To)) balances[(e.To, e.ResourceId)] = checked(balances.GetValueOrDefault((e.To, e.ResourceId)) + e.Quantity);
        }
    }

    private static Dictionary<string,long> HistoricalBudgets(WorldState world,
        Dictionary<string,SettlementConsumptionReceipt> receipts, IEnumerable<LedgerEntry> ledgerInSequence)
    {
        var accounts = world.Settlements.ToDictionary(s => s.Id,s => s.ResidentsAccountId);
        var cash = accounts.Values.ToDictionary(id => id,_ => 0L);
        var result = new Dictionary<string,long>();
        using var rows = ledgerInSequence.Where(e => e.ResourceId == "spirit-stone" &&
            (cash.ContainsKey(e.From) || cash.ContainsKey(e.To))).GetEnumerator();
        bool more = rows.MoveNext();
        foreach (var completed in world.Events.Where(e => e.Kind == "SettlementConsumptionCompleted").OrderBy(e => e.Sequence))
        {
            if (!receipts.TryGetValue(completed.ActionId,out var receipt) || !accounts.TryGetValue(receipt.SettlementId,out var account))
                throw new InvalidDataException("Resident payment has no consumption receipt");
            while (more && rows.Current.Sequence < completed.Sequence)
            {
                var e = rows.Current;
                if (cash.ContainsKey(e.From)) cash[e.From] = checked(cash[e.From]-e.Quantity);
                if (cash.ContainsKey(e.To)) cash[e.To] = checked(cash[e.To]+e.Quantity);
                more = rows.MoveNext();
            }
            if (!result.TryAdd(receipt.Id,checked(cash[account]+receipt.Income)))
                throw new InvalidDataException("Duplicate resident payment history");
        }
        return result;
    }
}
