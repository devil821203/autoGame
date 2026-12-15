using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class DemoFrontierCommerceActions
{
    internal const string ProductionSource = "$frontier-production";
    internal const string ProductionReason = "FrontierCommodityProduced";
    internal const string ConsumptionReason = "FrontierCommodityConsumed";
    private const string PublishedEvent = "FrontierTradingPointPublished";

    internal static void EnableFresh(WorldState world, GameConfiguration configuration)
    {
        var topology = world.HexMap!.Regional!;
        var frontier = topology.Frontier!;
        var rules = configuration.Read<DemoFrontierCommerceRules>(DemoFrontierCommerceRules.ConfigurationPath);
        ValidateRules(world, rules);
        int size = frontier.Rules.ChunkSize;
        var points = new List<DemoFrontierTradingPoint>();
        foreach (var region in topology.Regions)
        {
            var address = new HexCoord(region.Town.Q / size, topology.Rules.Height / size);
            var descriptor = RegionalFrontierGeneration.DescribeChunk(topology, address.Q, address.R);
            if (descriptor?.Biome is not { } biome)
                throw new InvalidDataException("The logical external trade point has no frontier biome.");
            var point = new DemoFrontierTradingPoint(address, "frontier-trade:" + descriptor.Id, biome.Id);
            points.Add(point);
            world.Organizations.Add(new(point.AccountId, biome.Name + "商業點", RegionId: descriptor.HostingRegionId));
            string receipt = OpeningId(point);
            Credit(world, receipt, "$genesis", point.AccountId, "spirit-stone", rules.OpeningMoney, "Genesis");
            foreach (var stock in Industry(rules, point).Commodities)
                Credit(world, receipt, "$genesis", point.AccountId, stock.ItemId, stock.OpeningStock, "Genesis");
        }
        frontier.Commerce = new() { Rules = rules, Points = points.ToArray() };
    }

    internal static void RecordPublications(WorldState world)
    {
        if (world.HexMap?.Regional?.Frontier is not { Commerce: { } commerce } frontier) return;
        for (int i = 0; i < commerce.Points.Length; i++)
        {
            var point = commerce.Points[i];
            if (point.PublishedAtSequence is not null || !frontier.Published.ContainsKey(point.Address.ToString())) continue;
            commerce.Points[i] = point with { PublishedAtSequence = world.NextSequence };
            ActionExecutor.Emit(world, point.AccountId, PublishedEvent, point.Address.ToString());
        }
    }

    internal static void Advance(WorldState world)
    {
        if (world.HexMap?.Regional?.Frontier?.Commerce is not { } commerce) return;
        DemoFrontierCaravans.ResolveArrivals(world, commerce);
        long interval = Interval(world, commerce.Rules);
        long tick = world.Clock.Tick;
        long period = tick / interval;
        if (period <= commerce.LastPeriod || tick % interval != 0) return;
        foreach (var point in commerce.Points)
        {
            string id = PeriodId(point, period);
            var industry = Industry(commerce.Rules, point);
            if (point.PublishedAtSequence is null)
            {
                foreach (var commodity in industry.Commodities)
                {
                    long balance = Inventory.Balance(world, point.AccountId, commodity.ItemId);
                    long used = Math.Min(balance, commodity.Consumed);
                    long made = Math.Min(Math.Max(0, commodity.Capacity - (balance - used)), commodity.Produced);
                    Credit(world, id, point.AccountId, "consumed", commodity.ItemId, used, ConsumptionReason);
                    Credit(world, id, ProductionSource, point.AccountId, commodity.ItemId, made, ProductionReason);
                }
            }
            DemoFrontierCaravans.TryDispatch(world, commerce, point, industry, id);
        }
        commerce.LastPeriod = period;
    }

    internal static void Validate(WorldState world, Func<ILookup<string, LedgerEntry>> loadByAction)
    {
        if (world.HexMap?.Regional is not { Frontier.Commerce: { } commerce } topology) return;
        ValidateRules(world, commerce.Rules);
        if (commerce.Points is null || commerce.Points.Length != topology.Regions.Count || commerce.Points.Any(point => point is null) ||
            commerce.Points.Select(point => point.AccountId).Distinct(StringComparer.Ordinal).Count() != commerce.Points.Length ||
            commerce.LastPeriod < 0 || commerce.LastPeriod > world.Clock.Tick / Interval(world, commerce.Rules))
            throw new InvalidDataException("Invalid abstract trade point balances or period.");
        var entries = loadByAction();
        var publications = world.Events.Where(item => item.Kind == PublishedEvent).ToLookup(item => item.ActionId, StringComparer.Ordinal);
        if (publications.Any(group => !commerce.Points.Any(point => point.AccountId == group.Key)))
            throw new InvalidDataException("Frontier publication without a trading point.");
        int size = topology.Frontier!.Rules.ChunkSize;
        for (int i = 0; i < commerce.Points.Length; i++)
        {
            var point = commerce.Points[i];
            var host = topology.Regions[i];
            var descriptor = RegionalFrontierGeneration.DescribeChunk(topology, point.Address.Q, point.Address.R);
            var history = publications[point.AccountId].ToArray();
            if (point.Address != new HexCoord(host.Town.Q / size, topology.Rules.Height / size) ||
                descriptor is not { Biome: { } biome } || biome.Id != point.BiomeId || point.AccountId != "frontier-trade:" + descriptor.Id ||
                !world.Organizations.Any(owner => owner.Id == point.AccountId && owner.RegionId == descriptor.HostingRegionId && owner.LeaderId is null) ||
                (point.PublishedAtSequence is not null) != topology.Frontier.Published.ContainsKey(point.Address.ToString()) ||
                (point.PublishedAtSequence is { } at
                    ? history.Length != 1 || history[0].Sequence != at || history[0].Detail != point.Address.ToString()
                    : history.Length != 0))
                throw new InvalidDataException("Abstract trade point identity or publication is inconsistent.");
            var expected = Industry(commerce.Rules, point).Commodities
                .Where(stock => stock.OpeningStock > 0).Select(stock => (stock.ItemId, stock.OpeningStock))
                .Append((ItemId: "spirit-stone", OpeningStock: commerce.Rules.OpeningMoney)).ToArray();
            var actual = entries[OpeningId(point)].ToArray();
            if (actual.Length != expected.Length || expected.Any(stock => actual.Count(entry => entry.From == "$genesis" &&
                entry.To == point.AccountId && entry.Tick == 0 && entry.Reason == "Genesis" &&
                entry.ResourceId == stock.ItemId && entry.Quantity == stock.OpeningStock) != 1))
                throw new InvalidDataException("Abstract trade point opening assets do not match their rules.");
        }
        DemoFrontierCaravans.Validate(world, commerce, entries);
    }

    internal static void ValidatePosting(WorldState world, LedgerEntry entry, long priorStock,
        HashSet<(string Action, string Item, bool Production)> verified)
    {
        bool production = entry.From == ProductionSource;
        string owner = production ? entry.To : entry.From;
        if (world.HexMap?.Regional?.Frontier?.Commerce is not { } commerce ||
            commerce.Points.SingleOrDefault(point => point.AccountId == owner) is not { } point ||
            Industry(commerce.Rules, point).Commodities.SingleOrDefault(item => item.ItemId == entry.ResourceId) is not { } commodity ||
            !verified.Add((entry.ActionId, entry.ResourceId, production)) ||
            point.PublishedAtSequence is { } at && entry.Sequence >= at ||
            entry.Tick <= 0 || entry.Tick % Interval(world, commerce.Rules) != 0 ||
            entry.Tick / Interval(world, commerce.Rules) > commerce.LastPeriod ||
            entry.ActionId != PeriodId(point, entry.Tick / Interval(world, commerce.Rules)) ||
            (production ? entry.Reason != ProductionReason || entry.Quantity != Math.Min(commodity.Produced, Math.Max(0, commodity.Capacity - priorStock))
                : entry.Reason != ConsumptionReason || entry.To != "consumed" || entry.Quantity != Math.Min(commodity.Consumed, priorStock)))
            throw new InvalidDataException("Abstract trade point ledger posting exceeds its actual supply, capacity or rules.");
    }

    private static void ValidateRules(WorldState world, DemoFrontierCommerceRules rules)
    {
        if (rules is not { DaysPerPeriod: >= 1 and <= 120, OpeningMoney: > 0 and <= 1_000_000, Industries: { Length: > 0 } industries } ||
            world.HexMap?.Regional?.Frontier?.Rules.Biomes is not { } biomes || industries.Length != biomes.Length ||
            industries.Any(industry => industry is null || !biomes.Any(biome => biome.Id == industry.BiomeId) ||
                industry.Commodities is not { Length: > 0 } items || items.Any(stock => stock is null ||
                    stock.Capacity is <= 0 or > 1_000_000 || stock.OpeningStock < 0 || stock.OpeningStock > stock.Capacity ||
                    stock.Produced < 0 || stock.Produced > stock.Capacity || stock.Consumed < 0 || stock.Consumed > stock.Capacity ||
                    stock.Produced == 0 && stock.Consumed == 0 || !world.Items.Any(item => item.Id == stock.ItemId) ||
                    world.Currencies?.Any(currency => currency.ResourceId == stock.ItemId) == true) ||
                items.Select(stock => stock.ItemId).Distinct(StringComparer.Ordinal).Count() != items.Length) ||
            industries.Select(industry => industry.BiomeId).Distinct(StringComparer.Ordinal).Count() != industries.Length ||
            rules.Caravans is { } caravan && (caravan.MaximumCargo is < 1 or > 1_000 ||
                caravan.LocalReservePerResident is < 1 or > 100 || caravan.MinimumTravelDays is < 1 or > 30 ||
                caravan.ImportMarkupPercent is < 0 or > 100 || caravan.ExportDiscountPercent is < 0 or >= 100 ||
                caravan.ReturnRiskPercent is < 0 or > 100 || caravan.TransitLossPercent is < 0 or > 100))
            throw new InvalidDataException($"{DemoFrontierCommerceRules.ConfigurationPath}: invalid finite frontier industries.");
    }

    private static DemoFrontierIndustry Industry(DemoFrontierCommerceRules rules, DemoFrontierTradingPoint point) =>
        rules.Industries.Single(industry => industry.BiomeId == point.BiomeId);
    private static long Interval(WorldState world, DemoFrontierCommerceRules rules) =>
        (long)world.Time!.Rules.TicksPerDay * rules.DaysPerPeriod;
    private static string OpeningId(DemoFrontierTradingPoint point) => point.AccountId + ":opening";
    private static string PeriodId(DemoFrontierTradingPoint point, long period) => $"{point.AccountId}:period:{period}";

    private static void Credit(WorldState world, string action, string from, string to, string item, long amount, string reason)
    {
        if (amount > 0)
            world.Ledger.Add(new(world.NextSequence++, world.Clock.Tick, action, from, to, item, amount, reason));
    }
}
