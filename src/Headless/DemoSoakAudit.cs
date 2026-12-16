using System.Text.Json;
using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

namespace Cultivation.Headless;

public static class DemoSoakAudit
{
    public static string CreateCheckpointReport(string checkpointPath) => ReadCheckpointReport(checkpointPath).Report;

    private static (ulong Seed, long Day, long Seconds, string Report) ReadCheckpointReport(string checkpointPath) =>
        ReadCheckpointReport(checkpointPath, WorldStores.ForPath(checkpointPath).Load(checkpointPath));

    private static (ulong Seed, long Day, long Seconds, string Report) ReadCheckpointReport(string checkpointPath,
        WorldState world)
    {
        if (world.HexMap?.Regional is not { } regional || world.Time?.DiscreteEvents is not { } events)
            throw new InvalidDataException($"Missing Demo checkpoint metadata: {checkpointPath}");
        long dayLength = checked(DiscreteTime.SecondsPerStep(world) * world.Time.Rules.TicksPerDay);
        long seconds = events.WorldTime;
        if (seconds <= 0 || seconds % dayLength != 0)
            throw new InvalidDataException($"Checkpoint is not at a completed day boundary: {checkpointPath}");
        long day = seconds / dayLength;
        return (regional.Seed, day, seconds, DemoSoak.SerializeDailyReport(regional.Seed, day, seconds, world));
    }

    public static void CheckpointReport(string checkpointPath, string reportPath)
    {
        var (seed, day, seconds, json) = ReadCheckpointReport(checkpointPath);
        DemoSoak.VerifyDailyReport(reportPath, json);
        Console.WriteLine($"D11_CHECKPOINT_AUDIT_PASS seed={seed} day={day} world_seconds={seconds}");
    }

    public static string MilestoneSnapshot(string checkpointPath, string reportPath)
    {
        var world = WorldStores.ForPath(checkpointPath).Load(checkpointPath);
        var (seed, day, seconds, report) = ReadCheckpointReport(checkpointPath, world);
        DemoSoak.VerifyDailyReport(reportPath, report);
        return JsonSerializer.Serialize(new
        {
            Seed = seed, Day = day, WorldSeconds = seconds,
            CheckpointVerified = true,
            Ecology = JsonSerializer.Deserialize<JsonElement>(EcologySnapshot(world)),
            Market = JsonSerializer.Deserialize<JsonElement>(MarketSnapshot(world))
        });
    }

    public static (long Day, long WorldSeconds) VerifyResumeCheckpoint(string root, ulong expectedSeed)
    {
        string directory = Path.Combine(Path.GetFullPath(root), $"seed-{expectedSeed}");
        string checkpoint = Path.Combine(directory, "d11-current.sqlite");
        var (seed, day, seconds, json) = ReadCheckpointReport(checkpoint);
        if (seed != expectedSeed)
            throw new InvalidDataException($"Checkpoint seed {seed} does not match {expectedSeed}: {checkpoint}");

        string report = Path.Combine(directory, $"day-{day:D6}.json");
        if (!File.Exists(report))
            throw new FileNotFoundException($"Published report is missing for the day-{day} checkpoint: {report}", report);
        DemoSoak.VerifyDailyReport(report, json);
        return (day, seconds);
    }

    private sealed record ClosingPrice(string Venue, string Resource, int FirstTradeDay, int LastTradeDay,
        long FirstPrice, long LatestPrice, long MinimumClosingPrice, long MaximumClosingPrice, int TradingDays);
    private sealed record LegacyResourceFlow(string Item, Dictionary<string, long> Sources,
        Dictionary<string, long> Destinations);
    private sealed record PeriodStock(string Item, long Available, long Reserved, long Circulating,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        long InPrivateStorage = 0,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        long InPouches = 0);
    private sealed record DaySpan(int FirstDay, int LastDay);
    private sealed record PeriodResourceFlow(string Item, long OpeningCirculating, Dictionary<string, long> Issued,
        Dictionary<string, long> Consumed);
    private sealed record PeriodReport(string Period, int FirstDay, int LastDay, bool Complete, long Decisions,
        int DaysWithOrderFills, int DaysWithPositiveEcologyGroup, int ClosingResidents, int ClosingPopulation,
        PeriodStock[] ClosingResources, int WildlifeReportedDays, int DaysWithSmallGame,
        int? ClosingActiveDens, int? ClosingRankedWolves, int? MaximumWolfRank,
        int ClosingWorkers, int LongestDaysWithoutOrderFills, bool IncludesOpeningIssuance, PeriodResourceFlow[] ResourceFlows);

    private sealed class PeriodWindow(string period, int days)
    {
        private int firstDay = 1, tradingDays, ecologyDays;
        private int noTradeStreak, longestNoTradeStreak;
        private int wildlifeDays, smallGameDays;
        private int? maximumWolfRank;
        private long decisions;
        private IReadOnlyDictionary<string, DemoResourceAudit.ResourceTotals> openingResources =
            new Dictionary<string, DemoResourceAudit.ResourceTotals>(StringComparer.Ordinal);
        internal List<PeriodReport> Reports { get; } = [];

