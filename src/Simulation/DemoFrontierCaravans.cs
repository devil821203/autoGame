using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class DemoFrontierCaravans
{
    private const string Reserved = "FrontierCaravanReserved";
    private const string Delivered = "FrontierCaravanDelivered";
    private const string Refunded = "FrontierCaravanRefunded";
    private const string Lost = "FrontierCaravanCargoLost";

    internal static void ResolveArrivals(WorldState world, DemoFrontierCommerce commerce)
    {
        if (commerce.Rules.Caravans is not { } rules || commerce.Caravans is not { } caravanList) return;
        var map = world.HexMap!;
        for (int index = 0; index < caravanList.Count; index++)
        {
            var caravan = caravanList[index];
            if (caravan.Status != FrontierCaravanStatus.InTransit || caravan.ArrivalTick > world.Clock.Tick) continue;
            var town = world.Settlements.Single(item => item.Id == caravan.SettlementId);
            var anchor = map.Sites.Single(site => site.Id == town.SiteId).Anchor;
            var (seller, buyer) = Parties(caravan, town);
            FrontierCaravanReturnReason? failure = null;
            if (Route(map, caravan.MaterializedDepot ?? caravan.Border, anchor) <= 0)
                failure = FrontierCaravanReturnReason.RouteUnavailable;
            else if (Roll(map.Regional!.Seed, caravan.Id + ":route") < rules.ReturnRiskPercent)
                failure = FrontierCaravanReturnReason.TransitRisk;
            else if (!InventoryCapacity.CanReceive(world, buyer, caravan.ItemId, caravan.Quantity) ||
                !InventoryCapacity.CanReceive(world, seller, "spirit-stone", caravan.Money))
                failure = FrontierCaravanReturnReason.ReceivingCapacity;
            bool delivered = failure is null;
            string goodsRecipient = delivered ? buyer : seller;
            string cashRecipient = delivered ? seller : buyer;
            long lost = Loss(rules, caravan.Quantity, failure);
            long cargo = caravan.Quantity - lost;
            if (cargo > 0 && !InventoryCapacity.CanReceive(world, goodsRecipient, caravan.ItemId, cargo) ||
                !InventoryCapacity.CanReceive(world, cashRecipient, "spirit-stone", caravan.Money)) continue;
            string reason = delivered ? Delivered : Refunded;
            string escrow = Escrow(caravan.Id);
            if (cargo > 0) Move(world, caravan.Id, escrow, goodsRecipient, caravan.ItemId, cargo, reason);
            if (lost > 0) Move(world, caravan.Id, escrow, "consumed", caravan.ItemId, lost, Lost);
            Move(world, caravan.Id, escrow, cashRecipient, "spirit-stone", caravan.Money, reason);
            caravanList[index] = caravan with
            {
                ClosedTick = world.Clock.Tick, Status = delivered ? FrontierCaravanStatus.Arrived : FrontierCaravanStatus.Returned,
                ReturnReason = failure, CargoLost = lost
            };
            ActionExecutor.Emit(world, caravan.Id, reason, town.Id);
            EventDecisions.SettlementPlanningChanged(world, town);
        }
    }

    internal static void TryDispatch(WorldState world, DemoFrontierCommerce commerce, DemoFrontierTradingPoint point,
        DemoFrontierIndustry industry, string periodId)
    {
        if (commerce.Rules.Caravans is not { } rules ||
            commerce.Caravans?.Any(caravan => caravan.TradingPointId == point.AccountId && caravan.Status == FrontierCaravanStatus.InTransit) == true)
            return;
        var map = world.HexMap!;
        var region = map.Regional!.Regions.Single(region => region.Id == world.Organizations.Single(owner => owner.Id == point.AccountId).RegionId);
        var town = world.Settlements.Where(item => map.Sites.Any(site => site.Id == item.SiteId && site.Anchor == region.Town))
            .OrderBy(item => item.Id, StringComparer.Ordinal).FirstOrDefault();
        if (town is null) return;
        var candidates = new List<(string Item, bool Import, long Quantity, long Unit)>();
        int noDemand = 0, noStock = 0, noPrice = 0, noBudget = 0;
        foreach (var item in industry.Commodities)
        {
            long local = SettlementDailyEconomy.Available(world, town, town.OrganizationId, item.ItemId);
            long remote = Inventory.Balance(world, point.AccountId, item.ItemId);
            long target = (long)town.Population * rules.LocalReservePerResident;
            long localNeed = Math.Max(0, target - local);
            long localSurplus = Math.Max(0, local - target);
            long remoteSurplus = Math.Max(0, remote - item.Consumed);
            long remoteNeed = Math.Max(0, Math.Min(item.Capacity, item.Consumed * 2) - remote);
            Add(import: true, localNeed, remoteSurplus, town.OrganizationId);
            Add(import: false, remoteNeed, localSurplus, point.AccountId);

            void Add(bool import, long need, long available, string buyer)
            {
                if (need <= 0) { noDemand++; return; }
                if (available <= 0) { noStock++; return; }
                long price = UnitPrice(world, rules, item.ItemId, import);
                if (price <= 0) { noPrice++; return; }
                long budget = buyer == town.OrganizationId
                    ? SettlementDailyEconomy.Available(world, town, buyer, "spirit-stone")
                    : Inventory.Balance(world, buyer, "spirit-stone");
                long tradable = Math.Min(Math.Min(need, available), Math.Min(rules.MaximumCargo, budget / price));
                if (tradable > 0) candidates.Add((item.ItemId, import, tradable, price));
                else noBudget++;
            }
        }
        string id = periodId + ":caravan";
        if (candidates.Count == 0)
        {
            ActionExecutor.Emit(world, id, "FrontierCaravanNoFeasibleOrder",
                FormattableString.Invariant($"{town.Id}|{noDemand}|{noStock}|{noPrice}|{noBudget}"));
            return;
        }
        int size = map.Regional.Frontier!.Rules.ChunkSize;
        long firstColumn = (long)point.Address.Q * size;
        int lastRow = map.Regional.Rules.Height - 1;
        var borders = map.Tiles.Where(tile => tile.Coord.R == lastRow && tile.Coord.Q >= firstColumn &&
            tile.Coord.Q < firstColumn + size && HexNavigation.Passable(tile))
            .OrderBy(tile => tile.Coord.DistanceTo(region.Town)).ThenBy(tile => tile.Coord.Q).ToArray();
        HexCoord? depot = null;
        HexTile? border = null;
        long route = 0;
        foreach (var candidateBorder in borders)
        {
            if (point.PublishedAtSequence is not null)
            {
                depot = candidateBorder.Coord.Neighbors().Where(cell => cell.R == lastRow + 1 && cell.Q >= firstColumn &&
                        cell.Q < firstColumn + size && map.Tiles.Any(tile => tile.Coord == cell && HexNavigation.Passable(tile)))
                    .Select(cell => (HexCoord?)cell).OrderBy(cell => cell!.Value.Q).FirstOrDefault();
                if (depot is null) continue;
            }
            route = Route(map, depot ?? candidateBorder.Coord, region.Town);
            if (route > 0)
            {
                border = candidateBorder;
                break;
            }
        }
        if (border is null)
        {
            ActionExecutor.Emit(world, id, "FrontierCaravanNoRoute", town.Id);
            return;
        }
        var candidate = candidates[(int)((ulong)Roll(map.Regional.Seed, id + ":selection", range: uint.MaxValue) *
            (uint)candidates.Count / uint.MaxValue)];
        long ticksPerDay = world.Time!.Rules.TicksPerDay;
        long arrival = checked(world.Clock.Tick + Math.Max(rules.MinimumTravelDays, 1 + (route - 1) / ticksPerDay) * ticksPerDay);
        var caravan = new DemoFrontierCaravan(id, point.AccountId, town.Id, candidate.Import, candidate.Item, candidate.Quantity,
            checked(candidate.Quantity * candidate.Unit), world.Clock.Tick, arrival, border.Coord, route)
            { MaterializedDepot = depot };
        var (seller, buyer) = Parties(caravan, town);
        Move(world, id, seller, Escrow(id), caravan.ItemId, caravan.Quantity, Reserved);
        Move(world, id, buyer, Escrow(id), "spirit-stone", caravan.Money, Reserved);
        (commerce.Caravans ??= []).Add(caravan);
        ActionExecutor.Emit(world, id, "FrontierCaravanDeparted", town.Id);
    }

    private static uint Roll(ulong seed, string id, uint range = 100)
    {
        var data = Encoding.UTF8.GetBytes(FormattableString.Invariant($"{seed}:{id}"));
        uint bits = BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(data));
        return (uint)((ulong)bits * range >> 32);
    }

    private static long Route(HexMapState map, HexCoord border, HexCoord anchor)
        => HexNavigation.Path(map, border, anchor, out long ticks) is { Count: > 0 } ? ticks : 0;

    private static (string Seller, string Buyer) Parties(DemoFrontierCaravan caravan, SettlementState town)
        => caravan.Import ? (caravan.TradingPointId, town.OrganizationId) : (town.OrganizationId, caravan.TradingPointId);

    private static string Escrow(string id) => "$escrow:" + id;

    private static long Loss(DemoFrontierCaravanRules rules, long quantity, FrontierCaravanReturnReason? reason) =>
        reason == FrontierCaravanReturnReason.TransitRisk ? (quantity * rules.TransitLossPercent + 99) / 100 : 0;

    internal static bool OwnsReservation(WorldState world, string account, string item, long amount)
        => world.HexMap?.Regional?.Frontier?.Commerce?.Caravans?.Any(caravan =>
            caravan.Status == FrontierCaravanStatus.InTransit && Escrow(caravan.Id) == account &&
            (item == caravan.ItemId && amount == caravan.Quantity || item == "spirit-stone" && amount == caravan.Money)) == true;

    internal static void ValidateReservationEntries(WorldState world, LedgerEntry entry)
    {
        if (!entry.From.StartsWith("$escrow:frontier-trade:", StringComparison.Ordinal) &&
            !entry.To.StartsWith("$escrow:frontier-trade:", StringComparison.Ordinal)) return;
        string account = Escrow(entry.ActionId);
        if ((entry.From != account && entry.To != account) ||
            world.HexMap?.Regional?.Frontier?.Commerce?.Caravans?.Any(item => item.Id == entry.ActionId) != true)
            throw new InvalidDataException("Unbacked frontier caravan reservation.");
    }

    internal static void Validate(WorldState world, DemoFrontierCommerce commerce, ILookup<string, LedgerEntry> ledger)
    {
        if (commerce.Caravans is not { } caravans) return;
        if (commerce.Rules.Caravans is not { } rules || caravans.Any(item => item is null) ||
            caravans.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != caravans.Count ||
            caravans.Where(item => item.Status == FrontierCaravanStatus.InTransit).GroupBy(item => item.TradingPointId).Any(group => group.Count() > 1))
            throw new InvalidDataException("Invalid frontier caravan identity or rules.");
        int ticksPerDay = world.Time!.Rules.TicksPerDay;
        long interval = (long)ticksPerDay * commerce.Rules.DaysPerPeriod;
        var map = world.HexMap!;
        var topology = map.Regional!;
        int size = topology.Frontier!.Rules.ChunkSize;
        var events = world.Events.Where(item => item.Kind is "FrontierCaravanDeparted" or Delivered or Refunded)
            .ToLookup(item => item.ActionId, StringComparer.Ordinal);
        foreach (var caravan in caravans)
        {
            var point = commerce.Points.SingleOrDefault(item => item.AccountId == caravan.TradingPointId);
            var town = world.Settlements.SingleOrDefault(item => item.Id == caravan.SettlementId);
            var site = map.Sites.SingleOrDefault(item => item.Id == town?.SiteId);
            long unit = UnitPrice(world, rules, caravan.ItemId, caravan.Import);
            if (point is null || town is null || site is null || RegionGeometry.At(map, site.Anchor) is not { } host ||
                site.Anchor != host.Town || world.Organizations.Single(owner => owner.Id == point.AccountId).RegionId != host.Id ||
                caravan.Border.R != topology.Rules.Height - 1 ||
                HexChunkAddress.FromCell(caravan.Border, size, size).ChunkQ != point.Address.Q ||
                caravan.MaterializedDepot is { } depot && (point.PublishedAtSequence is null ||
                    !caravan.Border.IsAdjacentTo(depot) || depot.R != topology.Rules.Height ||
                    HexChunkAddress.FromCell(depot, size, size).ChunkQ != point.Address.Q ||
                    !map.Tiles.Any(tile => tile.Coord == depot && HexNavigation.Passable(tile))) ||
                !Enum.IsDefined(caravan.Status) || caravan.Quantity <= 0 || caravan.Quantity > rules.MaximumCargo ||
                (caravan.Status == FrontierCaravanStatus.Returned) != caravan.ReturnReason.HasValue ||
                caravan.CargoLost != Loss(rules, caravan.Quantity, caravan.ReturnReason) ||
                caravan.ReturnReason is { } failure && !Enum.IsDefined(failure) ||
                unit <= 0 || (Int128)unit * caravan.Quantity != caravan.Money ||
                caravan.RouteTicks <= 0 || caravan.DispatchTick <= 0 || caravan.DispatchTick > world.Clock.Tick ||
                caravan.DispatchTick % interval != 0 ||
                caravan.Id != $"{point.AccountId}:period:{caravan.DispatchTick / interval}:caravan" ||
                caravan.ArrivalTick <= caravan.DispatchTick ||
                caravan.ArrivalTick - caravan.DispatchTick != (Int128)Math.Max(rules.MinimumTravelDays,
                    1 + (caravan.RouteTicks - 1) / ticksPerDay) * ticksPerDay ||
                !commerce.Rules.Industries.Single(industry => industry.BiomeId == point.BiomeId).Commodities
                    .Any(item => item.ItemId == caravan.ItemId) ||
                (caravan.Status == FrontierCaravanStatus.InTransit ? caravan.ClosedTick is not null :
                    caravan.ClosedTick is not long closed || closed < caravan.ArrivalTick || closed > world.Clock.Tick ||
                    closed % ticksPerDay != 0))
                throw new InvalidDataException("Invalid frontier caravan terms or dates.");
            var (seller, buyer) = Parties(caravan, town);
            string reserved = Escrow(caravan.Id);
            var entries = ledger[caravan.Id].ToArray();
            var record = events[caravan.Id].ToArray();
            var initial = new[] { (seller, caravan.ItemId, caravan.Quantity), (buyer, "spirit-stone", caravan.Money) };
            long restoredCargo = caravan.Quantity - caravan.CargoLost;
            int clearingEntries = 1 + (restoredCargo > 0 ? 1 : 0) + (caravan.CargoLost > 0 ? 1 : 0);
            if (entries.Length != (caravan.ClosedTick.HasValue ? 2 + clearingEntries : 2) ||
                record.Length != (caravan.ClosedTick.HasValue ? 2 : 1) ||
                record.Count(item => item.Tick == caravan.DispatchTick && item.Kind == "FrontierCaravanDeparted" && item.Detail == town.Id) != 1 ||
                initial.Any(row => entries.Count(entry => entry.Reason == Reserved && entry.Tick == caravan.DispatchTick &&
                    (caravan.MaterializedDepot.HasValue
                        ? entry.Sequence > point.PublishedAtSequence
                        : point.PublishedAtSequence is null || entry.Sequence < point.PublishedAtSequence) &&
                    entry.From == row.Item1 && entry.To == reserved && entry.ResourceId == row.Item2 && entry.Quantity == row.Item3) != 1))
                throw new InvalidDataException("Caravan has no matching goods and money reservations.");
            if (caravan.ClosedTick is { } when)
            {
                bool delivered = caravan.Status == FrontierCaravanStatus.Arrived;
                bool rolledReturn = Roll(topology.Seed, caravan.Id + ":route") < rules.ReturnRiskPercent;
                bool invalidRisk = delivered && rolledReturn || caravan.ReturnReason == FrontierCaravanReturnReason.TransitRisk && !rolledReturn;
                string reason = delivered ? Delivered : Refunded;
                var settled = new[] { (delivered ? buyer : seller, caravan.ItemId, restoredCargo, reason),
                    (delivered ? seller : buyer, "spirit-stone", caravan.Money, reason),
                    ("consumed", caravan.ItemId, caravan.CargoLost, Lost) };
                if (record.Count(item => item.Tick == when && item.Kind == reason && item.Detail == town.Id) != 1 ||
                    invalidRisk ||
                    settled.Where(row => row.Item3 > 0).Any(row => entries.Count(entry => entry.Reason == row.Item4 && entry.Tick == when &&
                    entry.From == reserved && entry.To == row.Item1 && entry.ResourceId == row.Item2 && entry.Quantity == row.Item3) != 1))
                    throw new InvalidDataException("Caravan settlement does not match the original escrow.");
            }
        }
    }

    private static long UnitPrice(WorldState world, DemoFrontierCaravanRules rules, string item, bool import)
    {
        var local = world.SettlementRules?.Prices.SingleOrDefault(price => price.Item == item);
        long basis = (import ? local?.Sell : local?.Buy) ?? world.Time?.MarketOrders?.Settings.BasePrices.GetValueOrDefault(item) ?? 0;
        if (basis <= 0) return 0;
        int split = import ? 100 + rules.ImportMarkupPercent : 100 - rules.ExportDiscountPercent;
        return Math.Max(1, (long)Int128.Min(long.MaxValue, (Int128)basis * split / 100));
    }

    private static void Move(WorldState world, string action, string from, string to, string item, long amount, string reason) =>
        world.Ledger.Add(new(world.NextSequence++, world.Clock.Tick, action, from, to, item, amount, reason));
}
