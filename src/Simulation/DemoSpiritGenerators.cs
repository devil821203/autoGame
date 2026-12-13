using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class DemoSpiritGenerators
{
    internal const string Source = "$demo-spirit-generator";
    internal const string Reason = "GeneratedSpiritStones";

    internal static void Advance(WorldState world)
    {
        if (world.HexMap is not { DemoSpiritField: { } field, DemoSpiritGenerator: { } generators } map ||
            world.Time is not { } time || world.Clock.Tick <= 0 || world.Clock.Tick % time.Rules.TicksPerDay != 0 ||
            MarketOrders.SpiritStoneResource(world) is not { } resource)
            return;
        var rules = generators.Rules;
        long day = world.Clock.Tick / time.Rules.TicksPerDay;
        foreach (var building in map.Buildings.Where(item => item.DefinitionId == DemoSpiritGeneratorRules.BuildingId &&
                     item.Status == BuildingStatus.Complete).OrderBy(item => item.Id, StringComparer.Ordinal))
        {
            if (!map.Tiles.Any(tile => tile.Coord == building.Coord && tile.LocalOrganizationId == building.OrganizationId) ||
                generators.Receipts.Any(receipt => receipt.Tick == world.Clock.Tick && receipt.BuildingId == building.Id))
                continue;
            var before = SpiritualEnergy.ReadField(field, building.Coord, day);
            long reserve = Math.Min(before.Capacity, rules.MinimumReserve);
            long amount = Math.Min(rules.DailyEnergyLimit, Math.Max(0, before.Available - reserve)) / rules.EnergyPerStone;
            if (amount == 0 || !InventoryCapacity.CanReceive(world, building.OrganizationId, resource, amount)) continue;
            long remaining = DemoSpiritField.Withdraw(field, building.Coord, day, before, amount * rules.EnergyPerStone, reserve);
            var receipt = new SpiritGenerationReceipt(building.Id, building.OrganizationId, building.Coord, world.Clock.Tick,
                before.Available, remaining, amount);
            generators.Receipts.Add(receipt);
            world.Ledger.Add(new(world.NextSequence++, world.Clock.Tick, ActionId(receipt), Source,
                building.OrganizationId, resource, amount, Reason));
            ActionExecutor.Emit(world, ActionId(receipt), Reason, FormattableString.Invariant($"{building.Id}|{amount}|{remaining}"));
        }
    }

    internal static void Validate(WorldState world)
    {
        if (world.HexMap is not { DemoSpiritGenerator: { } generators } map) return;
        if (generators.Rules is null || generators.Receipts is null || map.DemoSpiritField is not { } field ||
            world.Time is not { Rules.TicksPerDay: > 0 } time || MarketOrders.SpiritStoneResource(world) is not { } resource ||
            map.BuildingDefinitions.Count(item => item.Id == DemoSpiritGeneratorRules.BuildingId) != 1)
            throw new InvalidDataException("Incomplete Demo spirit generator configuration");
        var rules = generators.Rules;
        rules.Validate();
        // The main ledger pass rejects any source rows when no receipt exists.
        if (generators.Receipts.Count == 0) return;
        var buildings = map.Buildings.Where(item => item.DefinitionId == DemoSpiritGeneratorRules.BuildingId)
            .ToDictionary(item => item.Id, StringComparer.Ordinal);
        var issues = world.Ledger.Where(entry => entry.From == Source).ToLookup(entry => entry.ActionId, StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var receipt in generators.Receipts)
        {
            if (receipt is null || !ids.Add(ActionId(receipt)) || !buildings.TryGetValue(receipt.BuildingId, out var building) ||
                receipt.OwnerId != building.OrganizationId || receipt.Cell != building.Coord || receipt.Tick <= 0 ||
                receipt.Tick < building.DueTick || receipt.Tick > world.Clock.Tick || receipt.Tick % time.Rules.TicksPerDay != 0 ||
                receipt.SpiritStones <= 0 ||
                receipt.SpiritStones > rules.DailyEnergyLimit / rules.EnergyPerStone)
                throw new InvalidDataException("Invalid spirit generation receipt");
            long capacity = SpiritualEnergy.ReadField(field, receipt.Cell, world.Clock.Tick / time.Rules.TicksPerDay).Capacity;
            long reserve = Math.Min(capacity, rules.MinimumReserve);
            if (receipt.Before > capacity || receipt.Remaining < reserve ||
                receipt.Before - receipt.Remaining != receipt.SpiritStones * rules.EnergyPerStone ||
                issues[ActionId(receipt)].Count() != 1 || !issues[ActionId(receipt)].Any(row => row.Tick == receipt.Tick &&
                    row.To == receipt.OwnerId && row.ResourceId == resource && row.Quantity == receipt.SpiritStones &&
                    row.Reason == Reason))
                throw new InvalidDataException("Spirit generation did not match the actual energy withdrawal and transfer");
        }
        if (issues.Any(group => !ids.Contains(group.Key)))
            throw new InvalidDataException("Unbacked spirit generation transfer");
    }

    private static string ActionId(SpiritGenerationReceipt receipt) =>
        FormattableString.Invariant($"spirit-generation:{receipt.BuildingId}:{receipt.Tick}");
}
