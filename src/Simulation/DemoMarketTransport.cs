using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class DemoMarketTransport
{
    internal static ActionIntent? MerchantTrade(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (source != DecisionSource.Player || world.ExplorationIntelligence is null ||
            actor is not { DemoRole.Id: "merchant", HexPosition: { } here, Hostile: false } ||
            world.Time?.MarketOrders is not { } market || world.HexMap?.Regional is not { } topology)
            return null;

        long now = MarketOrders.Now(world);
        var local = market.Settings.Rules.Venues.FirstOrDefault(venue => MarketOrders.IsAtVenue(world, actor, venue));
        var known = market.Knowledge.GetValueOrDefault(actor.Id);
        if (local is not null)
        {
            var open = market.Orders.Values.Where(order => order.VenueId == local.Id && order.Phase == MarketOrderPhase.Open &&
                order.ExpiresAt > now && order.OwnerId != actor.Id).ToArray();
            var itemsToCheck = open.Select(order => order.ResourceId).Concat(known?.Values
                    .Where(quote => quote.VenueId == local.Id && quote.Bids.Length > 0 && Surplus(quote.ResourceId) > 0)
                    .Select(quote => quote.ResourceId) ?? [])
                .Distinct(StringComparer.Ordinal).ToArray();
            foreach (string item in itemsToCheck)
                if (known?.GetValueOrDefault(local.Id + ":" + item)?.ObservedAt != now)
                    MarketOrders.Observe(world, actor.Id, local.Id, item);
            known = market.Knowledge.GetValueOrDefault(actor.Id);
            foreach (var bid in open.Where(order => order.Side == MarketOrderSide.Buy).OrderByDescending(order => order.LimitPrice)
                         .ThenBy(order => order.Sequence))
            {
                if (Surplus(bid.ResourceId) <= 0 || !EligibleCargo(bid.ResourceId)) continue;
                long acquisition = LatestAcquisitionPrice(bid.ResourceId);
                if (bid.LimitPrice <= acquisition) continue;
                if (Offer(ActionKind.PlaceMarketSell, bid.ResourceId, bid.LimitPrice,
                        "依現場買盤出售自用以外的貨物。") is { } sale)
                    return sale;
            }
        }
        if (known is null) return null;

        foreach (var quote in known.Values.Where(quote => quote.VenueId != local?.Id && EligibleCargo(quote.ResourceId))
                 .OrderByDescending(quote => quote.ObservedAt).ThenBy(quote => quote.ResourceId, StringComparer.Ordinal))
        {
            var bid = quote.Bids.FirstOrDefault();
            var region = topology.Regions.FirstOrDefault(region => region.Id == quote.RegionId);
            if (bid is null || region is null || here == region.Town ||
                ExplorationIntelligence.Known(world, actor.Id, region.Town, IntelligenceField.Geography) is null)
                continue;
            long minimumTravelTime = (long)here.DistanceTo(region.Town) * DiscreteTime.SecondsPerStep(world) +
                MarketOrders.Duration(world);
            bool currentQuote = quote.CrossRegionExpiresAt is { } expires && expires - now > minimumTravelTime;
            if (Surplus(quote.ResourceId) > 0)
            {
                if (bid.Price > LatestAcquisitionPrice(quote.ResourceId) &&
                    ExplorationIntelligence.TravelToward(world, actor, source, region.Town,
                        currentQuote ? $"載運自有貨物前往本人掌握有效買盤的市集（{quote.ResourceId}）。" :
                        $"攜帶原有餘貨查訪曾見需求的市集，抵達再確認報價（{quote.ResourceId}）。") is { } trip &&
                    ActionValidator.Validate(world, trip) is null)
                    return trip;
                continue;
            }
            if (local is null) continue;
            var pastSale = currentQuote ? null : market.Fills.LastOrDefault(fill => fill.VenueId == quote.VenueId &&
                fill.ResourceId == quote.ResourceId && market.Orders[fill.SellOrderId].OwnerId == actor.Id);
            long priceCeiling = currentQuote ? bid.Price - 1 : Math.Min(bid.Price - 1, (pastSale?.UnitPrice ?? 0) - 1);
            if (priceCeiling <= 0) continue;
            string purchaseReason = currentQuote ? "比較本人已查詢的兩地行情，按價差補進一份貨物。" :
                "依本人過去的實際成交小量補貨，抵達市集後再確認目前售價。";
            if (MarketOrderDecisions.BuyAvailableMaterial(world, actor, source, quote.ResourceId, 1, priceCeiling) is { } buy)
                return buy with { DecisionDetail = purchaseReason };
            if (ExplorationIntelligence.LocalCenter(world, actor) is { } center &&
                world.SettlementRules?.Prices.FirstOrDefault(price => price.Item == quote.ResourceId) is { Sell: > 0 } shelfPrice)
            {
                var shopBuy = new ActionIntent($"merchant-shop:{actor.Id}:{world.NextSequence}", actor.Id,
                    center.Id, quote.ResourceId, 1, 0, source, ActionKind.SettlementBuy,
                    purchaseReason);
                if ((Int128)shelfPrice.Sell + (SettlementShopTaxes.PurchaseQuote(world, shopBuy)?.Tax ?? 0) <= priceCeiling &&
                    ActionValidator.Validate(world, shopBuy) is null)
                    return shopBuy;
            }
        }
        if (local is not null && known.Values.Any(quote => quote.VenueId != local.Id))
            foreach (string item in world.Items.Select(definition => definition.Id).Order(StringComparer.Ordinal))
            {
                if (!EligibleCargo(item) || Surplus(item) <= 0 || !MarketOrders.Tradable(world, item)) continue;
                long price = checked((long)decimal.Ceiling(MarketOrders.Reference(world, local.Id, item)));
                if (price <= LatestAcquisitionPrice(item)) continue;
                if (Offer(ActionKind.PlaceMarketSell, item, price, "把自有餘貨在已抵達的市集掛售，等待其他角色出價。") is { } listing)
                    return listing;
            }
        return null;

        bool EligibleCargo(string item) => item is not ("food" or "spirit-stone" or "spirit-crystal" or "contribution" or "pill") &&
            world.Time?.DemoEssence?.Food.ContainsKey(item) != true;
        long Surplus(string item) => Inventory.Balance(world, actor.Id, item) -
            Math.Max(InventoryGoal.MinimumHeld(actor, item), item == "herb" ? world.LifeSkillRules?.TreatmentHerbs ?? 0 : 0);
        long LatestAcquisitionPrice(string item)
        {
            var trade = market.Fills.LastOrDefault(fill => fill.ResourceId == item && market.Orders[fill.BuyOrderId].OwnerId == actor.Id);
            var shop = world.Ledger.LastOrDefault(row => row.To == actor.Id && row.ResourceId == item &&
                row.Reason == "SettlementShopGoods" && row.ActionId.StartsWith("merchant-shop:", StringComparison.Ordinal));
            if (shop is null || trade is not null && trade.AtSeconds > shop.Tick * DiscreteTime.SecondsPerStep(world))
                return trade?.UnitPrice ?? 0;
            return world.Ledger.Where(row => row.ActionId == shop.ActionId && row.From == actor.Id &&
                row.ResourceId == "spirit-stone" && row.Reason is "SettlementShopPayment" or SettlementShopTaxes.PaymentReason)
                .Sum(row => row.Quantity);
        }

        ActionIntent? Offer(ActionKind kind, string item, long price, string reason)
        {
            if (local is null || market.Orders.Values.Any(order => order.OwnerId == actor.Id && order.VenueId == local.Id &&
                    order.ResourceId == item && order.Side == MarketOrderSide.Sell && order.Phase is MarketOrderPhase.Open or MarketOrderPhase.Submitting))
                return null;
            var intent = new ActionIntent($"merchant-route:{actor.Id}:{world.NextSequence}:{kind}", actor.Id, local.Id, item,
                1, 0, source, kind, reason, LimitPrice: price);
            return ActionValidator.Validate(world, intent) is null ? intent : null;
        }
    }

    internal static ActionIntent? SectHerbMarketVisit(WorldState world, CharacterState actor, DecisionSource source,
        MarketOrderState market, MarketVenue venue, long surplus = 0)
    {
        if (!market.Settings.Rules.DemoSectHerbMarketVisits || actor.SeverelyInjured ||
            !world.Organizations.Any(org => org.Id == actor.OrganizationId && org.LeaderId == actor.Id) ||
            market.Knowledge.GetValueOrDefault(actor.Id)?.GetValueOrDefault(venue.Id + ":herb") is not { } prior ||
            (!SectHerbSurveyDue(world, market, prior) &&
                !(market.Settings.Rules.DemoSectHerbReplenishmentBatch is int batch && surplus >= batch &&
                  UsefulSectHerbQuote(world, market.Settings.Rules, prior))) || LocalDuty(world, actor, source))
            return null;
        return Trip(world, actor, source, venue.LocationId, "前往曾造訪的本區市集詢問宗門餘藥行情");
    }

    internal static void RememberSectHerbSurvey(WorldState world, CharacterState actor, MarketOrderState market, MarketVenue venue)
    {
        if (!market.Settings.Rules.DemoSectHerbMarketVisits) return;
        var prior = market.Knowledge.GetValueOrDefault(actor.Id)?.GetValueOrDefault(venue.Id + ":herb");
        if (prior is null || SectHerbSurveyDue(world, market, prior))
            MarketOrders.Observe(world, actor.Id, venue.Id, "herb");
    }

    private static bool SectHerbSurveyDue(WorldState world, MarketOrderState market, KnownOrderBook prior) =>
        MarketOrders.Now(world) - prior.ObservedAt >=
        checked((long)market.Settings.Rules.DefaultExpiryDays * world.Time!.Rules.TicksPerDay * DiscreteTime.SecondsPerStep(world));

    internal static ActionIntent? SectHerbReplenishment(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (source != DecisionSource.Npc || actor is not { Position: OrganizationPosition.Leader, Hostile: false,
                Health: >= 30, SeverelyInjured: false } ||
            world.SectFacilities is not { } sect || sect.OrganizationId != actor.OrganizationId ||
            world.Time?.MarketOrders is not { Settings.Rules: { DemoSectHerbSales: true, DemoSectHerbReplenishmentBatch: int batch } rules } market ||
            world.HexMap?.Regional?.Regions.FirstOrDefault() is not { } region || region.Id != actor.RegionId ||
            !world.Organizations.Any(org => org.Id == sect.OrganizationId && org.LeaderId == actor.Id))
            return null;
        var herbs = ExplorationIntelligence.Known(world, actor.Id, region.Resource, IntelligenceField.Herbs);
        if (world.ExplorationIntelligence is null ? Inventory.Balance(world, region.ResourceOwner, "herb") <= 0 :
            herbs is { Amount: 0 } && !ExplorationIntelligence.IsStale(world, herbs))
            return null;
        long surplus = MarketOrders.SellableStock(world, sect.OrganizationId, "herb");
        if (surplus >= batch || LocalDuty(world, actor, source) ||
            market.Settings.Rules.Venues.FirstOrDefault(venue => venue.Id == region.MarketOwner) is not { } local)
            return null;

        var prior = market.Knowledge.GetValueOrDefault(actor.Id)?.GetValueOrDefault(local.Id + ":herb");
        if (MarketOrders.IsAtVenue(world, actor, local) && (prior is null || SectHerbSurveyDue(world, market, prior)))
            prior = MarketOrders.Observe(world, actor.Id, local.Id, "herb");
        if (prior is null || !UsefulSectHerbQuote(world, rules, prior))
            return surplus == 0 && !MarketOrders.IsAtVenue(world, actor, local)
                ? SectHerbMarketVisit(world, actor, source, market, local) : null;

        bool assigned = world.SectWorkAssignments.Any(work => work.ActorId == actor.Id &&
            work.OrganizationId == sect.OrganizationId && work.ProductId == "herb");
        var kind = assigned ? ActionKind.SectGather : ActionKind.AcceptSectWork;
        var action = new ActionIntent($"sect-herb-restock:{actor.Id}:{world.NextSequence}", actor.Id,
            assigned ? "grove" : sect.OrganizationId, "herb", 1, 0, source, kind,
            "依親自取得的有效藥材買盤，透過宗門採藥補充有限餘料");
        if (ActionValidator.Validate(world, action) is null) return action;
        return ActionValidator.ValidateForTravel(world, action) is null
            ? Trip(world, actor, source, assigned ? "grove" : "sect", action.DecisionDetail!)
            : null;
    }

    private static bool UsefulSectHerbQuote(WorldState world, OrderBookRules rules, KnownOrderBook prior) =>
        prior.ExpiresAt > MarketOrders.Now(world) && prior.ReferencePrice > 0 && rules.DemoSurplusBidRatio is { } ratio &&
        prior.Bids.Any(bid => bid.Quantity > 0 && bid.Price >= prior.ReferencePrice * ratio);

    internal static ActionIntent? Choose(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (world.Time?.MarketOrders is not { } market ||
            market.Settings.Rules.DemoSurplusBidRatio is not { } ratio ||
            world.HexMap is not { Regional: { Frontier: not null } topology } map || world.LifeSystem is not { } life ||
            actor.Health <= 0 || actor.Hostile ||
            !market.Knowledge.TryGetValue(actor.Id, out var facts))
            return null;

        long? herbReserve = OwnedHerbReserve(world, actor, source, market);
        bool herbHauler = herbReserve.HasValue;
        bool savingsMet = Inventory.Balance(world, actor.Id, "spirit-stone") >= actor.DesiredStones;
        if (!herbHauler && !HasMaterialReserve(actor)) return null;

        long now = MarketOrders.Now(world);
        var materials = herbReserve is { } herbs ? new Dictionary<string, long>(StringComparer.Ordinal) { ["herb"] = herbs }
            : MaterialRequirements(world, actor, life);
        foreach (var fact in facts.Values.OrderByDescending(fact => fact.ObservedAt)
                     .ThenBy(fact => fact.VenueId, StringComparer.Ordinal)
                     .ThenBy(fact => fact.ResourceId, StringComparer.Ordinal))
        {
            bool crossRegion = fact.RegionId != actor.RegionId;
            long deadline = crossRegion ? fact.CrossRegionExpiresAt ?? 0 : fact.ExpiresAt;
            if ((crossRegion && market.Settings.Rules.DemoCrossRegionQuoteTicks is null) || herbHauler && !crossRegion || deadline <= now ||
                !materials.TryGetValue(fact.ResourceId, out long reserve) ||
                Inventory.Balance(world, actor.Id, fact.ResourceId) <=
                    Math.Max(reserve, InventoryGoal.MinimumHeld(actor, fact.ResourceId)) ||
                fact.ReferencePrice <= 0 || !fact.Bids.Any(bid => bid.Price >= fact.ReferencePrice * ratio))
                continue;

            var venue = market.Settings.Rules.Venues.FirstOrDefault(location => location.Id == fact.VenueId);
            if (venue is null || MarketOrders.IsAtVenue(world, actor, venue)) continue;
            string? destination = crossRegion
                ? topology.Regions.SingleOrDefault(region => region.Id == venue.RegionId && venue.LocationId == "town")?.Town.ToString()
                : venue.LocationId;
            if (destination is null) continue;
            if (LocalDuty(world, actor, source)) return null;
            long travelTicks;
            if (herbHauler)
            {
                var origin = HexNavigation.Position(map, actor);
                if (RegionGeometry.Resolve(map, actor, destination) is not { } target ||
                    HexNavigation.Path(map, origin, target, out travelTicks, null,
                        DemoTravelLoad.For(world, actor)?.Burden?.StepTicks ?? 0) is not { Count: > 0 } path ||
                    !HexTravelKnowledge.KnowsRoute(world, actor.Id, origin, path))
                    continue;
                if (savingsMet && world.Time?.TravelRations is { } travel &&
                    Inventory.Balance(world, actor.Id, "food") < travel.Needed(actor.Id, path.Count))
                    continue;
            }
            else travelTicks = HexNavigation.Duration(world, actor, destination);
            long remaining = deadline - now - MarketOrders.Duration(world);
            if (remaining <= 0 || travelTicks <= 0 || travelTicks > remaining / DiscreteTime.SecondsPerStep(world))
                continue;

            var intent = Trip(world, actor, source, destination, $"攜帶自有餘料前往市集查看先前取得的買單（{fact.ResourceId}）");
            if (intent is not null) return intent;
        }
        return null;
    }

    internal static void RememberHerbBid(WorldState world, CharacterState actor, DecisionSource source,
        MarketOrderState market, MarketVenue venue)
    {
        if (!OwnedHerbReserve(world, actor, source, market).HasValue) return;
        long now = MarketOrders.Now(world);
        if (market.Knowledge.GetValueOrDefault(actor.Id)?.GetValueOrDefault(venue.Id + ":herb")?.ObservedAt == now)
            return;
        if (market.Orders.Values.Any(order => order.VenueId == venue.Id && order.ResourceId == "herb" &&
            order.Side == MarketOrderSide.Buy && order.Phase == MarketOrderPhase.Open && order.ExpiresAt > now &&
            order.OwnerId != actor.Id))
            MarketOrders.Observe(world, actor.Id, venue.Id, "herb");
    }

    internal static long? OwnedHerbReserve(WorldState world, CharacterState actor, DecisionSource source, MarketOrderState market)
    {
        if (!market.Settings.Rules.DemoOrdinaryHerbHaul || source != DecisionSource.Npc ||
            actor is not { TestProfession: TestProfession.None, Aspiration: Aspiration.Wealth, Hostile: false, Health: >= 50, SeverelyInjured: false })
            return null;
        bool updated = market.Settings.Rules.DemoContinueTradeAfterSavings;
        if (!updated && Inventory.Balance(world, actor.Id, "spirit-stone") >= actor.DesiredStones) return null;
        long reserve = updated && actor.Health < 80 && actor.LifeSkills is not null ? world.LifeSkillRules?.TreatmentHerbs ?? 0 : 0;
        reserve = Math.Max(reserve, InventoryGoal.MinimumHeld(actor, "herb"));
        return Inventory.Balance(world, actor.Id, "herb") > reserve ? reserve : null;
    }

    internal static ActionIntent? Survey(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (world.Time?.MarketOrders is not { } market ||
            market.Settings.Rules.DemoMarketSurveyBatches is not int minimum ||
            world.HexMap?.Regional?.Frontier is null || world.LifeSystem is not { } life ||
            actor.Health <= 0 || actor.Hostile || !HasMaterialReserve(actor))
            return null;

        var venue = market.Settings.Rules.Venues.FirstOrDefault(location => location.RegionId == actor.RegionId && location.LocationId == "town");
        if (venue is null || MarketOrders.IsAtVenue(world, actor, venue)) return null;
        var materials = MaterialRequirements(world, actor, life);
        string? resource = SurveyableMaterials(world, actor, market, venue, materials, minimum).FirstOrDefault();
        if (resource is null || LocalDuty(world, actor, source)) return null;
        return Trip(world, actor, source, venue.LocationId, $"攜帶自有餘料到本地市集詢價（{resource}）");
    }

    internal static void RememberSurvey(WorldState world, CharacterState actor, MarketOrderState market, MarketVenue venue,
        IReadOnlyDictionary<string, long> materials)
    {
        if (market.Settings.Rules.DemoMarketSurveyBatches is not int minimum) return;
        foreach (string resource in SurveyableMaterials(world, actor, market, venue, materials, minimum))
            MarketOrders.Observe(world, actor.Id, venue.Id, resource);
    }

    private static IEnumerable<string> SurveyableMaterials(WorldState world, CharacterState actor, MarketOrderState market,
        MarketVenue venue, IReadOnlyDictionary<string, long> materials, int minimum)
    {
        if (Inventory.Balance(world, actor.Id, "spirit-stone") < actor.DesiredStones) yield break;
        market.Knowledge.TryGetValue(actor.Id, out var facts);
        long now = MarketOrders.Now(world);
        long quotePeriod = checked((long)market.Settings.Rules.DefaultExpiryDays * world.Time!.Rules.TicksPerDay *
            DiscreteTime.SecondsPerStep(world));
        foreach (var (resource, batch) in materials.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (batch <= 0 || !market.Settings.BasePrices.ContainsKey(resource)) continue;
            long reserve = Math.Max(batch, InventoryGoal.MinimumHeld(actor, resource));
            long surplus = Inventory.Balance(world, actor.Id, resource) - reserve;
            if (surplus / batch < minimum) continue;
            if (facts?.TryGetValue(venue.Id + ":" + resource, out var prior) == true && now - prior.ObservedAt < quotePeriod)
                continue;
            yield return resource;
        }
    }

    internal static bool LocalDuty(WorldState world, CharacterState actor, DecisionSource source) =>
        (actor.TestProfession == TestProfession.Physician &&
            (DuringWorkShift(world) || world.Characters.Any(patient => patient.Id != actor.Id && !patient.Hostile &&
                (patient.SeverelyInjured || patient.Health is > 0 and < 80) && PaidLifeServices.Present(actor, patient)))) ||
        world.Missions.Any(mission => mission.Status == MissionStatus.Active &&
            mission.DeadlineTick > world.Clock.Tick && mission.IsAcceptedBy(actor.Id)) ||
        SectDuties.ConstructionDeliveries(world, actor, source)
            .Any(delivery => ActionValidator.ValidateForTravel(world, delivery.Intent) is null);

    private static bool DuringWorkShift(WorldState world)
    {
        if (world.SettlementDailyEconomy?.Ages?.HoursPerShift is not int hours) return false;
        long daySeconds = DiscreteTime.SecondsPerStep(world) * world.Time!.Rules.TicksPerDay;
        return MarketOrders.Now(world) % daySeconds < hours * 3600L;
    }

    private static ActionIntent? Trip(WorldState world, CharacterState actor, DecisionSource source, string destination, string reason)
    {
        if (world.ExplorationIntelligence is not null && world.HexMap is { } map)
        {
            if (RegionGeometry.Resolve(map, actor, destination) is not { } cell) return null;
            var planned = ExplorationIntelligence.TravelToward(world, actor, source, cell, reason);
            return planned is not null && ActionValidator.Validate(world, planned) is null ? planned : null;
        }
        var intent = new ActionIntent($"market-trip:{actor.Id}:{world.NextSequence}", actor.Id, destination,
            "travel", 1, 0, source, ActionKind.Travel, reason);
        return ActionValidator.Validate(world, intent) is null ? intent : null;
    }

    internal static LifeSkillKind? ProductionSkill(CharacterState actor) => actor.TestProfession switch
    {
        TestProfession.Pharmacist => LifeSkillKind.Pharmacy,
        TestProfession.Smith => LifeSkillKind.Smithing,
        _ => null
    };

    private static bool HasMaterialReserve(CharacterState actor) =>
        actor.TestProfession is TestProfession.Pharmacist or TestProfession.Physician or TestProfession.Smith;

    internal static Dictionary<string, long> MaterialRequirements(WorldState world, CharacterState actor, LifeSystemState life)
    {
        if (actor.TestProfession == TestProfession.Physician)
            return new(StringComparer.Ordinal)
            {
                ["herb"] = Math.Max(world.LifeSkillRules!.TreatmentHerbs, life.Options.SevereHerbs),
                ["ointment"] = life.Options.SevereOintment
            };

        var skill = ProductionSkill(actor);
        return life.Recipes.Where(recipe => !recipe.ManualOnly && recipe.Skill == skill &&
                LifeActions.MeetsRecipeSkill(world, actor, recipe)).SelectMany(recipe => recipe.Inputs)
            .GroupBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Max(pair => pair.Value), StringComparer.Ordinal);
    }
}