        internal void Append(int day, int lastDay, long evaluationDelta, bool traded, bool ecology, int residents,
            int population, int workers, IReadOnlyDictionary<string, DemoResourceAudit.ResourceTotals> resources, DemoDailyWildlife? wildlife)
        {
            decisions += evaluationDelta;
            if (traded) tradingDays++;
            noTradeStreak = traded ? 0 : noTradeStreak + 1;
            longestNoTradeStreak = Math.Max(longestNoTradeStreak, noTradeStreak);
            if (ecology) ecologyDays++;
            if (wildlife is not null)
            {
                wildlifeDays++;
                if (wildlife.SmallGame.Any(region => region.CellsWithGame > 0)) smallGameDays++;
                maximumWolfRank = Math.Max(maximumWolfRank ?? 0, wildlife.MaximumWolfRank);
            }
            bool complete = day % days == 0;
            if (!complete && day != lastDay) return;
            Reports.Add(new(period, firstDay, day, complete, decisions, tradingDays, ecologyDays, residents,
                population, resources.Values.Select(row => new PeriodStock(row.Item, row.Available, row.Reserved, row.Circulating,
                    row.InPrivateStorage, row.InPouches)).ToArray(),
                wildlifeDays, smallGameDays, wildlife?.ActiveDens, wildlife?.RankedWolves, maximumWolfRank,
                workers, longestNoTradeStreak, firstDay == 1, resources.Values.Select(ResourceFlow).ToArray()));
            openingResources = resources;
            firstDay = day + 1;
            decisions = 0;
            tradingDays = ecologyDays = 0;
            noTradeStreak = longestNoTradeStreak = 0;
            wildlifeDays = smallGameDays = 0;
            maximumWolfRank = null;
        }

        private PeriodResourceFlow ResourceFlow(DemoResourceAudit.ResourceTotals current)
        {
            var opening = openingResources.GetValueOrDefault(current.Item);
            return new(current.Item, opening?.Circulating ?? 0,
                Difference(current.Sources, opening?.Sources), Difference(current.Consumed, opening?.Consumed));
        }

        private static Dictionary<string, long> Difference(Dictionary<string, long> closing, Dictionary<string, long>? opening) =>
            closing.Select(entry => (entry.Key, Delta: entry.Value - (opening?.GetValueOrDefault(entry.Key) ?? 0)))
                .Where(entry => entry.Delta != 0).ToDictionary(entry => entry.Key, entry => entry.Delta, StringComparer.Ordinal);
    }

    private static DemoDailyWildlife? ReadWildlife(JsonElement row, string path)
    {
        if (!row.TryGetProperty("Wildlife", out var property)) return null;
        var wildlife = property.Deserialize<DemoDailyWildlife>();
        if (wildlife is not { SmallGame: { } game, ActiveDens: >= 0, RankedWolves: >= 0, MaximumWolfRank: >= 0 and <= 30 } ||
            (wildlife.RankedWolves == 0) != (wildlife.MaximumWolfRank == 0) ||
            game.Any(region => region is null || region.HuntingCells <= 0 || region.CellsWithGame < 0 ||
                region.CellsWithGame > region.HuntingCells || region.CellsBelowCapacity < 0 || region.CellsBelowCapacity > region.HuntingCells ||
                region.VisitedHuntingCells < 0 || region.VisitedHuntingCells > region.HuntingCells ||
                region.RecoveredHuntingCells < 0 || region.RecoveredHuntingCells > region.VisitedHuntingCells) ||
            game.Select(region => region.RegionId).Distinct(StringComparer.Ordinal).Count() != game.Length)
            throw new InvalidDataException($"Invalid daily wildlife summary: {path}");
        return wildlife;
    }

    private static SortedDictionary<string, LegacyResourceFlow> ReadLegacyFlows(JsonElement row,
        IReadOnlyDictionary<string, LegacyResourceFlow> previous, string path)
    {
        var flows = new SortedDictionary<string, LegacyResourceFlow>(StringComparer.Ordinal);
        foreach (var flow in row.GetProperty("Resources").Deserialize<LegacyResourceFlow[]>() ??
            throw new InvalidDataException($"Missing legacy resource flows: {path}"))
        {
            if (string.IsNullOrWhiteSpace(flow.Item) || flow.Sources is null || flow.Destinations is null ||
                flow.Sources.Values.Any(value => value < 0) || flow.Destinations.Values.Any(value => value < 0) ||
                !flows.TryAdd(flow.Item, flow))
                throw new InvalidDataException($"Invalid legacy resource flows: {path}");
        }
        foreach (var (item, older) in previous)
        {
            if (!flows.TryGetValue(item, out var newer) ||
                older.Sources.Any(pair => pair.Value > newer.Sources.GetValueOrDefault(pair.Key)) ||
                older.Destinations.Any(pair => pair.Value > newer.Destinations.GetValueOrDefault(pair.Key)))
                throw new InvalidDataException($"Legacy resource flow decreased for {item}: {path}");
        }
        return flows;
    }

    public static void EcologySnapshot(string path) =>
        Console.WriteLine(EcologySnapshot(WorldStores.ForPath(path).Load(path)));

