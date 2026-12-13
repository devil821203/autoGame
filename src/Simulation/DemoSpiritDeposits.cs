using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoSpiritDeposits
{
    private const string Prefix = "spirit-deposit:";

    internal static void EnableFresh(WorldState world, DemoSpiritDepositRules rules)
    {
        rules.Validate();
        var map = world.HexMap!;
        var field = map.DemoSpiritField!;
        var tiles = map.Tiles.ToDictionary(tile => tile.Coord);
        string resource = MarketOrders.SpiritStoneResource(world) ?? throw new InvalidDataException("Missing Demo spirit currency");
        var deposits = new DemoSpiritDepositsState { Rules = rules };
        foreach (var region in map.Regional!.Regions)
        {
            var selected = map.Tiles.Where(tile => tile.Mountain && !HexNavigation.IsWater(tile) && tile.PlaceId is null &&
                    RegionGeometry.At(map, tile.Coord)?.Id == region.Id)
                .Select(tile => (tile.Coord, Level: SpiritualEnergy.BaseLevel(tile.Coord, field.Veins)))
                .Where(tile => tile.Level >= rules.MinimumLevel)
                .SelectMany(mountain => mountain.Coord.Neighbors().Where(cell => tiles.TryGetValue(cell, out var access) &&
                        HexNavigation.Passable(access) && access.PlaceId is null && RegionGeometry.At(map, cell)?.Id == region.Id)
                    .Select(cell => (Coord: mountain.Coord, Access: cell, mountain.Level)))
                .OrderByDescending(tile => tile.Level).ThenBy(tile => tile.Coord.DistanceTo(region.Resource))
                .ThenBy(tile => tile.Coord.Q).ThenBy(tile => tile.Coord.R)
                .ThenBy(tile => tile.Access.Q).ThenBy(tile => tile.Access.R).FirstOrDefault();
            if (selected.Level == 0) continue;
            int grade = selected.Level - rules.MinimumLevel + 1;
            string id = Prefix + selected.Access;
            long stock = rules.Reserve(grade);
            deposits.Deposits.Add(new(id, selected.Access, selected.Coord, grade, stock));
            world.Organizations.Add(new(id, $"{region.Name}靈石礦", RegionId: region.Id));
            world.Ledger.Add(new(world.NextSequence++, 0, id, "$genesis", id, resource, stock, "Genesis"));
        }
        map.DemoSpiritDeposits = deposits;
    }

    public static SpiritDeposit? AtCurrentPosition(WorldState world, CharacterState actor)
    {
        if (world.HexMap is not { DemoSpiritDeposits: { } deposits } map) return null;
        var position = HexNavigation.Position(map, actor);
        return deposits.Deposits.SingleOrDefault(deposit => deposit.Cell == position);
    }

    internal static bool IsDepositAccount(string id) => id.StartsWith(Prefix, StringComparison.Ordinal);

    internal static SpiritDeposit? ForGather(WorldState world, ActionIntent intent) =>
        intent.Kind == ActionKind.Gather && IsDepositAccount(intent.TargetId) &&
        intent.ResourceId == MarketOrders.SpiritStoneResource(world)
            ? world.HexMap?.DemoSpiritDeposits?.Deposits.SingleOrDefault(deposit => deposit.Id == intent.TargetId)
            : null;

    internal static bool CanGather(WorldState world, CharacterState actor, ActionIntent intent) =>
        ForGather(world, intent) is { } deposit && world.HexMap is { } map &&
        HexNavigation.Position(map, actor) == deposit.Cell;

    internal static void Validate(WorldState world, IReadOnlyDictionary<HexCoord, HexTile> tiles)
    {
        if (world.HexMap is not { DemoSpiritDeposits: { } state } map)
        {
            if (world.Organizations.Any(owner => owner.Id.StartsWith(Prefix, StringComparison.Ordinal)))
                throw new InvalidDataException("Spirit deposit accounts without geology");
            return;
        }
        if (state.Rules is null || state.Deposits is null || map.DemoSpiritField is not { } field ||
            MarketOrders.SpiritStoneResource(world) is not { } resource)
            throw new InvalidDataException("Missing spirit deposit rules, veins or currency");
        state.Rules.Validate();
        var ledger = world.Ledger.Where(entry => entry.From.StartsWith(Prefix, StringComparison.Ordinal) ||
            entry.To.StartsWith(Prefix, StringComparison.Ordinal)).ToArray();
        var outflows = ledger.ToLookup(entry => entry.From, StringComparer.Ordinal);
        var inflows = ledger.ToLookup(entry => entry.To, StringComparer.Ordinal);
        var sourceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var deposit in state.Deposits)
        {
            if (deposit is null || !sourceIds.Add(deposit.Id) || deposit.Id != Prefix + deposit.Cell ||
                !tiles.TryGetValue(deposit.Cell, out var tile) || !HexNavigation.Passable(tile) ||
                !tiles.TryGetValue(deposit.Geology, out var mountain) || !mountain.Mountain || HexNavigation.IsWater(mountain) ||
                !deposit.Cell.IsAdjacentTo(deposit.Geology) ||
                RegionGeometry.At(map, deposit.Cell)?.Id != RegionGeometry.At(map, deposit.Geology)?.Id ||
                !world.Organizations.Any(owner => owner.Id == deposit.Id && owner.RegionId == RegionGeometry.At(map, deposit.Cell)?.Id))
                throw new InvalidDataException("Invalid spirit deposit location or account");
            int grade = SpiritualEnergy.BaseLevel(deposit.Geology, field.Veins) - state.Rules.MinimumLevel + 1;
            if (grade < 1 || deposit.Grade != grade || deposit.InitialStock != state.Rules.Reserve(grade))
                throw new InvalidDataException("Invalid geological reserve");
            var sources = inflows[deposit.Id];
            var withdrawals = outflows[deposit.Id];
            var reserved = withdrawals.ToLookup(row => row.ActionId, StringComparer.Ordinal);
            if (sources.Count(row => row.From == "$genesis" && row.ResourceId == resource && row.Tick == 0 &&
                    row.ActionId == deposit.Id && row.Quantity == deposit.InitialStock) != 1 ||
                withdrawals.Any(row => row.ResourceId != resource || row.Reason != "Reserved" || row.Quantity != 1 ||
                    row.To != ActionExecutor.Escrow(row.ActionId) || reserved[row.ActionId].Count() != 1) ||
                sources.Where(row => row.From != "$genesis").Any(row => row.ResourceId != resource || row.Quantity != 1 ||
                    row.From != ActionExecutor.Escrow(row.ActionId) || row.Reason is not ("GatherRefund" or "ProductionRefund") ||
                    !reserved[row.ActionId].Any(take => take.Tick <= row.Tick)) ||
                sources.Count(row => row.From == "$genesis") != 1 ||
                sources.Where(row => row.From != "$genesis").GroupBy(row => row.ActionId).Any(group => group.Count() != 1))
                throw new InvalidDataException("Invalid spirit deposit stock or refund");
        }
        if (world.Organizations.Any(owner => owner.Id.StartsWith(Prefix, StringComparison.Ordinal) && !sourceIds.Contains(owner.Id)))
            throw new InvalidDataException("Unexpected spirit deposit account");
    }
}
