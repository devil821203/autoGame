using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;
using System.Globalization;

internal static class ExplorationIntelligenceTests
{
    internal static readonly (string Name, Action Body)[] Cases =
    [
        ("INT the player's saved exploration priority enables scouting outside the role preset", ExplorationStrategy),
        ("INT normal commission discovers, reports, and sells without exposing its location before purchase", CommissionAndTrade),
        ("INT autonomous buyer hunts and receives food at the place in the player's report", AutonomousHunt),
        ("INT a cook meets demand for a second recipe and collects shop income", CookPortfolio),
        ("INT a normal town cook buys herbs from a resident, cooks soup and receives shop income", NaturalCookSupply),
        ("INT a normal pharmacist buys fresh material and completes further paid batches", NaturalPharmacistRefill),
        ("INT a normal smith surveys local ore, buys it and returns to paid forging", NaturalSmithRefill),
        ("INT stocked specialists return through a known border to their last paid workplace", SpecialistWorkplaceReturn),
        ("INT a specialist uses only affordable, current and personally known cross-region offers", SpecialistMarketLead),
        ("INT a normal mortal autonomously earns the town's investigation wage", NaturalMortalWork),
        ("INT a normal disciple completes the sect's paid starter work without manual actions", NaturalDiscipleWork),
        ("INT a normal wanderer autonomously discovers and sells an uncommissioned observation", NaturalWandererReport),
        ("INT the default merchant strategy avoids alternating between border gates", MerchantBorderTravel),
        ("INT a normal merchant sells across regions and the buyer equips the purchased weapon", NaturalCrossRegionSale),
        ("INT route planning avoids known threats and advances toward lawful distant leads", RiskRoutes),
        ("INT free public map acquisition changes one character without currency or resource knowledge", PublicAccess),
        ("INT a town cannot post a reward using money reserved for its next level", CommissionReserve),
        ("INT observation and catalog references survive JSON and SQLite without exposing live values", SnapshotAndPersistence),
        ("INT legacy travel preserves visited terrain without exposing an unseen site's details", LegacyTravel)
    ];