    private static string EcologySnapshot(WorldState world)
    {
        var map = world.HexMap ?? throw new InvalidDataException("Missing hex map");
        var ecology = map.Ecology ?? throw new InvalidDataException("Missing ecology snapshot");
        var denNodes = (map.NodeHistory ?? []).Where(node => node.Kind == HexWorldNodeKind.MonsterDen).ToArray();
        var linkedActors = map.EcologyCombatants ?? [];
        long? habitatDay = world.Time is { Rules.TicksPerDay: > 0 } time
            ? world.Clock.Tick / time.Rules.TicksPerDay
            : null;
        var wolfRules = map.DemoWildlifeDanger?.HuntEncounter?.SpiritWolf;
        var settlements = world.Events.Where(entry => entry.Kind is "EcologyCombatSettled" or "MonsterDenClosed").ToArray();
        var battles = world.Combats.Where(battle => linkedActors.ContainsKey(battle.DefenderId) ||
            linkedActors.ContainsKey(battle.InitiatorId));
        var danger = map.DemoWildlifeDanger is null || world.Time is null ? null : DemoWildlifeDanger.SurveyLand(world)
            .Select(row => (Region: RegionGeometry.At(map, row.Tile.Coord)?.Id, row.Danger))
            .GroupBy(tile => tile.Region).OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new
            {
                RegionId = group.Key,
                LandCells = group.Count(),
                Minimum = group.Min(tile => tile.Danger),
                Maximum = group.Max(tile => tile.Danger),
                Mean = group.Average(tile => tile.Danger)
            }).ToArray();
        return JsonSerializer.Serialize(new
        {
            Seed = map.Regional?.Seed, WorldSeconds = world.Time?.DiscreteEvents?.WorldTime,
            ecology.Populations, Dens = denNodes, Danger = danger,
            SmallGame = DemoWildHuntingActions.SummarizeForAudit(world),
            Combatants = world.Characters.Where(actor => linkedActors.ContainsKey(actor.Id))
                .Select(actor =>
                {
                    int? baseLevel = null;
                    int? effectiveLevel = null;
                    if (actor.HexPosition is { } cell && map.DemoSpiritField is { } field && habitatDay is { } day)
                    {
                        baseLevel = SpiritualEnergy.BaseLevel(cell, field.Veins);
                        effectiveLevel = SpiritualEnergy.ReadField(field, cell, day).EffectiveLevel;
                    }
                    return new
                    {
                        actor.Id, actor.Health, Population = linkedActors[actor.Id],
                        WolfRank = actor.DemoWolfRank, WolfGrowthDay = actor.DemoWolfGrowthDay,
                        HabitatCell = actor.HexPosition, HabitatBaseSpirit = baseLevel, HabitatEffectiveSpirit = effectiveLevel
                    };
                }),
            WolfGrowthRules = wolfRules is null ? null : new { wolfRules.GrowthIntervalDays, wolfRules.MaximumRank },
            WolfMaturations = world.Events.Where(item => item.Kind == "SpiritWolfMatured")
                .Select(item => new { WolfId = item.ActionId, item.Tick, item.Detail }),
            Battles = battles, Settlements = settlements
        });
    }
    public static void MarketSnapshot(string path) =>
        Console.WriteLine(MarketSnapshot(WorldStores.ForPath(path).Load(path)));

    private static string MarketSnapshot(WorldState world)
    {
        var book = world.Time?.MarketOrders ?? throw new InvalidDataException("Missing order book");
        Inventory.BeginFrame(world);
        var orders = book.Orders.Values.GroupBy(order => (order.VenueId, order.ResourceId, order.Side, order.Phase))
            .OrderBy(group => group.Key.VenueId, StringComparer.Ordinal)
            .ThenBy(group => group.Key.ResourceId, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Side).ThenBy(group => group.Key.Phase)
            .Select(group => new { group.Key.VenueId, group.Key.ResourceId, Side = group.Key.Side.ToString(),
                Phase = group.Key.Phase.ToString(), Orders = group.Count(), Quantity = group.Sum(o => o.Quantity),
                LastCreatedSeconds = group.Max(o => o.CreatedAt) });
        const string money = "spirit-stone";
        string? spiritStone = MarketOrders.SpiritStoneResource(world);
        var specialists = MarketMaterialDiagnostics.Inspect(world, includeControlled: true).ToArray();
        var purchasesByOwner = book.Orders.Values.Where(order => order.Side == MarketOrderSide.Buy)
            .ToLookup(order => order.OwnerId, StringComparer.Ordinal);
        var providers = specialists.Where(specialist => specialist.Profession is nameof(TestProfession.Physician) or nameof(TestProfession.Pharmacist))
            .Select(c => new
            {
                Id = c.ActorId, c.RegionId, DemoLocationId = c.Location, c.Profession,
                c.Health, c.SeverelyInjured, Money = c.SpendableMoney,
                Herbs = Inventory.Balance(world, c.ActorId, "herb"), Ointment = Inventory.Balance(world, c.ActorId, "ointment"),
                CashHeldForOrders = purchasesByOwner[c.ActorId].Sum(order => order.EscrowRemaining),
                CashPaidOnOrders = purchasesByOwner[c.ActorId].Sum(order => order.Consumed),
                CashFlow = c.MoneyFlows.Select(flow => new { flow.Reason, Received = flow.Credits, Paid = flow.Debits })
            });
        long now = world.Time!.DiscreteEvents!.WorldTime;
        var activeOrders = book.Orders.Values.Where(order => order.Phase == MarketOrderPhase.Open &&
            order.ExpiresAt > now).ToLookup(order => (order.VenueId, order.ResourceId));
        long secondsPerDay = checked(DiscreteTime.SecondsPerStep(world) * world.Time.Rules.TicksPerDay);
        var completed = book.Fills.GroupBy(fill => (fill.VenueId, fill.ResourceId))
            .OrderBy(group => group.Key.VenueId, StringComparer.Ordinal)
            .ThenBy(group => group.Key.ResourceId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => new
            {
                group.Key.VenueId,
                group.Key.ResourceId,
                Fills = group.Count(),
                Units = group.Sum(fill => fill.Quantity),
                PaidMoney = group.Sum(fill => checked(fill.Quantity * fill.UnitPrice)),
                ActiveDays = group.Select(fill => (fill.AtSeconds - 1) / secondsPerDay).Distinct().Count(),
                FirstFillAtSeconds = group.Min(fill => fill.AtSeconds),
                LastFillAtSeconds = group.Max(fill => fill.AtSeconds)
            });
        var baseGoods = book.Settings.BasePrices.Keys
            .Where(item => item is not ("spirit-stone" or "contribution" or "pill")).ToArray();
        var marketCoverage = book.Settings.Rules.Venues.OrderBy(venue => venue.Id, StringComparer.Ordinal)
            .SelectMany(venue =>
            {
                var residents = world.Characters.Where(actor => actor.RegionId == venue.RegionId && actor.Health > 0 && !actor.Hostile)
                    .Select(actor => (actor.Id, AtVenue: MarketOrders.IsAtVenue(world, actor, venue),
                        Cash: Inventory.Balance(world, actor.Id, money),
                        IsNpcResident: actor.Id != world.ControlledCharacterId && actor.MonsterKind == MonsterKind.None)).ToArray();
                var goods = baseGoods.Concat(activeOrders.Select(group => group.Key).Concat(completed.Keys)
                    .Where(key => key.VenueId == venue.Id).Select(key => key.ResourceId))
                    .Distinct(StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal);
                return goods.Select(item =>
                {
                    var open = activeOrders[(venue.Id, item)];
                    var bids = open.Where(order => order.Side == MarketOrderSide.Buy).ToArray();
                    var asks = open.Where(order => order.Side == MarketOrderSide.Sell).ToArray();
                    long? bestBid = bids.Select(order => (long?)order.LimitPrice).Max();
                    long? bestAsk = asks.Select(order => (long?)order.LimitPrice).Min();
                    decimal referencePrice = MarketOrders.Reference(world, venue.Id, item);
                    decimal budgetPrice = bestAsk is long ask ? ask : decimal.Ceiling(referencePrice);
                    return new
                    {
                        VenueId = venue.Id, ResourceId = item,
                        OpenBuyUnits = bids.Sum(order => order.Remaining),
                        OpenSellUnits = asks.Sum(order => order.Remaining),
                        OpenBuyEscrowMoney = bids.Sum(order => (decimal)order.EscrowRemaining),
                        OpenSellEscrowUnits = asks.Sum(order => (decimal)order.EscrowRemaining),
                        ResidentStockAtVenue = residents.Where(actor => actor.AtVenue)
                            .Sum(actor => Inventory.Balance(world, actor.Id, item)),
                        ResidentStockAway = residents.Where(actor => !actor.AtVenue)
                            .Sum(actor => Inventory.Balance(world, actor.Id, item)),
                        BestBid = bestBid, BestAsk = bestAsk, ReferencePrice = referencePrice,
                        ResidentsAtVenue = residents.Count(actor => actor.AtVenue),
                        ResidentsAtVenueWithCashAtBudgetPrice = budgetPrice > 0
                            ? residents.Count(actor => actor.AtVenue && actor.Cash >= budgetPrice) : (int?)null,
                        NpcStockAtVenue = residents.Where(actor => actor.IsNpcResident && actor.AtVenue)
                            .Sum(actor => Inventory.Balance(world, actor.Id, item)),
                        NpcStockAway = residents.Where(actor => actor.IsNpcResident && !actor.AtVenue)
                            .Sum(actor => Inventory.Balance(world, actor.Id, item)),
                        NpcResidentsAtVenue = residents.Count(actor => actor.IsNpcResident && actor.AtVenue),
                        NpcResidentsAtVenueWithCashAtBudgetPrice = budgetPrice > 0
                            ? residents.Count(actor => actor.IsNpcResident && actor.AtVenue && actor.Cash >= budgetPrice) : (int?)null,
                        BudgetPrice = budgetPrice > 0 ? budgetPrice : (decimal?)null,
                        LastFillAtSeconds = completed.GetValueOrDefault((venue.Id, item))?.LastFillAtSeconds
                    };
                });
            }).ToArray();
        var stockByMarket = marketCoverage.Where(group => group.OpenBuyUnits > 0 || group.OpenSellUnits > 0)
            .Select(group => new
            {
                group.VenueId, group.ResourceId, group.OpenBuyUnits, group.OpenSellUnits,
                group.ResidentStockAtVenue, group.ResidentStockAway
            });
        var activeBids = marketCoverage.Where(group => group.OpenBuyUnits > 0).Select(group =>
        {
            var venue = book.Settings.Rules.Venues.Single(item => item.Id == group.VenueId);
            return new
            {
                group.VenueId, group.ResourceId, group.ReferencePrice,
                Bids = activeOrders[(group.VenueId, group.ResourceId)].Where(order => order.Side == MarketOrderSide.Buy)
                    .OrderBy(order => order.Sequence)
                    .Select(order => new { order.ActorId, order.OwnerId, order.Remaining, order.LimitPrice,
                        order.EscrowRemaining, order.CreatedAt, order.ExpiresAt }),
                Holders = world.Characters.Where(actor => actor.RegionId == venue.RegionId && actor.Health > 0 &&
                        !actor.Hostile && actor.MonsterKind == MonsterKind.None)
                    .Select(actor => (Actor: actor, Stock: Inventory.Balance(world, actor.Id, group.ResourceId)))
                    .Where(person => person.Stock > 0)
                    .OrderBy(person => person.Actor.Id, StringComparer.Ordinal)
                    .Select(person => new
                    {
                        person.Actor.Id, person.Stock, Profession = person.Actor.TestProfession.ToString(),
                        AtVenue = MarketOrders.IsAtVenue(world, person.Actor, venue),
                        Money = Inventory.Balance(world, person.Actor.Id, money), person.Actor.DesiredStones,
                        Locked = EquipmentProtection.IsProtected(person.Actor, group.ResourceId),
                        InventoryGoal = InventoryGoal.MinimumHeld(person.Actor, group.ResourceId)
                    })
            };
        });
        var topology = world.HexMap?.Regional;
        var herbSources = topology?.Regions.Select(region =>
        {
            var facility = region.Id == topology.Regions[0].Id ? world.SectFacilities : null;
            var owner = facility is null ? null : world.Organizations.FirstOrDefault(org => org.Id == facility.OrganizationId);
            var leader = owner?.LeaderId is { } id ? world.Characters.FirstOrDefault(actor => actor.Id == id) : null;
            var venue = book.Settings.Rules.Venues.FirstOrDefault(item => item.Id == region.MarketOwner);
            var sales = owner is null ? [] : book.Orders.Values.Where(order => order.OwnerId == owner.Id &&
                order.VenueId == region.MarketOwner && order.ResourceId == "herb" && order.Side == MarketOrderSide.Sell).ToArray();
            string? arrival = leader is null ? null : $"{leader.Id}:{region.Town}";
            var lastArrival = arrival is null ? null : world.Events.LastOrDefault(item => item.Kind == "HexArrived" && item.Detail == arrival);
            return new
            {
                RegionId = region.Id,
                region.ResourceOwner,
                Cell = region.Resource.ToString(),
                SourceHerbs = Inventory.Balance(world, region.ResourceOwner, "herb"),
                SectFacility = facility is null ? null : new
                {
                    facility.OrganizationId,
                    TreasuryHerbs = Inventory.Balance(world, facility.OrganizationId, "herb"),
                    facility.ReservedHerbs,
                    Leader = leader is null ? null : new
                    {
                        leader.Id, leader.RegionId, leader.DemoLocationId, Position = leader.HexPosition?.ToString(),
                        IsPlayer = leader.Id == world.ControlledCharacterId,
                        AtVenue = venue is not null && MarketOrders.IsAtVenue(world, leader, venue),
                        LastVenueArrivalTick = lastArrival?.Tick,
                        LastHerbQuoteSeconds = book.Knowledge.GetValueOrDefault(leader.Id)
                            ?.GetValueOrDefault(region.MarketOwner + ":herb")?.ObservedAt
                    },
                    OwnSellOrders = sales.Length,
                    LastSellOrderSeconds = sales.Select(order => (long?)order.CreatedAt).Max()
                }
            };
        }).ToArray();
        var hunting = world.HexMap?.DemoWildHunting;
        var frontierTrade = world.HexMap?.Regional?.Frontier?.Commerce;
        var frontierBlocked = world.Events.Where(item => item.Kind is "FrontierCaravanNoFeasibleOrder" or "FrontierCaravanNoRoute")
            .Select(item =>
            {
                var fields = item.Detail.Split('|');
                bool hasDetails = item.Kind == "FrontierCaravanNoFeasibleOrder" && fields.Length == 5;
                int? Count(int index) => hasDetails && int.TryParse(fields[index], out int count) && count >= 0 ? count : null;
                return new
                {
                    SettlementId = fields[0], item.Kind, NoDemand = Count(1), NoStock = Count(2),
                    NoPrice = Count(3), NoBudget = Count(4)
                };
            }).GroupBy(item => item.SettlementId, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new
            {
                SettlementId = group.Key, NoRoute = group.Count(item => item.Kind == "FrontierCaravanNoRoute"),
                NoOrder = group.Count(item => item.Kind == "FrontierCaravanNoFeasibleOrder"),
                HistoricalNoOrderWithoutBreakdown = group.Count(item => item.Kind == "FrontierCaravanNoFeasibleOrder" && item.NoDemand is null),
                DirectionalCandidatesWithoutDemand = group.Sum(item => item.NoDemand),
                DirectionalCandidatesWithoutStock = group.Sum(item => item.NoStock),
                DirectionalCandidatesWithoutPrice = group.Sum(item => item.NoPrice),
                DirectionalCandidatesWithoutBudget = group.Sum(item => item.NoBudget)
            }).ToArray();
        var hideSupply = hunting?.Hunts.Where(hunt => hunt.ActionId.StartsWith("hide-hunt:", StringComparison.Ordinal))
            .GroupBy(hunt => hunt.Site).OrderBy(group => group.Key.Q).ThenBy(group => group.Key.R)
            .Select(group =>
            {
                var last = group.Last();
                return new
                {
                    Site = group.Key.ToString(),
                    RegionId = RegionGeometry.At(world.HexMap!, group.Key)?.Id,
                    Attempts = group.Count(),
                    Catches = group.Count(hunt => hunt.Caught),
                    HideUnits = group.Sum(hunt => (long)hunt.HideQuantity),
                    LastAttemptTick = last.Tick,
                    RemainingAfterLastAttempt = last.After,
                    HabitatCapacityAtLastAttempt = last.Capacity
                };
            }).ToArray();
        return JsonSerializer.Serialize(new
        {
            Seed = world.HexMap?.Regional?.Seed, WorldSeconds = now,
            TradeCurrency = new { ResourceId = money, Name = world.Items.Single(item => item.Id == money).Name },
            SpiritStoneCurrency = spiritStone is null ? null : new
            {
                ResourceId = spiritStone, Name = world.Items.Single(item => item.Id == spiritStone).Name
            },
            Orders = orders, Providers = providers, StockByMarket = stockByMarket, MarketCoverage = marketCoverage,
            SmithCommissionDemand = MarketMaterialDiagnostics.InspectSmithCommissions(world),
            ActiveBids = activeBids,
            SpecialistMaterialDemand = specialists.Where(specialist => specialist.ActorId != world.ControlledCharacterId).Select(specialist => new
            {
                specialist.ActorId, specialist.Profession, specialist.RegionId, specialist.Location, specialist.VenueId,
                specialist.Health, specialist.SeverelyInjured, specialist.Hostile, specialist.SpendableMoney, specialist.MoneyFlows, specialist.Materials,
                SpiritStoneStock = spiritStone is null ? (long?)null : Inventory.Balance(world, specialist.ActorId, spiritStone),
                ImmediateMarketAction = specialist.ImmediateMarketAction is { } action ? new
                {
                    Kind = action.Kind.ToString(), action.ResourceId, action.Quantity, action.TargetId, action.LimitPrice
                } : null
            }),
            HerbSources = herbSources,
            ExecutedByMarketAndResource = completed.Values,
            CommercialHideSupply = hunting is null ? null : new
            {
                MinimumAbundance = hunting.Rules.MarketMinimumAbundance ?? 1,
                Sites = hideSupply
            },
            FrontierCommerce = frontierTrade is null ? null : new
            {
                frontierTrade.LastPeriod,
                DispatchBlockers = frontierBlocked,
                Points = frontierTrade.Points.Select(point => new
                {
                    point.AccountId, point.BiomeId,
                    Published = point.PublishedAtSequence.HasValue,
                    Money = Inventory.Balance(world, point.AccountId, "spirit-stone"),
                    Stock = frontierTrade.Rules.Industries.Single(industry => industry.BiomeId == point.BiomeId)
                        .Commodities.Select(item => new
                        {
                            item.ItemId, Available = Inventory.Balance(world, point.AccountId, item.ItemId)
                        }).ToArray()
                }).ToArray(),
                Shipments = (frontierTrade.Caravans ?? []).GroupBy(caravan =>
                        (caravan.Import, caravan.Status, caravan.ReturnReason, Materialized: caravan.MaterializedDepot.HasValue))
                    .OrderBy(group => group.Key.Import).ThenBy(group => group.Key.Status).ThenBy(group => group.Key.ReturnReason)
                    .Select(group => new
                    {
                        group.Key.Import, group.Key.Materialized, Status = group.Key.Status.ToString(), Reason = group.Key.ReturnReason?.ToString(),
                        Count = group.Count(), Cargo = group.Sum(item => item.Quantity),
                        LostCargo = group.Sum(item => item.CargoLost), Money = group.Sum(item => item.Money)
                    }).ToArray()
            },
            FillCount = book.Fills.Count, FilledUnits = book.Fills.Sum(f => f.Quantity)
        });
    }

    public static void Run(string output, ulong seed, int days, bool allowLegacyReports = false) =>
        Run(output, seed, days, allowLegacyReports, null);

    public static void PeriodReports(string output, ulong seed, int days, int daysPerYear)
    {
        if (daysPerYear < 1) throw new ArgumentOutOfRangeException(nameof(daysPerYear));
        Run(output, seed, days, allowLegacyReports: false, daysPerYear);
    }

    private static void Run(string output, ulong seed, int days, bool allowLegacyReports, int? periodYear)
    {
        if (days < 1) throw new ArgumentOutOfRangeException(nameof(days));
        string root = Path.Combine(output, $"seed-{seed}");
        long previousSeconds = 0, secondsPerDay = 0, previousDecisions = 0;
        int minimumPopulation = int.MaxValue, maximumPopulation = 0;
        int minimumResidents = int.MaxValue, maximumResidents = 0;
        int daysWithoutDecisions = 0, daysWithoutEcologyGroups = 0;
        int wildlifeReportedDays = 0, daysWithoutSmallGame = 0;
        int legacyDays = 0;
        int daysWithoutStockBreakdown = 0;
        int? firstOrderFillDay = null, firstMarketTradeDay = null;
        int? lastOrderFillDay = null;
        int daysWithOrderFills = 0, longestOrderFillGap = 0;
        var prices = new Dictionary<(string Venue,string Resource),ClosingPrice>();
        var previousFills = new Dictionary<(string Venue, string Resource), MarketFill>();
        var previousResources = new SortedDictionary<string, DemoResourceAudit.ResourceTotals>(StringComparer.Ordinal);
        var legacyFlows = new SortedDictionary<string, LegacyResourceFlow>(StringComparer.Ordinal);
        var ecologyGaps = new List<DaySpan>();
        var smallGameGaps = new List<DaySpan>();
        PeriodWindow[]? periods = periodYear is int yearDays ? [new("30-day", 30), new("year", yearDays)] : null;
        for (int day = 1; day <= days; day++)
        {
            string path = Path.Combine(root, $"day-{day:D6}.json");
            using var report = JsonDocument.Parse(File.ReadAllBytes(path));
            var row = report.RootElement;
            long seconds = row.GetProperty("WorldSeconds").GetInt64();
            if (day == 1) secondsPerDay = seconds;
            if (secondsPerDay <= 0 || seconds - previousSeconds != secondsPerDay ||
                row.GetProperty("Day").GetInt32() != day || row.GetProperty("Seed").GetUInt64() != seed)
                throw new InvalidDataException($"Discontinuous Demo soak report: {path}");
            previousSeconds = seconds;
            long decisions = row.GetProperty("Decisions").GetInt64();
            if (decisions < previousDecisions) throw new InvalidDataException($"Decision count decreased: {path}");
            long evaluationDelta = decisions - previousDecisions;
            if (decisions == previousDecisions) daysWithoutDecisions++;
            previousDecisions = decisions;
            bool hasResidents = row.TryGetProperty("LivingResidents", out var residentCount);
            bool hasFills = row.TryGetProperty("LastOrderBookFills", out var orderBookFills);
            bool legacy = !hasResidents && !hasFills;
            if ((!hasResidents || !hasFills) && !(allowLegacyReports && legacy && day == legacyDays + 1))
                throw new InvalidDataException($"Incomplete Demo soak report: {path}");
            int actors = row.GetProperty("Actors").GetInt32();
            int residents = legacy ? 0 : residentCount.GetInt32();
            if (actors < 0 || residents < 0 || residents > actors)
                throw new InvalidDataException($"Invalid living population: {path}");
            if (legacy) legacyDays++;
            int population = 0, totalWorkers = 0;
            foreach (var settlement in row.GetProperty("Settlements").EnumerateArray())
            {
                int localPopulation = settlement.GetProperty("Population").GetInt32();
                int workers = settlement.GetProperty("WorkingPopulation").GetInt32();
                if (workers < 0 || workers > localPopulation)
                    throw new InvalidDataException($"Invalid settlement population: {path}");
                population = checked(population + localPopulation);
                totalWorkers = checked(totalWorkers + workers);
            }
            minimumPopulation = Math.Min(minimumPopulation, population);
            maximumPopulation = Math.Max(maximumPopulation, population);
            minimumResidents = Math.Min(minimumResidents, residents);
            maximumResidents = Math.Max(maximumResidents, residents);
            if (!row.TryGetProperty("Ecology", out var ecology) || ecology.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"Missing or invalid ecology array: {path}");
            bool hasPositivePopulation = false;
            foreach (var group in ecology.EnumerateArray())
            {
                long count = group.GetProperty("Count").GetInt64();
                if (count < 0 || count > group.GetProperty("Capacity").GetInt64())
                    throw new InvalidDataException($"Invalid ecology population: {path}");
                hasPositivePopulation |= count > 0;
            }
            if (!hasPositivePopulation)
            {
                daysWithoutEcologyGroups++;
                ExtendGap(ecologyGaps, day);
            }
            var wildlife = ReadWildlife(row, path);
            if (wildlife is not null)
            {
                wildlifeReportedDays++;
                if (wildlife.SmallGame.All(region => region.CellsWithGame == 0))
                {
                    daysWithoutSmallGame++;
                    ExtendGap(smallGameGaps, day);
                }
            }
            if (row.GetProperty("LastTrades").GetArrayLength() > 0) firstMarketTradeDay ??= day;
            if (!legacy && orderBookFills.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"Invalid closing fills array: {path}");
            var fills = legacy ? [] : orderBookFills.Deserialize<MarketFill[]>()!;
            var currentFills = new Dictionary<(string Venue, string Resource), MarketFill>(fills.Length);
            bool tradedToday = false;
            foreach (var fill in fills)
            {
                if (string.IsNullOrWhiteSpace(fill.Id) || string.IsNullOrWhiteSpace(fill.VenueId) ||
                    string.IsNullOrWhiteSpace(fill.ResourceId) || fill.Quantity <= 0 || fill.UnitPrice <= 0 ||
                    fill.AtSeconds < 0 || fill.AtSeconds > seconds)
                    throw new InvalidDataException($"Invalid closing fill: {path}");
                var key = (fill.VenueId, fill.ResourceId);
                if (!currentFills.TryAdd(key, fill))
                    throw new InvalidDataException($"Duplicate closing quote: {path}");
                if (previousFills.TryGetValue(key, out var previous) && previous.Id == fill.Id)
                {
                    if (previous != fill) throw new InvalidDataException($"Closing fill changed: {path}");
                    continue;
                }

                // A new fill may appear at the exact boundary after the previous report was published.
                if ((legacyDays == 0 || day > legacyDays + 1) && fill.AtSeconds < seconds - secondsPerDay)
                    throw new InvalidDataException($"New closing fill predates the reporting interval: {path}");
                tradedToday = true;
                long price = fill.UnitPrice;
                if (prices.TryGetValue(key, out var prior))
                    prices[key] = prior with {LastTradeDay=day, LatestPrice=price,
                        MinimumClosingPrice=Math.Min(prior.MinimumClosingPrice,price),
                        MaximumClosingPrice=Math.Max(prior.MaximumClosingPrice,price), TradingDays=prior.TradingDays+1};
                else prices.Add(key, new(fill.VenueId, fill.ResourceId, day, day, price, price, price, price, 1));
            }
            if (previousFills.Keys.Any(key => !currentFills.ContainsKey(key)))
                throw new InvalidDataException($"Closing fill disappeared: {path}");
            previousFills = currentFills;
            if (tradedToday)
            {
                firstOrderFillDay ??= day;
                lastOrderFillDay = day;
                daysWithOrderFills++;
            }
            longestOrderFillGap = Math.Max(longestOrderFillGap, day - lastOrderFillDay.GetValueOrDefault());
            if (legacy)
            {
                legacyFlows = ReadLegacyFlows(row, legacyFlows, path);
                daysWithoutStockBreakdown++;
                continue;
            }
            var reportedResources = row.GetProperty("Resources");
            bool missingStockBreakdown = reportedResources.GetArrayLength() > 0 &&
                reportedResources.EnumerateArray().All(entry =>
                    !entry.TryGetProperty("Available", out _) && !entry.TryGetProperty("Reserved", out _));
            bool hasFullStockHistory = day > daysWithoutStockBreakdown + 1;
            if (missingStockBreakdown)
            {
                if (!allowLegacyReports || hasFullStockHistory)
                    throw new InvalidDataException($"Missing resource stock breakdown: {path}");
                daysWithoutStockBreakdown++;
            }
            else if (reportedResources.EnumerateArray().Any(entry =>
                !entry.TryGetProperty("Available", out _) || !entry.TryGetProperty("Reserved", out _)))
            {
                throw new InvalidDataException($"Incomplete resource stock breakdown: {path}");
            }
            var resources = new SortedDictionary<string, DemoResourceAudit.ResourceTotals>(StringComparer.Ordinal);
            foreach (var entry in reportedResources.Deserialize<DemoResourceAudit.ResourceTotals[]>()!)
            {
                if (entry.Available < 0 || entry.Reserved < 0 || entry.Circulating < 0 || entry.InPrivateStorage < 0 || entry.InPouches < 0 ||
                    entry.Sources.Values.Any(value => value < 0) || entry.Consumed.Values.Any(value => value < 0) ||
                    !missingStockBreakdown && entry.Circulating != checked(entry.Available + entry.Reserved + entry.InPrivateStorage + entry.InPouches) ||
                    entry.Circulating != checked(entry.Sources.Values.Sum() - entry.Consumed.Values.Sum()))
                    throw new InvalidDataException($"Resource conservation failed for {entry.Item}: {path}");
                if (!resources.TryAdd(entry.Item, entry))
                    throw new InvalidDataException($"Duplicate resource {entry.Item}: {path}");
                if (previousResources.TryGetValue(entry.Item, out var previous))
                {
                    if (previous.Sources.Any(pair => pair.Value > entry.Sources.GetValueOrDefault(pair.Key)))
                        throw new InvalidDataException($"Cumulative source decreased for {entry.Item}: {path}");
                    bool consumptionDecreased = !missingStockBreakdown && !hasFullStockHistory
                        ? previous.Consumed.Values.Sum() > entry.Consumed.Values.Sum()
                        : previous.Consumed.Any(pair => pair.Value > entry.Consumed.GetValueOrDefault(pair.Key));
                    if (consumptionDecreased)
                        throw new InvalidDataException($"Cumulative consumption decreased for {entry.Item}: {path}");
                }
            }
            foreach (var item in previousResources.Keys)
                if (!resources.ContainsKey(item)) throw new InvalidDataException($"Resource disappeared: {item}: {path}");
            previousResources = resources;
            if (periods is not null)
                foreach (var period in periods)
                    period.Append(day, days, evaluationDelta, tradedToday, hasPositivePopulation, residents, population,
                        totalWorkers, resources, wildlife);
        }
        var summary = new {
            Seed=seed, Days=days, WorldSeconds=previousSeconds, Decisions=previousDecisions, DaysWithoutDecisions=daysWithoutDecisions,
            LivingResidents=legacyDays == 0 ? new { Minimum=minimumResidents, Maximum=maximumResidents } : null,
            SettlementPopulation=new { Minimum=minimumPopulation, Maximum=maximumPopulation },
            DaysWithoutPositiveEcologyGroup=daysWithoutEcologyGroups, FirstMarketTradeDay=firstMarketTradeDay,
            PositiveEcologyGroupGaps=ecologyGaps,
            WildlifeReportedDays=wildlifeReportedDays,
            DaysWithoutSmallGame=wildlifeReportedDays == 0 ? (int?)null : daysWithoutSmallGame,
            SmallGameGaps=wildlifeReportedDays == 0 ? null : smallGameGaps,
            FirstOrderFillDay=legacyDays == 0 ? firstOrderFillDay : null,
            LastOrderFillDay=legacyDays == 0 ? lastOrderFillDay : null,
            DaysWithOrderFills=legacyDays == 0 ? (int?)daysWithOrderFills : null,
            LongestConsecutiveDaysWithoutOrderFills=legacyDays == 0 ? (int?)longestOrderFillGap : null,
            ClosingDaysWithoutOrderFills=legacyDays == 0 ? (int?)(days-lastOrderFillDay.GetValueOrDefault()) : null,
            OrderBookClosingPrices=legacyDays == 0 ?
                prices.Values.OrderBy(p=>p.Venue,StringComparer.Ordinal).ThenBy(p=>p.Resource,StringComparer.Ordinal) : null,
            ClosingResources=daysWithoutStockBreakdown < days ? previousResources.Values : null
        };
        if (daysWithoutStockBreakdown == 0)
        {
            Console.WriteLine(periods is null
                ? JsonSerializer.Serialize(summary)
                : JsonSerializer.Serialize(new { Summary = summary, Periods = periods.SelectMany(period => period.Reports) }));
            return;
        }
        var partial = JsonSerializer.SerializeToNode(summary)!.AsObject();
        partial["LegacyReportingDays"] = legacyDays;
        partial["LegacyClosingResourceFlows"] = JsonSerializer.SerializeToNode(legacyFlows.Values);
        partial["DaysWithoutResourceStockBreakdown"] = daysWithoutStockBreakdown;
        if (daysWithoutStockBreakdown == days && previousResources.Count > 0)
            partial["ClosingResourceLedgerTotals"] = JsonSerializer.SerializeToNode(previousResources.Values
                .Select(resource => new { resource.Item, resource.Sources, resource.Consumed, resource.Circulating }));
        Console.WriteLine(partial.ToJsonString());
    }

    private static void ExtendGap(List<DaySpan> gaps, int day)
    {
        if (gaps.Count > 0 && gaps[^1].LastDay == day - 1)
            gaps[^1] = gaps[^1] with { LastDay = day };
        else gaps.Add(new(day, day));
    }
}
