using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class SettlementMaintenance
{
    private const string Material = "BuildingMaintenanceMaterial";
    private const string Pay = "BuildingMaintenanceWage";

    internal static bool IsUsable(WorldState world, SettlementBuilding building) =>
        world.SettlementDailyEconomy?.Maintenance is not { } rules ||
        (building.Condition ?? SettlementMaintenanceRules.FullCondition) >= rules.MinimumCondition;

    internal static void Advance(WorldState world, SettlementState settlement)
    {
        if (world.SettlementDailyEconomy?.Maintenance is not { } rules || world.Time is not { } time || world.Clock.Tick == 0 ||
            world.Clock.Tick % ((long)rules.IntervalDays * time.Rules.TicksPerDay) != 0)
            return;

        long tick = world.Clock.Tick;
        var completed = world.SettlementDays.Where(day => day.SettlementId == settlement.Id && day.Tick == tick).ToArray();
        var operating = completed.Select(day => day.BuildingId).ToHashSet(StringComparer.Ordinal);
        int workersAlreadyPaid = completed.Where(day => !day.Automatic).Sum(day => day.Employees - day.Laborers);
        int spareWorkers = Math.Max(0, settlement.WorkingPopulation - workersAlreadyPaid);
        int usedShifts = 0;
        for (int index = 0; index < settlement.Buildings.Count; index++)
        {
            var building = settlement.Buildings[index];
            if (!world.SettlementRules!.Outputs.ContainsKey(building.Kind) || building.OreRemaining == 0) continue;
            bool worn = operating.Contains(building.Id);
            int before = building.Condition ?? SettlementMaintenanceRules.FullCondition;
            int condition = Math.Max(0, before - (worn ? rules.Wear : 0));
            if (condition == SettlementMaintenanceRules.FullCondition ||
                settlement.Maintenance?.Any(receipt => receipt.Tick == tick && receipt.BuildingId == building.Id) == true)
                continue;

            string owner = SettlementOperations.Owner(world, settlement, building);
            bool repaired = spareWorkers > 0 && SettlementDailyEconomy.Available(world, settlement, owner, "wood") >= rules.Wood &&
                SettlementDailyEconomy.Available(world, settlement, owner, "spirit-stone") >= rules.Wage;
            string id = Key(settlement.Id, building.Id, tick);
            if (repaired)
            {
                spareWorkers--;
                usedShifts++;
                condition = Math.Min(SettlementMaintenanceRules.FullCondition, condition + rules.Repair);
                world.Ledger.Add(new(world.NextSequence++, tick, id, owner, "consumed", "wood", rules.Wood, Material));
                world.Ledger.Add(new(world.NextSequence++, tick, id, owner, settlement.ResidentsAccountId, "spirit-stone", rules.Wage, Pay));
                EventDecisions.OrganizationChanged(world, owner);
            }
            if (!worn && !repaired) continue;
            settlement.Buildings[index] = building with { Condition = condition };
            (settlement.Maintenance ??= []).Add(new(building.Id, owner, tick, before, condition, worn, repaired, repaired ? usedShifts : null));
            ActionExecutor.Emit(world, id, repaired ? "BuildingMaintained" : "BuildingWorn", $"{building.Id}:{before}->{condition}");
        }
    }

    internal static void Validate(WorldState world)
    {
        if (world.SettlementDailyEconomy?.Maintenance is not { } rules)
        {
            if (world.Settlements.Any(site => site.Maintenance is not null || site.Buildings.Any(building => building.Condition is not null)))
                throw new InvalidDataException("Building condition requires maintenance rules");
            return;
        }
        rules.Validate();
        if (world.Time is null || world.SettlementRules is null) throw new InvalidDataException("Building maintenance requires settlement time");
        long interval = (long)rules.IntervalDays * world.Time.Rules.TicksPerDay;
        var operating = world.SettlementDays.Where(day => day.Tick % interval == 0)
            .Select(day => (day.SettlementId, day.BuildingId, day.Tick)).ToHashSet();
        var payments = world.Ledger.Where(item => item.Reason is Material or Pay).ToLookup(item => item.ActionId, StringComparer.Ordinal);
        int accounted = 0;
        foreach (var site in world.Settlements)
        {
            var condition = new Dictionary<string, int>(StringComparer.Ordinal);
            var cycles = new HashSet<(string Building, long Tick)>();
            var shifts = new Dictionary<long, int>();
            foreach (var receipt in site.Maintenance ?? [])
            {
                var building = site.Buildings.SingleOrDefault(item => item.Id == receipt.BuildingId);
                if (receipt.Tick <= 0 || receipt.Tick > world.Clock.Tick || receipt.Tick % interval != 0 ||
                    !cycles.Add((receipt.BuildingId, receipt.Tick)) || building is null ||
                    !world.SettlementRules.Outputs.ContainsKey(building.Kind) || !world.Organizations.Any(owner => owner.Id == receipt.OwnerId) ||
                    receipt.Before != condition.GetValueOrDefault(receipt.BuildingId, SettlementMaintenanceRules.FullCondition) ||
                    !receipt.Worn && !receipt.Repaired || receipt.Worn != operating.Contains((site.Id, receipt.BuildingId, receipt.Tick)))
                    throw new InvalidDataException("Invalid building maintenance history");
                int expected = Math.Max(0, receipt.Before - (receipt.Worn ? rules.Wear : 0));
                var entries = payments[Key(site.Id, receipt.BuildingId, receipt.Tick)];
                if (receipt.Repaired)
                {
                    int shift = shifts.GetValueOrDefault(receipt.Tick) + 1;
                    if (receipt.WorkerShift != shift) throw new InvalidDataException("Duplicate or missing maintenance worker shift");
                    shifts[receipt.Tick] = shift;
                    expected = Math.Min(SettlementMaintenanceRules.FullCondition, expected + rules.Repair);
                    if (entries.Count() != 2 || !entries.Any(item => Matches(item, "consumed", "wood", rules.Wood, Material)) ||
                        !entries.Any(item => Matches(item, site.ResidentsAccountId, "spirit-stone", rules.Wage, Pay)))
                        throw new InvalidDataException("Maintenance did not pay real wood and wages");
                    accounted += 2;
                }
                else if (entries.Any() || receipt.WorkerShift is not null) throw new InvalidDataException("Unrepaired building has maintenance costs");
                if (receipt.After != expected) throw new InvalidDataException("Invalid building condition");
                condition[receipt.BuildingId] = expected;

                bool Matches(LedgerEntry item, string to, string resource, long quantity, string reason) =>
                    item.From == receipt.OwnerId && item.To == to && item.Tick == receipt.Tick &&
                    item.ResourceId == resource && item.Quantity == quantity && item.Reason == reason;
            }
            if (site.Buildings.Any(item => item.Condition != (condition.TryGetValue(item.Id, out int value) ? value : null)))
                throw new InvalidDataException("Building condition did not match its maintenance history");
        }
        if (accounted != payments.Sum(entries => entries.Count()))
            throw new InvalidDataException("Unbacked maintenance payment");
    }

    private static string Key(string settlement, string building, long tick) =>
        $"building-maintenance:{settlement.Length}:{settlement}:{building}:{tick}";
}