    private static WorldState Opening(bool enable = true, ulong seed = 12345, string roleId = "wanderer")
    {
        var config = GameConfiguration.Find();
        var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == roleId);
        var world = PlayableDemoScenario.Create("行者", seed, role, config);
        if (enable) ExplorationIntelligence.Enable(world, config);
        return world;
    }

    private static void CommissionAndTrade()
    {
        var world = Opening();
        var actor = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        var center = ExplorationIntelligence.LocalCenter(world, actor) ?? throw new InvalidOperationException("Expected a normal town start");
        var target = ExplorationIntelligence.CommissionTarget(world, center.Id) ?? throw new InvalidOperationException("Missing commission");
        Require(ExplorationIntelligence.Known(world, actor.Id, target, IntelligenceField.Food) is null &&
            ExplorationIntelligence.Known(world, actor.Id, actor.HexPosition!.Value, IntelligenceField.Geography) is not null,
            "Initial sight failed to distinguish geography from unobserved food");

        var engine = new SimulationEngine(world);
        var request = ExplorationIntelligence.Intent(world, actor, DecisionSource.Player, ActionKind.AcceptExplorationCommission,
            center.Id, "intelligence");
        var acceptance = engine.ExecutePlayerActivity(request);
        Require(acceptance.Accepted, "Commission acceptance rejected: " + acceptance.Reason);
        engine.SetPlayerAutonomy(true);
        WorldState after = world;
        for (int step = 0; step < 96; step++)
        {
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value + 1800, autonomous: true);
            after = engine.Snapshot();
            if (after.ExplorationIntelligence!.Receipts.Any(receipt => receipt.Commission)) break;
            if (after.BoardBattle is { Phase: BoardBattlePhase.Active }) engine.Step(autonomous: true);
        }
        var receipt = after.ExplorationIntelligence!.Receipts.SingleOrDefault(item => item.Commission);
        if (receipt is null)
        {
            var trace = after.Time!.EventDecisions!.Traces.GetValueOrDefault(actor.Id);
            string choices = string.Join(" / ", trace?.Candidates.Select(item => $"{item.Kind}:{item.TargetId}:{item.Rejected}").Take(12) ?? []);
            var person = after.Characters.Single(candidate => candidate.Id == actor.Id);
            var budget = after.Time.Budgets.Single(item => item.ActorId == actor.Id);
            var queued = after.Time.EventDecisions.Ready.GetValueOrDefault(actor.Id);
            var delayed = after.Time.Deferred.Where(item => item.Intent.ActorId == actor.Id).Select(item => $"{item.Intent.Kind}/{item.DueAtSeconds}");
            throw new InvalidOperationException($"The autonomous commission did not complete at {engine.WorldTimeSeconds}: {trace?.Detail} {choices}; " +
                $"control={after.ControlledCharacterId} auto={after.PlayerAutoSchedule} position={person.HexPosition} tick={after.Clock.Tick} budget={budget} ready={queued} " +
                $"rest={person.Stamina?.Resting} board={after.BoardBattle?.Phase} last={engine.LastAdvance?.Reason} delayed={string.Join(',', delayed)}; " +
                string.Join(" / ", after.Events.Where(item => item.Detail.StartsWith(actor.Id + ":", StringComparison.Ordinal))
                    .TakeLast(14).Select(item => item.Kind + "=" + item.Detail)));
        }
        Require(after.Ledger.Count(entry => entry.ActionId == receipt.ActionId && entry.Reason == "IntelligenceReportReward" &&
            entry.From == center.OrganizationId && entry.To == actor.Id) == 1, "Report was not paid from the actual treasury");
        Require(after.ExplorationIntelligence.Centers.Where(pair => pair.Key != center.Id).All(pair =>
            !pair.Value.ContainsValue(receipt.ObservationId)), "A report was copied to another town");
        var reporter = after.Characters.Single(person => person.Id == actor.Id);
        var repeated = ExplorationIntelligence.Intent(after, reporter, DecisionSource.Player, ActionKind.ReportIntelligence,
            center.Id, receipt.ObservationId.ToString(CultureInfo.InvariantCulture), receipt.Amount);
        Require(ExplorationIntelligence.Validate(after, reporter, repeated) is not null, "An already paid observation could be reported again");
        var reported = after.ExplorationIntelligence.Observations[receipt.ObservationId - 1];
        var field = reported.Field;

        for (int step = 0; step < 24; step++)
        {
            after = engine.Snapshot();
            foreach (var buyer in after.Characters.Where(person => person.Id != actor.Id && person.MonsterKind == MonsterKind.None &&
                         person.HexPosition == actor.HexPosition && person.Health > 0))
            {
                var quote = ExplorationIntelligence.Catalog(after, buyer, center.Id)
                    .SingleOrDefault(item => item.Version == receipt.ObservationId);
                if (quote is null || quote.AlreadyKnown || quote.Price <= 0) continue;
                Require(quote.PublicDetails is null && ExplorationIntelligence.Known(after, buyer.Id, target, field) is null,
                    "Another actor learned facts from the paid catalog preview");
                var buy = ExplorationIntelligence.PurchaseCandidate(after, buyer, DecisionSource.Npc, field,
                    "依本鎮任務中心目錄查詢此類情報。");
                if (buy is null || buy.ResourceId != quote.Version.ToString(CultureInfo.InvariantCulture)) continue;
                if (ActionValidator.Validate(after, buy) is not null) continue;
                engine.Submit(buy);
                engine.AdvanceTo(engine.WorldTimeSeconds!.Value + 600, autonomous: true);
                var purchased = engine.Snapshot();
                Require(ExplorationIntelligence.Known(purchased, buyer.Id, target, field)?.Id == quote.Version,
                    "A valid purchase did not grant the observed version");
                Require(purchased.Ledger.Count(row => row.ActionId == buy.Id && row.From == buyer.Id && row.To == center.OrganizationId &&
                    row.Quantity == quote.Price && row.Reason == "IntelligencePurchase") == 1, "Purchase was not charged exactly once");
                Require(ExplorationIntelligence.Validate(purchased, buyer, buy) is not null, "Duplicate purchase was allowed");
                var resale = buy with { Kind = ActionKind.ReportIntelligence, LimitPrice = receipt.Amount };
                Require(ExplorationIntelligence.Validate(purchased, buyer, resale) is not null, "Purchased report could be resold");
                var purchaser = purchased.Characters.Single(person => person.Id == buyer.Id);
                Require(ExplorationIntelligence.Travel(purchased, purchaser, DecisionSource.Npc, reported.Cell,
                    "沿已合法取得的路線前往調查地點。") is { } nextStep &&
                    ActionValidator.Validate(purchased, nextStep) is null, "The acquired observation had no usable route");
                Console.WriteLine($"INT_COMMISSION_PASS seed=12345 source={actor.Id} buyer={buyer.Id} center={center.Id} version={quote.Version} field={field} amount={reported.Amount} paid={quote.Price} reward={receipt.Amount}");
                return;
            }
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value + 600, autonomous: true);
        }
        throw new InvalidOperationException("Could not find a locally available ordinary buyer");
    }

    private static void PublicAccess()
    {
        var world = Opening();
        var player = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        var center = ExplorationIntelligence.LocalCenter(world, player)!;
        var offer = ExplorationIntelligence.Catalog(world, player, center.Id).First(item => item.Price == 0 && !item.AlreadyKnown);
        var fact = offer.PublicDetails!;
        var engine = new SimulationEngine(world);
        var buy = ExplorationIntelligence.Intent(world, player, DecisionSource.Player, ActionKind.AcquireIntelligence,
            center.Id, offer.Version.ToString(CultureInfo.InvariantCulture), 0);
        Require(!engine.ExecutePlayerActivity(buy with { LimitPrice = 1 }).Accepted, "An unconfirmed price was accepted");
        Require(engine.ExecutePlayerActivity(buy).Accepted, "Explicit free acquisition failed");
        var after = engine.Snapshot();
        Require(after.Ledger.All(row => row.ActionId != buy.Id || row.ResourceId != "spirit-stone") &&
            ExplorationIntelligence.Known(after, player.Id, fact.Cell, IntelligenceField.Geography)?.Id == fact.Id &&
            ExplorationIntelligence.Known(after, player.Id, fact.Cell, IntelligenceField.Food) is null &&
            after.ExplorationIntelligence!.Receipts.Count(receipt => receipt.ActionId == buy.Id && receipt.Amount == 0) == 1,
            "A free offer either charged money or granted the wrong fields");
        Require(!engine.ExecutePlayerActivity(buy).Accepted, "Replayed free acquisition was accepted");
    }

    private static void AutonomousHunt()
    {
        foreach (ulong seed in new ulong[] { 8675309, 99021, 12345, 73419, 25756 })
            if (TryAutonomousHunt(seed)) return;
        throw new InvalidOperationException("No autonomous buyer reached and collected food at the player's reported site across the selected normal seeds");
    }

    private static bool TryAutonomousHunt(ulong seed)
    {
        var world = Opening(seed: seed);
        var actor = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        var center = ExplorationIntelligence.LocalCenter(world, actor)!;
        var engine = new SimulationEngine(world);
        Require(engine.ExecutePlayerActivity(ExplorationIntelligence.Intent(world, actor, DecisionSource.Player,
            ActionKind.AcceptExplorationCommission, center.Id, "intelligence")).Accepted, "Cannot accept the regular town commission");
        engine.SetPlayerAutonomy(true);
        int daySeconds = world.Time!.ActionDriven!.MinutesPerDay!.Value * 60;
        for (int day = 1; day <= 7; day++)
        {
            AdvanceNormalWorld(engine, day * (long)daySeconds);
            var after = engine.Snapshot();
            var intel = after.ExplorationIntelligence!;
            var report = intel.Receipts.FirstOrDefault(proof => proof.ActorId == actor.Id && proof.Report && proof.Commission);
            if (report is null) continue;
            var observed = intel.Observations[report.ObservationId - 1];
            var buyers = intel.Receipts.Where(proof => !proof.Report && proof.Amount > 0 &&
                proof.ObservationId == report.ObservationId && proof.ActorId != actor.Id);
            long step = DiscreteTime.SecondsPerStep(after);
            foreach (var buyer in buyers)
            {
                var hunts = after.HexMap!.DemoWildHunting!.Hunts.Where(hunt => hunt.ActorId == buyer.ActorId &&
                    hunt.Site == observed.Cell && hunt.Caught && hunt.Tick * step >= buyer.SettledAt);
                var food = hunts.FirstOrDefault(hunt => after.Ledger.Any(row => row.ActionId == hunt.ActionId &&
                    row.To == buyer.ActorId && row.ResourceId == "food" && row.Reason == "WildGameHarvested"));
                if (food is null) continue;
                Require(after.Events.Any(entry => entry.Kind == "HexArrived" && entry.Detail == $"{buyer.ActorId}:{observed.Cell}" &&
                    entry.Tick * step >= buyer.SettledAt), "The buyer did not reach the purchased site after the transaction");
                Console.WriteLine($"INT_AUTONOMOUS_HUNT_PASS seed={seed} day={day} buyer={buyer.ActorId} version={report.ObservationId} action={food.ActionId}");
                return true;
            }
        }
        return false;
    }

    private static void AdvanceNormalWorld(SimulationEngine engine, long target)
    {
        while (engine.WorldTimeSeconds < target && !engine.RequiresControlSelection)
        {
            long previous = engine.WorldTimeSeconds!.Value;
            engine.AdvanceTo(target, autonomous: true);
            if (engine.WorldTimeSeconds != previous) continue;
            if (engine.Snapshot().BoardBattle is not { Phase: BoardBattlePhase.Active }) break;
            engine.Step(autonomous: true);
            if (engine.WorldTimeSeconds == previous) break;
        }
    }

    private static void NaturalCookSupply()
    {
        var world = Opening();
        var engine = new SimulationEngine(world);
        engine.SetPlayerAutonomy(true);
        int daySeconds = world.Time!.ActionDriven!.MinutesPerDay!.Value * 60;
        for (int day = 1; day <= 7; day++)
        {
            AdvanceNormalWorld(engine, day * (long)daySeconds);
            var after = engine.Snapshot();
            var market = after.Time!.MarketOrders!;
            var herbBuys = market.Fills.Where(fill => fill.ResourceId == "herb").ToLookup(fill => market.Orders[fill.BuyOrderId].OwnerId);
            var cooks = after.Characters.Where(actor => actor.TestProfession == TestProfession.Cook).Select(actor => actor.Id).ToHashSet();
            foreach (var soup in after.LifeSystem!.Receipts.Where(receipt => receipt.RecipeId == "cook-herb-soup" && cooks.Contains(receipt.ActorId)))
            {
                var purchase = herbBuys[soup.ActorId].FirstOrDefault(fill => fill.AtSeconds <= soup.Tick * DiscreteTime.SecondsPerStep(after)
                    && after.Characters.Any(actor => actor.Id == market.Orders[fill.SellOrderId].OwnerId && actor.Id != soup.ActorId));
                if (purchase is null) continue;
                var sale = after.Ledger.FirstOrDefault(row => row.Tick >= soup.Tick && row.From == soup.ActorId &&
                    row.ResourceId == soup.Output && after.Ledger.Any(payment => payment.ActionId == row.ActionId &&
                        payment.Reason == "SettlementShopPayment" && payment.To == soup.ActorId && payment.Quantity > 0));
                if (sale is null) continue;
                Console.WriteLine($"INT_NATURAL_COOK_PASS seed=12345 day={day} cook={soup.ActorId} purchase={purchase.Id} recipe={soup.ActionId} sale={sale.ActionId}");
                return;
            }
        }
        throw new InvalidOperationException("No town cook completed an ordinary herb purchase, herb soup recipe and shop payment within seven simulated days");
    }

    private static void NaturalPharmacistRefill()
    {
        var world = Opening(seed: 73419, roleId: "pharmacist");
        string id = world.ControlledCharacterId;
        var role = world.Characters.Single(actor => actor.Id == id).DemoRole!;
        var engine = new SimulationEngine(world);
        engine.SavePlayerStrategy(id, AutonomousPriority.Preset(role.PriorityFocus), null);
        engine.SetPlayerAutonomy(true);
        int daySeconds = world.Time!.ActionDriven!.MinutesPerDay!.Value * 60;
        AdvanceNormalWorld(engine, 7L * daySeconds);

        var after = engine.Snapshot();
        var market = after.Time!.MarketOrders!;
        var purchase = market.Fills.FirstOrDefault(fill => fill.ResourceId == "herb" && market.Orders[fill.BuyOrderId].OwnerId == id);
        Require(purchase is not null, "The pharmacist ran out of opening ingredients without buying new herbs");
        var ledgerByAction = after.Ledger.ToLookup(entry => entry.ActionId);
        var delivery = ledgerByAction[purchase!.Id].Single(entry => entry.To == id && entry.Reason == "OrderGoods");
        Require(ledgerByAction[purchase.Id].Any(entry => entry.Reason == "OrderPayment" && entry.Quantity > 0),
            "The refill did not pay the actual herb supplier");
        var batches = after.LifeSystem!.Receipts.Where(receipt => receipt.ActorId == id && receipt.RecipeId == "bleeding-powder").ToArray();
        int paidAfterRefill = batches.Count(receipt => ledgerByAction[receipt.ActionId].Any(entry => entry.To == id &&
            entry.Reason == "PaidServicePayment" && entry.Sequence > delivery.Sequence && entry.Quantity > 0));
        Require(batches.Length >= 3 && paidAfterRefill >= 2 &&
            after.Characters.Single(actor => actor.Id == id).LifeSkills!.PharmacyExperience > 0,
            "The pharmacist did not return to paid production and gain experience after buying herbs");
        Console.WriteLine($"INT_PHARMACIST_REFILL_PASS seed=73419 batches={batches.Length} paid_after_refill={paidAfterRefill} purchase={purchase.Id}");
    }

    private static void NaturalSmithRefill()
    {
        var world = Opening(seed: 73419, roleId: "smith");
        string id = world.ControlledCharacterId;
        var role = world.Characters.Single(actor => actor.Id == id).DemoRole!;
        var engine = new SimulationEngine(world);
        engine.SavePlayerStrategy(id, AutonomousPriority.Preset(role.PriorityFocus), null);
        engine.SetPlayerAutonomy(true);
        int daySeconds = world.Time!.ActionDriven!.MinutesPerDay!.Value * 60;
        AdvanceNormalWorld(engine, 7L * daySeconds);

        var after = engine.Snapshot();
        var observation = after.ExplorationIntelligence!.Observations.FirstOrDefault(fact =>
            fact.Observer == id && fact.Field == IntelligenceField.Ore && fact.SurveyActionId is not null);
        Require(observation is not null, "The smith's autonomous survey never produced first-hand ore intelligence");
        var survey = after.Events.Single(entry => entry.ActionId == observation!.SurveyActionId && entry.Kind == "IntelligenceSurveyed");
        Require(observation!.Amount == 0 && survey.Detail == $"{id}:{observation.Cell}:Ore:0",
            "The initial survey did not preserve the observed empty shop as a known zero");
        var ore = after.Ledger.FirstOrDefault(entry => entry.To == id && entry.ResourceId == "mineral" &&
            entry.Reason == "SettlementShopGoods" && entry.Sequence > survey.Sequence);
        Require(ore is not null && after.Ledger.Any(entry => entry.ActionId == ore.ActionId && entry.From == id &&
            entry.Reason == "SettlementShopPayment" && entry.Quantity > 0), "The smith did not buy ore after the shop replenished");
        var refinery = after.LifeSystem!.Receipts.FirstOrDefault(receipt => receipt.ActorId == id &&
            receipt.RecipeId == "refine-iron" && receipt.Tick > ore!.Tick);
        Require(refinery is not null && after.LifeSystem.Receipts.Any(receipt => receipt.ActorId == id &&
            receipt.RecipeId == "iron-sword" && receipt.Tick > refinery.Tick && after.Ledger.Any(entry =>
                entry.ActionId == receipt.ActionId && entry.To == id && entry.Reason == "PaidServicePayment" && entry.Quantity > 0)),
            "The smith did not refine the purchased ore and return to paid sword making");
        Console.WriteLine($"INT_SMITH_REFILL_PASS seed=73419 survey={observation!.Id} purchase={ore!.ActionId} refine={refinery!.ActionId}");
    }

    private static void SpecialistWorkplaceReturn()
    {
        foreach (string role in new[] { "physician", "pharmacist", "smith" })
        {
            var world = Opening(seed: 2, roleId: role);
            var actor = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
            var border = world.HexMap!.Regional!.Routes.Single(route => route.FromRegion == "valley" && route.ToRegion == "greenland");
            var atWork = actor with { HexPosition = border.From, RegionId = border.FromRegion, DemoLocationId = border.From.ToString() };
            var returning = actor with { HexPosition = border.To, RegionId = border.ToRegion, DemoLocationId = border.To.ToString() };
            ExplorationIntelligence.ObserveArrival(world, atWork);
            ExplorationIntelligence.ObserveArrival(world, returning);
            world.Characters[world.Characters.FindIndex(person => person.Id == actor.Id)] = returning;
            world.PlayerAutoSchedule = true;
            world.PaidServiceReceipts.Add(new("fixture-service", new("fixture-client", actor.Id, ServiceMaterialSource.Provider,
                role == "physician" ? "medical" : role == "smith" ? "iron-sword" : "bleeding-powder",
                1, 0, atWork.DemoLocationId, border.From), true, 0, null));
            string supply = role == "smith" ? "mineral" : "herb";
            long quantity = DemoMarketTransport.MaterialRequirements(world, actor, world.LifeSystem!).GetValueOrDefault(supply, 1);
            world.Ledger.Add(new(world.NextSequence++, 0, "fixture-stock", "$genesis", actor.Id, supply, quantity, "Genesis"));
            if (role == "smith")
            {
                long openingIron = Inventory.Balance(world, actor.Id, "iron-material");
                world.Ledger.Add(new(world.NextSequence++, 0, "fixture-used-iron", actor.Id, "consumed", "iron-material", openingIron, "Fixture"));
            }

            Require(ExplorationIntelligence.Known(world, returning.Id, border.To, IntelligenceField.Herbs) is null,
                "Fixture requires an ordinary transit cell without a personal herb record");
            var spatial = new WorldSpatialIndex(world);
            var trip = ExplorationIntelligence.SpecialistProcurement(world, returning, DecisionSource.Player, spatial);
            Require(trip is { Kind: ActionKind.Travel } && trip.TargetId == border.From.ToString() &&
                ActionValidator.Validate(world, trip) is null, $"{role} did not return across the lawful border after procuring supplies");
            var receipt = world.PaidServiceReceipts[^1];
            var recent = receipt with { ActionId = "fixture-recent-service", Contract = receipt.Contract with { Position = border.To } };
            world.PaidServiceReceipts.Add(recent with { ActionId = "fixture-failed-service", Success = false });
            Require(spatial.LastPaidWorkplace(actor.Id) == border.From, "An unsuccessful service changed the workplace");
            world.PaidServiceReceipts.Add(recent);
            Require(new WorldSpatialIndex(world).LastPaidWorkplace(actor.Id) == border.To,
                "The next decision batch did not see the newly completed workplace");
        }
    }

    private static void SpecialistMarketLead()
    {
        var world = Opening(seed: 2, roleId: "physician");
        var actor = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        var map = world.HexMap!;
        var border = map.Regional!.Routes.Single(route => route.FromRegion == "valley" && route.ToRegion == "greenland");
        var marketRegion = map.Regional.Regions.Single(region => region.Id == border.ToRegion);
        var path = HexNavigation.Path(map, border.From, marketRegion.Town, out _) ??
            throw new InvalidOperationException("Missing fixture route to the neighboring market");
        var market = world.Time!.MarketOrders!;
        string key = marketRegion.MarketOwner + ":herb";
        int actorIndex = world.Characters.FindIndex(person => person.Id == actor.Id);
        world.Characters[actorIndex] = actor with { HexPosition = marketRegion.Town, RegionId = marketRegion.Id, DemoLocationId = "town" };
        market.Orders.Add("fixture-ask", new MarketOrder
        {
            Id = "fixture-ask", ActorId = "fixture-supplier", OwnerId = "fixture-supplier", VenueId = marketRegion.MarketOwner,
            ResourceId = "herb", Side = MarketOrderSide.Sell, Phase = MarketOrderPhase.Open, LimitPrice = 1,
            Quantity = 1, Remaining = 1, ExpiresAt = 86400
        });
        var sellerLead = MarketOrders.Observe(world, actor.Id, marketRegion.MarketOwner, "herb");
        Require(sellerLead is { Asks.Length: 1, CrossRegionExpiresAt: null }, "Expected a first-hand sell-only market quotation");
        market.Orders["fixture-ask"].Phase = MarketOrderPhase.Expired;
        var traveler = actor with { HexPosition = border.From, RegionId = border.FromRegion, DemoLocationId = border.From.ToString() };
        world.Characters[actorIndex] = traveler;
        world.PlayerAutoSchedule = true;
        long openingHerbs = Inventory.Balance(world, actor.Id, "herb");
        world.Ledger.Add(new(world.NextSequence++, 0, "fixture-used-herbs", actor.Id, "consumed", "herb", openingHerbs, "Fixture"));
        foreach (var cell in path.Prepend(border.From))
            ExplorationIntelligence.ObserveArrival(world, traveler with { HexPosition = cell, RegionId = RegionGeometry.At(map, cell)!.Id });

        ActionIntent? Procurement() => ExplorationIntelligence.SpecialistProcurement(world, traveler, DecisionSource.Player,
            new WorldSpatialIndex(world));
        bool FollowsOffer(ActionIntent? action) => action is { Kind: ActionKind.Travel } &&
            action.DecisionDetail?.Contains("可負擔供應", StringComparison.Ordinal) == true;

        market.Knowledge[actor.Id].Remove(key);
        Require(!FollowsOffer(Procurement()), "A specialist planned around a quote they never observed");
        market.Knowledge[actor.Id][key] = sellerLead! with { ExpiresAt = 0 };
        Require(!FollowsOffer(Procurement()), "A specialist followed an expired cross-region quote");
        market.Knowledge[actor.Id][key] = sellerLead! with { Asks = [new(long.MaxValue, 1)] };
        Require(!FollowsOffer(Procurement()), "A specialist followed an unaffordable cross-region quote");
        market.Knowledge[actor.Id][key] = sellerLead!;
        var trip = Procurement();
        Require(FollowsOffer(trip) && trip!.TargetId == border.To.ToString() && ActionValidator.Validate(world, trip) is null,
            "A current shop lead in another region did not produce a lawful first step");

        string homeMarket = map.Regional.Regions.Single(region => region.Id == border.FromRegion).MarketOwner;
        market.Knowledge[actor.Id].Remove(key);
        market.Knowledge[actor.Id][homeMarket + ":herb"] = sellerLead! with
        {
            VenueId = homeMarket, RegionId = border.FromRegion, Asks = [], Source = "observed:orderbook:" + homeMarket
        };
        market.Orders.Add("fixture-unfilled", new MarketOrder
        {
            Id = "fixture-unfilled", ActorId = actor.Id, OwnerId = actor.Id, VenueId = homeMarket,
            ResourceId = "herb", Side = MarketOrderSide.Buy, Phase = MarketOrderPhase.Expired, Quantity = 1, Remaining = 1
        });
        var inquiry = Procurement();
        Require(inquiry is { Kind: ActionKind.Travel } && inquiry.TargetId == border.To.ToString() &&
            inquiry.DecisionDetail?.Contains("詢問供應", StringComparison.Ordinal) == true && ActionValidator.Validate(world, inquiry) is null,
            "The expired order did not lead to a lawful visit to a known alternate market");
    }

    private static void ExplorationStrategy()
    {
        var world = Opening(seed: 2, roleId: "physician");
        string id = world.ControlledCharacterId;
        var player = world.Characters.Single(actor => actor.Id == id);
        var role = player.DemoRole!;
        int daySeconds = world.Time!.ActionDriven!.MinutesPerDay!.Value * 60;
        var engine = new SimulationEngine(world);
        var preset = AutonomousPriority.Preset(role.PriorityFocus);
        engine.SavePlayerStrategy(id, preset, null);
        Require(!PursuesExploration(engine.Snapshot()), "A normal physician preset should keep its local work focus");

        var explore = preset.Select(priority => priority.Category == AutonomousActionCategory.Exploration ?
            priority with { Level = 4 } : priority).ToArray();
        engine.SavePlayerStrategy(id, explore, null);
        Require(PursuesExploration(engine.Snapshot()), "The saved exploration preference did not enable a lawful scouting candidate");
        engine.SetPlayerAutonomy(true);
        AdvanceNormalWorld(engine, daySeconds);
        Require(HexTravelKnowledge.PastArrivals(engine.Snapshot()).Any(arrival => arrival.ActorId == id),
            "The normal player never traveled after prioritizing exploration");
        AdvanceNormalWorld(engine, 7L * daySeconds);
        var abroad = engine.Snapshot();
        Require(abroad.Characters.Single(actor => actor.Id == id).RegionId == "greenland" &&
            abroad.Time!.MarketOrders!.Knowledge[id].Values.Any(quote => quote.RegionId == "greenland"),
            "The physician did not physically scout the neighboring market");

        engine.SavePlayerStrategy(id, preset, null);
        AdvanceNormalWorld(engine, 30L * daySeconds);
        var home = engine.Snapshot();
        Require(home.PaidServiceReceipts.Any(receipt => receipt.Success && receipt.Contract.ProviderId == id &&
                receipt.Contract.Position == player.HexPosition) &&
            home.Ledger.Any(entry => entry.To == id && entry.ResourceId == "herb" && entry.Reason == "Gathered" &&
                entry.Tick * DiscreteTime.SecondsPerStep(home) >= 7L * daySeconds) &&
            home.Characters.Single(actor => actor.Id == id).HexPosition == player.HexPosition,
            "The physician did not gather a fresh herb and return to the established paid workplace");

        engine.SavePlayerStrategy(id, explore.Select(priority => priority.Category == AutonomousActionCategory.Exploration ?
            priority with { Enabled = false } : priority).ToArray(), null);
        Require(!PursuesExploration(engine.Snapshot()), "A disabled exploration preference still built a scouting candidate");

        bool PursuesExploration(WorldState state) => DemoSettlementExploration.Evaluate(state,
            state.Characters.Single(actor => actor.Id == id), DecisionSource.Player)
            .Any(candidate => ActionValidator.Validate(state, candidate.Intent) is null);
    }

    private static void NaturalMortalWork()
    {
        var world = Opening(roleId: "mortal");
        var engine = new SimulationEngine(world);
        var role = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId).DemoRole!;
        engine.SavePlayerStrategy(world.ControlledCharacterId, AutonomousPriority.Preset(role.PriorityFocus), null);
        engine.SetPlayerAutonomy(true);
        int daySeconds = world.Time!.ActionDriven!.MinutesPerDay!.Value * 60;
        for (int day = 1; day <= 7; day++)
        {
            AdvanceNormalWorld(engine, day * (long)daySeconds);
            var after = engine.Snapshot();
            var report = after.ExplorationIntelligence!.Receipts.FirstOrDefault(receipt =>
                receipt.ActorId == world.ControlledCharacterId && receipt.Report && receipt.Commission && receipt.Amount > 0);
            if (report is null) continue;
            var town = after.Settlements.Single(center => center.Id == report.CenterId);
            Require(after.Ledger.Count(row => row.ActionId == report.ActionId && row.From == town.OrganizationId &&
                row.To == report.ActorId && row.Quantity == report.Amount && row.Reason == "IntelligenceReportReward") == 1,
                "A completed autonomous investigation must settle one payment from the town");
            Console.WriteLine($"INT_MORTAL_WORK_PASS seed=12345 day={day} center={town.Id} reward={report.Amount} action={report.ActionId}");
            return;
        }
        throw new InvalidOperationException("The ordinary mortal did not earn income from a town investigation in seven days");
    }

    private static void NaturalDiscipleWork()
    {
        var world = Opening(roleId: "disciple");
        var engine = new SimulationEngine(world);
        var role = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId).DemoRole!;
        engine.SavePlayerStrategy(world.ControlledCharacterId, AutonomousPriority.Preset(role.PriorityFocus), null);
        engine.SetPlayerAutonomy(true);
        int daySeconds = world.Time!.ActionDriven!.MinutesPerDay!.Value * 60;
        AdvanceNormalWorld(engine, daySeconds);
        var after = engine.Snapshot();
        var delivery = after.Deliveries.SingleOrDefault(receipt =>
            receipt.ActorId == world.ControlledCharacterId && receipt.MissionId == "demo-starter-herbs");
        Require(delivery is not null && after.Ledger.Count(row => row.ActionId == delivery.ActionId &&
            row.To == delivery.ActorId && row.Reason == "MissionPayment" && row.Quantity > 0) == 1,
            "The normally generated sect disciple did not receive the starter mission's payment");
    }

    private static void MerchantBorderTravel()
    {
        var world = Opening(seed: 73419, roleId: "merchant");
        var engine = new SimulationEngine(world);
        var role = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId).DemoRole!;
        engine.SavePlayerStrategy(world.ControlledCharacterId, AutonomousPriority.Preset(role.PriorityFocus), null);
        engine.SetPlayerAutonomy(true);
        int daySeconds = world.Time!.ActionDriven!.MinutesPerDay!.Value * 60;
        AdvanceNormalWorld(engine, 10L * daySeconds);
        var after = engine.Snapshot();
        var arrivals = HexTravelKnowledge.PastArrivals(after)
            .Where(arrival => arrival.ActorId == world.ControlledCharacterId).Select(arrival => arrival.Cell).ToArray();
        var border = after.HexMap!.Regional!.Routes.Single(route => route.FromRegion == "valley" && route.ToRegion == "greenland");
        int repeated = 0;
        for (int index = 1; index < arrivals.Length; index++)
        {
            bool crossing = arrivals[index - 1] == border.From && arrivals[index] == border.To ||
                arrivals[index - 1] == border.To && arrivals[index] == border.From;
            repeated = crossing ? repeated + 1 : 0;
            Require(repeated < 5, "The merchant repeatedly crossed the same gate without advancing a goal");
        }
        Require(engine.WorldTimeSeconds == 10L * daySeconds && arrivals.Distinct().Count() > 29,
            "The merchant failed to keep travelling beyond the former cycle within ten simulated days");
    }

    private static void NaturalWandererReport()
    {
        var world = Opening();
        var engine = new SimulationEngine(world);
        var role = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId).DemoRole!;
        engine.SavePlayerStrategy(world.ControlledCharacterId, AutonomousPriority.Preset(role.PriorityFocus), null);
        engine.SetPlayerAutonomy(true);
        int daySeconds = world.Time!.ActionDriven!.MinutesPerDay!.Value * 60;
        AdvanceNormalWorld(engine, 7L * daySeconds);
        var after = engine.Snapshot();
        var intelligence = after.ExplorationIntelligence!;
        var report = intelligence.Receipts.FirstOrDefault(receipt => receipt.ActorId == world.ControlledCharacterId &&
            receipt.Report && !receipt.Commission && receipt.Amount > 0);
        Require(report is not null && intelligence.Observations[report.ObservationId - 1] is { } fact &&
            fact.Field != IntelligenceField.Geography && fact.Observer == report.ActorId &&
            HexTravelKnowledge.PastArrivals(after).Any(arrival => arrival.ActorId == report.ActorId && arrival.Cell == fact.Cell) &&
            after.Ledger.Count(row => row.ActionId == report.ActionId &&
                row.To == report.ActorId && row.Quantity == report.Amount && row.Reason == "IntelligenceReportReward") == 1,
            "The wanderer did not physically discover and sell an independent observation");
    }

    private static void NaturalCrossRegionSale()
    {
        int completed = 0;
        foreach (ulong seed in new ulong[] { 2, 14 })
            if (TryNaturalCrossRegionSale(seed)) completed++;
        Require(completed > 0, "Neither ordinary merchant made a verified sword sale at the second market");
    }

    private static bool TryNaturalCrossRegionSale(ulong seed)
    {
        var world = Opening(seed: seed, roleId: "merchant");
        string merchant = world.ControlledCharacterId;
        var role = world.Characters.Single(actor => actor.Id == merchant).DemoRole!;
        var engine = new SimulationEngine(world);
        engine.SavePlayerStrategy(merchant, AutonomousPriority.Preset(role.PriorityFocus), null);
        engine.SetPlayerAutonomy(true);
        int daySeconds = world.Time!.ActionDriven!.MinutesPerDay!.Value * 60;
        AdvanceNormalWorld(engine, 30L * daySeconds);
        var after = engine.Snapshot();
        var market = after.Time!.MarketOrders!;
        var map = after.HexMap!;
        var region = map.Regional!.Regions.Single(region => region.Id == "greenland");
        var arrivals = HexTravelKnowledge.PastArrivals(after).Where(arrival => arrival.ActorId == merchant).ToArray();
        Require(arrivals.Any(arrival => RegionGeometry.At(map, arrival.Cell)?.Id == region.Id),
            $"The ordinary merchant never crossed into the second region on seed {seed}");
        var sale = market.Fills.FirstOrDefault(fill => fill.VenueId == region.MarketOwner && fill.ResourceId == "iron-sword" &&
            market.Orders[fill.SellOrderId].OwnerId == merchant);
        if (sale is null) return false;
        string buyer = market.Orders[sale.BuyOrderId].OwnerId;
        Require(buyer != merchant && arrivals.Any(arrival => arrival.Cell == region.Town) &&
            after.Ledger.Count(row => row.ActionId == sale.Id && row.To == merchant && row.Reason == "OrderPayment" &&
                row.Quantity == sale.UnitPrice * sale.Quantity) == 1 &&
            after.Ledger.Count(row => row.ActionId == sale.Id && row.To == buyer && row.Reason == "OrderGoods" &&
                row.ResourceId == sale.ResourceId && row.Quantity == sale.Quantity) == 1,
            "The cross-region sale lacked a real visit, matching goods, or payment");
        long deliveredAt = after.Ledger.Single(row => row.ActionId == sale.Id && row.Reason == "OrderGoods").Sequence;
        Require(after.Events.Any(entry => entry.Kind == "Completed" && entry.Detail == buyer + ":EquipWeapon" &&
            entry.Sequence > deliveredAt), "The real buyer did not put the purchased sword to use");
        Console.WriteLine($"INT_CROSS_REGION_TRADE_PASS seed={seed} merchant={merchant} buyer={buyer} market={sale.VenueId} price={sale.UnitPrice} fill={sale.Id}");
        return true;
    }

    private static void CookPortfolio()
    {
        var world = Opening();
        var player = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        var cook = world.Characters.Single(person => person.HexPosition == player.HexPosition && person.TestProfession == TestProfession.Cook);
        var center = ExplorationIntelligence.LocalCenter(world, cook)!;
        var pantry = world.LifeSystem!.Recipes.Single(recipe => recipe.CookForShop);
        var recipe = world.LifeSystem.Recipes.Single(item => item.Id == "cook-herb-soup");
        var sale = new ActionIntent("portfolio-fixture", cook.Id, center.Id, pantry.Output, 1, 0, DecisionSource.Npc, ActionKind.SettlementSell);
        string store = SettlementOperations.Owner(world, center, SettlementOperations.Shop(world, center, sale)!);
        world.Ledger.Add(new(world.NextSequence++, 0, "portfolio-shelf", "$genesis", store, pantry.Output, pantry.DesiredStock!.Value, "Genesis"));
        foreach (var input in recipe.Inputs)
            world.Ledger.Add(new(world.NextSequence++, 0, "portfolio-pantry:" + input.Key, "$genesis", cook.Id, input.Key, input.Value * 4, "Genesis"));
        var engine = new SimulationEngine(world);
        for (int step = 1; step <= 180; step++)
        {
            engine.AdvanceTo(step * 600L, autonomous: true);
            var state = engine.Snapshot();
            var batches = state.LifeSystem!.Receipts.Where(row => row.ActorId == cook.Id && row.RecipeId == recipe.Id).ToArray();
            if (batches.Length < 2) continue;
            var products = batches.Select(batch => batch.Output).ToHashSet(StringComparer.Ordinal);
            if (state.Ledger.Any(row => row.From == cook.Id && row.To == store && products.Contains(row.ResourceId) &&
                    row.Reason == "SettlementShopGoods" && state.Ledger.Any(payment => payment.ActionId == row.ActionId &&
                        payment.From == store && payment.To == cook.Id && payment.Reason == "SettlementShopPayment")))
                return;
        }
        var last = engine.Snapshot();
        var worker = last.Characters.Single(person => person.Id == cook.Id);
        var trace = last.Time!.EventDecisions!.Traces.GetValueOrDefault(cook.Id);
        throw new InvalidOperationException($"The cook did not replenish the second recipe and collect income: {trace?.Detail}; " +
            $"food={Inventory.Balance(last, cook.Id, "food")}, herb={Inventory.Balance(last, cook.Id, "herb")}, " +
            $"candidate={DemoEssenceActions.CookForShop(last, worker, DecisionSource.Npc)}, " +
            $"batches={string.Join(",", last.LifeSystem!.Receipts.Where(row => row.ActorId == cook.Id).Select(row => row.Output))}");
    }

    private static void CommissionReserve()
    {
        var world = Opening();
        var actor = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        var center = ExplorationIntelligence.LocalCenter(world, actor)!;
        Require(ExplorationIntelligence.CommissionTarget(world, center.Id) is not null, "The normal town should have a funded commission");
        long treasury = Inventory.Balance(world, center.OrganizationId, "spirit-stone");
        var rules = world.SettlementRules!;
        world.SettlementRules = rules with
        {
            Levels = rules.Levels.Select(level => level.Level == center.Level + 1 ? level with { Stones = treasury } : level).ToList()
        };
        Require(SettlementDailyEconomy.Available(world, center, center.OrganizationId, "spirit-stone") == 0,
            "The reserve fixture should have a funded treasury with no available reward");
        Require(ExplorationIntelligence.CommissionTarget(world, center.Id) is null &&
            ExplorationIntelligence.Validate(world, actor, ExplorationIntelligence.Intent(world, actor, DecisionSource.Player,
                ActionKind.AcceptExplorationCommission, center.Id, "intelligence")) is not null,
            "A town offered a reward funded only by its protected reserve");
    }

    private static void RiskRoutes()
    {
        var world = Opening();
        var player = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        var start = player.HexPosition!.Value;
        var goal = new HexCoord(start.Q - 2, start.R);
        var direct = ExplorationIntelligence.Travel(world, player, DecisionSource.Player, goal, "尋找前路。");
        Require(direct is not null && HexNavigation.Resolve(world.HexMap!, direct.TargetId) is not null, "Expected a legal initial route");
        var danger = HexNavigation.Resolve(world.HexMap!, direct!.TargetId)!.Value;
        var intel = world.ExplorationIntelligence!;
        var sighting = new IntelligenceObservation(intel.Observations.Count + 1, danger, IntelligenceField.Wildlife,
            ExplorationIntelligence.Now(world), player.Id, Amount: 1);
        intel.Observations.Add(sighting);
        intel.People[player.Id][$"{danger}/{IntelligenceField.Wildlife}"] = new(sighting.Id, 0, IntelligenceSource.Direct);
        var safer = ExplorationIntelligence.Travel(world, player, DecisionSource.Player, goal, "尋找前路。");
        Require(safer is not null && safer.TargetId != direct.TargetId && ActionValidator.Validate(world, safer) is null,
            "Recent personal threat knowledge did not lead to a legal detour");

        var remote = world.HexMap!.Regional!.Regions[1].Town;
        Require(ExplorationIntelligence.Known(world, player.Id, remote, IntelligenceField.Geography) is null,
            "Expected a distant destination outside initial sight");
        var explore = ExplorationIntelligence.TravelToward(world, player, DecisionSource.Player, remote, "前往已宣布的外地市集。");
        Require(explore is not null && explore.TargetId != remote.ToString() && ActionValidator.Validate(world, explore) is null,
            "A distant lead failed to begin with a lawful frontier step");
    }

    private static void LegacyTravel()
    {
        var legacy = Opening(enable: false);
        var player = legacy.Characters.Single(person => person.Id == legacy.ControlledCharacterId);
        var home = player.HexPosition!.Value;
        var destination = legacy.HexMap!.Tiles.First(tile => home.DistanceTo(tile.Coord) == 4 &&
            HexNavigation.Path(legacy.HexMap, home, tile.Coord, out _) is { Count: > 0 }).Coord;
        var engine = new SimulationEngine(legacy);
        Travel(destination);
        Travel(home);
        var oldSave = engine.Snapshot();
        Require(oldSave.ExplorationIntelligence is null && HexTravelKnowledge.Observe(oldSave, player.Id, 3).Contains(destination),
            "Legacy journey did not create actual arrival evidence");
        ExplorationIntelligence.Enable(oldSave, GameConfiguration.Find());
        Require(ExplorationIntelligence.Known(oldSave, player.Id, destination, IntelligenceField.Geography)?.Geography is
                { TerrainOnly: true, SiteName: null } &&
            ExplorationIntelligence.Known(oldSave, player.Id, destination, IntelligenceField.Food) is null &&
            ExplorationIntelligence.Known(oldSave, player.Id, destination, IntelligenceField.Wildlife) is null,
            "Legacy exploration either lost visited terrain or granted unobserved details");

        void Travel(HexCoord target)
        {
            var intent = new ActionIntent($"legacy-int-travel:{target}", player.Id, target.ToString(), "travel", 1, 0,
                DecisionSource.Player, ActionKind.Travel);
            Require(engine.ExecutePlayerActivity(intent).Accepted, $"Legacy travel command rejected for {target}");
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value + 12_000, autonomous: false);
            Require(engine.Snapshot().Characters.Single(person => person.Id == player.Id).HexPosition == target,
                $"Legacy journey did not reach {target}");
        }
    }

    private static void SnapshotAndPersistence()
    {
        var world = Opening();
        var actor = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        var engine = new SimulationEngine(world);
        var cell = actor.HexPosition!.Value;
        Require(engine.ExecutePlayerActivity(ExplorationIntelligence.Intent(world, actor, DecisionSource.Player,
            ActionKind.SurveyIntelligence, cell.ToString(), nameof(IntelligenceField.Food))).Accepted, "Local survey rejected");
        var observed = engine.Snapshot();
        var known = ExplorationIntelligence.Known(observed, actor.Id, cell, IntelligenceField.Food);
        Require(known is { Amount: 0, SmallGame: null } &&
            ExplorationIntelligence.Known(observed, actor.Id, cell, IntelligenceField.Wildlife) is null,
            "A negative food result discarded the distinction from an unobserved field");
        var detached = engine.Snapshot();
        detached.ExplorationIntelligence!.People.Clear();
        Require(ExplorationIntelligence.Known(engine.Snapshot(), actor.Id, cell, IntelligenceField.Food)?.Id == known!.Id,
            "Detached knowledge mutated the active simulation");
        Require(engine.ExecutePlayerActivity(ExplorationIntelligence.Intent(observed, actor, DecisionSource.Player,
            ActionKind.SurveyIntelligence, cell.ToString(), nameof(IntelligenceField.Wildlife))).Accepted, "Wildlife survey rejected");
        var surveyed = engine.Snapshot();
        Require(ExplorationIntelligence.Known(surveyed, actor.Id, cell, IntelligenceField.Wildlife) is
                { Amount: >= 0, SmallGame: >= 0 } &&
            ExplorationIntelligence.Known(surveyed, actor.Id, cell, IntelligenceField.Food)?.Id == known!.Id,
            "Wildlife survey should update only its own field");
        var expectedSpirit = DemoSpiritField.AtCurrentPosition(surveyed, actor)?.EffectiveLevel;
        Require(expectedSpirit is not null && ExplorationIntelligence.Known(surveyed, actor.Id, cell, IntelligenceField.Spirit) is null,
            "Uninvestigated spiritual energy was exposed");
        Require(engine.ExecutePlayerActivity(ExplorationIntelligence.Intent(surveyed, actor, DecisionSource.Player,
            ActionKind.SurveyIntelligence, cell.ToString(), nameof(IntelligenceField.Spirit))).Accepted, "Local spiritual energy survey rejected");
        var measuredSpirit = engine.Snapshot();
        Require(ExplorationIntelligence.Known(measuredSpirit, actor.Id, cell, IntelligenceField.Spirit)?.Amount == expectedSpirit &&
            ExplorationIntelligence.Known(measuredSpirit, actor.Id, cell, IntelligenceField.Food)?.Id == known!.Id,
            "A spiritual energy survey must capture the local level and preserve other observations");
        var center = ExplorationIntelligence.LocalCenter(measuredSpirit, actor)!;
        var quote = ExplorationIntelligence.Intent(measuredSpirit, actor, DecisionSource.Player, ActionKind.SettlementBuy, center.Id, "mineral");
        var shop = SettlementOperations.Shop(measuredSpirit, center, quote)!;
        long expectedOre = SettlementDailyEconomy.Available(measuredSpirit, center, SettlementOperations.Owner(measuredSpirit, center, shop), "mineral");
        Require(ExplorationIntelligence.Known(measuredSpirit, actor.Id, cell, IntelligenceField.Ore) is null &&
            engine.ExecutePlayerActivity(ExplorationIntelligence.Intent(measuredSpirit, actor, DecisionSource.Player,
                ActionKind.SurveyIntelligence, cell.ToString(), nameof(IntelligenceField.Ore))).Accepted, "Local ore survey rejected");
        var saved = engine.Snapshot();
        Require(ExplorationIntelligence.Known(saved, actor.Id, cell, IntelligenceField.Ore)?.Amount == expectedOre,
            "Ore intelligence must come from the local shop's stock");
        foreach (string extension in new[] { ".json", ".sqlite" })
        {
            string path = Path.Combine(Path.GetTempPath(), $"int-test-{Guid.NewGuid():N}{extension}");
            var store = WorldStores.ForPath(path);
            try
            {
                store.Save(path, saved);
                var restored = store.Load(path);
                Require(WorldCodec.Digest(saved) == WorldCodec.Digest(restored), "Intelligence changed through " + extension);
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
