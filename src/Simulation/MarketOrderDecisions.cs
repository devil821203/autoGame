using Cultivation.AI;
using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class MarketOrderDecisions
{
    private const string MedicineListingPrefix = "medicine-listing:";

    internal static ActionIntent? LocalWeaponSupply(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (source != DecisionSource.Npc || world.ExplorationIntelligence is not { } intelligence ||
            actor is not { Health: >= 30, Hostile: false, SeverelyInjured: false, EquippedWeaponId: null, CraftedWeaponId: null } ||
            world.LifeSystem?.Recipes.Any(recipe => recipe.Id == "iron-sword") != true ||
            world.Advancement?.WeaponId is not { } weapon || world.PaidServiceRules?.LaborFees.ContainsKey("iron-sword") != true ||
            !PaidLifeServices.Need(world, actor, "iron-sword"))
            return null;
        if (Inventory.Balance(world, actor.Id, weapon) == 0)
        {
            if (actor.DemoLocationId != "town") return null;
            long limit = PaidLifeServices.Quote(world, "iron-sword", ServiceMaterialSource.Provider);
            var purchase = BuyAvailableMaterial(world, actor, source, weapon, 1, limit);
            if (purchase is not null) return purchase with
            {
                DecisionDetail = "目前沒有稱手武器，依所在市集的實際掛單採買。"
            };
            if (actor.Health < 50 || ExplorationIntelligence.LocalCenter(world, actor) is not { } center ||
                intelligence.Commissions.Values.Any(assignment => assignment.CenterId == center.Id &&
                    ExplorationIntelligence.Now(world) - assignment.AcceptedAt < intelligence.Policy.FreshnessSeconds) ||
                world.Time?.MarketOrders is not { } market ||
                market.Settings.Rules.Venues.FirstOrDefault(venue => MarketOrders.IsAtVenue(world, actor, venue)) is not { } local ||
                market.Knowledge.GetValueOrDefault(actor.Id)?.GetValueOrDefault(local.Id + ":" + weapon) is not { } quote ||
                quote.ObservedAt != MarketOrders.Now(world) ||
                ExplorationIntelligence.CommissionTarget(world, center.Id) is null)
                return null;
            long available = Inventory.Balance(world, actor.Id, "spirit-stone");
            return quote.Asks.Any(ask => ask.Price > available && ask.Price <= limit)
                ? ExplorationIntelligence.Intent(world, actor, source, ActionKind.AcceptExplorationCommission,
                    center.Id, "intelligence", reason: "看見需要的武器但預算不足，先承接所在地的調查工作。")
                : null;
        }

        var equip = new ActionIntent($"market-equipment:{actor.Id}:{world.NextSequence}", actor.Id,
            actor.Id, weapon, 1, 0, source, ActionKind.EquipWeapon, "裝備自有武器，供已選擇的戰鬥目標使用。");
        return ActionValidator.Validate(world, equip) is null ? equip : null;
    }

    internal static ActionIntent? BuyAvailableMaterial(WorldState world, CharacterState actor, DecisionSource source,
        string item, long quantity, long unitLimit, bool postBid = false)
    {
        if (unitLimit <= 0 || world.Time?.MarketOrders is not { } market || !MarketOrders.Tradable(world, item) ||
            market.Settings.Rules.Venues.FirstOrDefault(venue => MarketOrders.IsAtVenue(world, actor, venue)) is not { } local ||
            market.Orders.Values.Any(order => order.OwnerId == actor.Id && order.VenueId == local.Id &&
                order.ResourceId == item && order.Side == MarketOrderSide.Buy && order.Phase is MarketOrderPhase.Open or MarketOrderPhase.Submitting))
            return null;
        long cash = Inventory.Balance(world, actor.Id, "spirit-stone");
        var ask = MarketOrders.Observe(world, actor.Id, local.Id, item)?.Asks.FirstOrDefault(offer =>
            offer.Price > 0 && offer.Price <= Math.Min(unitLimit, cash));
        if (ask is null && !postBid) return null;
        long price = ask?.Price ?? Math.Min(Math.Min(unitLimit, cash),
            checked((long)decimal.Ceiling(MarketOrders.Reference(world, local.Id, item))));
        if (price <= 0) return null;
        var buy = new ActionIntent($"work-material:{actor.Id}:{world.NextSequence}", actor.Id, local.Id, item,
            Math.Min(Math.Min(quantity, ask?.Quantity ?? quantity), cash / price), 0, source, ActionKind.PlaceMarketBuy,
            ask is null ? "按料理收益可支付的價格掛單收購缺少的材料。" : "以現地可成交的報價補齊本輪材料。", LimitPrice: price);
        return ActionValidator.Validate(world, buy) is null ? buy : null;
    }

    internal static ActionIntent? SectHerbOrder(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (source != DecisionSource.Npc || actor.Position != OrganizationPosition.Leader || actor.Hostile ||
            actor.Health <= 0 || world.SectFacilities is not { } sect || actor.OrganizationId != sect.OrganizationId ||
            world.Time?.MarketOrders is not { Settings.Rules: { DemoSectHerbSales: true, DemoSurplusBidRatio: decimal ratio } } market)
            return null;
        const string herbs = "herb";
        long available = MarketOrders.SellableStock(world, sect.OrganizationId, herbs);
        if (available <= 0) return null;
        var here = market.Settings.Rules.Venues.FirstOrDefault(venue => MarketOrders.IsAtVenue(world, actor, venue));
        var local = here ?? market.Settings.Rules.Venues.FirstOrDefault(venue => venue.RegionId == actor.RegionId && venue.LocationId == "town");
        if (local is null) return null;
        long now = MarketOrders.Now(world);
        if (market.Orders.Values.Any(order => order.OwnerId == sect.OrganizationId &&
            order.VenueId == local.Id && order.ResourceId == herbs && order.Side == MarketOrderSide.Sell &&
            order.Phase is MarketOrderPhase.Open or MarketOrderPhase.Submitting))
            return null;
        if (here is null)
            return DemoMarketTransport.SectHerbMarketVisit(world, actor, source, market, local, available);
        decimal minimum = MarketOrders.Reference(world, local.Id, herbs) * ratio;
        var bid = market.Orders.Values.Where(order => order.OwnerId != sect.OrganizationId && order.VenueId == local.Id &&
            order.ResourceId == herbs && order.Side == MarketOrderSide.Buy && order.Phase == MarketOrderPhase.Open &&
            order.ExpiresAt > now && order.LimitPrice >= minimum)
            .OrderByDescending(order => order.LimitPrice).ThenBy(order => order.Sequence).FirstOrDefault();
        if (bid is null || minimum <= 0)
        {
            DemoMarketTransport.RememberSectHerbSurvey(world, actor, market, local);
            return null;
        }
        var intent = new ActionIntent($"sect-herb-surplus:{actor.Id}:{world.NextSequence}", actor.Id, local.Id, herbs,
            Math.Min(available, bid.Remaining), 0, source, ActionKind.PlaceMarketSell,
            "依現地有資金的掛單出售宗門自有藥材，保留兌換庫存", OrganizationId: sect.OrganizationId, LimitPrice: bid.LimitPrice);
        if (ActionValidator.Validate(world, intent) is not null) return null;
        MarketOrders.Observe(world, actor.Id, local.Id, herbs);
        return intent;
    }

    internal static ActionIntent? RestockHerbs(WorldState w,CharacterState actor,DecisionSource source)
    {
        if (actor.TestProfession!=TestProfession.None || actor.Hostile || actor.Health<=0 ||
            w.HexMap?.Regional is not {Frontier:not null} topology || w.Time?.MarketOrders is not {} market) return null;
        var region=topology.Regions.SingleOrDefault(r=>r.Id==actor.RegionId);
        if (region is null || (region.Id == topology.Regions[0].Id && w.SectFacilities is not null)) return null;
        var position=HexNavigation.Position(w.HexMap,actor);
        bool usesIntelligence = w.ExplorationIntelligence is not null;
        if (!usesIntelligence && position != region.Town && position != region.Resource) return null;
        var previous=market.Fills.LastOrDefault(fill=>fill.ResourceId=="herb" && fill.VenueId==region.MarketOwner &&
            market.Orders[fill.SellOrderId].OwnerId==actor.Id);
        var observed = market.Knowledge.GetValueOrDefault(actor.Id)?.GetValueOrDefault(region.MarketOwner + ":herb");
        var rules = market.Settings.Rules;
        bool eligibleSupplier = rules.DemoSurplusBidRatio.HasValue && actor.OrganizationId is null &&
            actor.Aspiration == Aspiration.Wealth && source == DecisionSource.Npc && actor.Health >= 50;
        if (previous is null && !eligibleSupplier) return null;
        bool savingsMet = Inventory.Balance(w, actor.Id, "spirit-stone") >= actor.DesiredStones;
        bool voluntarySupply = savingsMet && eligibleSupplier &&
            rules.DemoContinueTradeAfterSavings && rules.DemoOrdinaryHerbHaul;
        long reserve = voluntarySupply && actor.Health < 80 && actor.LifeSkills is not null
            ? w.LifeSkillRules?.TreatmentHerbs ?? 0
            : 0;
        long herbs=Inventory.Balance(w,actor.Id,"herb");
        ActionIntent? Travel(HexCoord destination,string reason) =>
            usesIntelligence
                ? ExplorationIntelligence.Travel(w, actor, source, destination, reason)
                : new($"herb-trip:{actor.Id}:{w.NextSequence}", actor.Id, destination.ToString(), "travel", 1, 0,
                    source, ActionKind.Travel, reason);
        var gather = new ActionIntent($"herb-restock:{actor.Id}:{w.NextSequence}", actor.Id, "grove", "herb", 1, 0,
            source, ActionKind.Gather, "採集本區實有藥材，補足上次交貨量");
        ActionIntent? SeekHerbs() => ExplorationIntelligence.HerbCandidates(w, actor, source)
            .FirstOrDefault(intent => ActionValidator.Validate(w, intent) is null);
        if(position==region.Resource)
        {
            if (previous is null && observed is null) return null;
            bool quoteStillUseful = !voluntarySupply && previous is not null ||
                observed is not null && observed.ExpiresAt > MarketOrders.Now(w) &&
                rules.DemoSurplusBidRatio is { } ratio && FairHerbQuote(observed, ratio);
            long target = voluntarySupply ? reserve + 1 : previous?.Quantity ?? 1;
            if (quoteStillUseful && herbs < target && ActionValidator.Validate(w, gather) is null) return gather;
            if (herbs > 0) return Travel(region.Town, "攜帶已採的藥材返回市集");
            bool depleted = usesIntelligence
                ? ExplorationIntelligence.Known(w, actor.Id, position, IntelligenceField.Herbs) is { Amount: 0 }
                : Inventory.Balance(w, region.ResourceOwner, "herb") == 0;
            return !quoteStillUseful || depleted
                ? Travel(region.Town, !quoteStillUseful ? "所見買單已失效，返回市集" : "本區藥材已耗盡，返回市集")
                : null;
        }
        if (usesIntelligence && position != region.Town)
        {
            if (observed is null && previous is null) return null;
            if (herbs > reserve) return Travel(region.Town, "沿已知路線運送藥材回市集。");
            return previous is not null || observed!.ExpiresAt > MarketOrders.Now(w)
                ? SeekHerbs()
                : Travel(region.Town, "藥材報價已過期，回原市集更新所知需求。");
        }
        if(actor.DemoLocationId!="town" || herbs>reserve || savingsMet && !voluntarySupply ||
            !market.Orders.Values.Any(o=>o.VenueId==region.MarketOwner && o.Side==MarketOrderSide.Buy &&
                o.ResourceId=="herb" && o.Phase==MarketOrderPhase.Open && o.ExpiresAt>MarketOrders.Now(w) && o.OwnerId!=actor.Id))
            return null;
        if ((previous is null || voluntarySupply) && !CanStartHerbSupply(w, market, actor, region)) return null;
        if (usesIntelligence) return SeekHerbs();
        return ActionValidator.ValidateForTravel(w, gather) is null
            ? Travel(region.Resource, "已在本地市集看見藥草需求，前往本區藥地補貨")
            : null;
    }

    private static bool CanStartHerbSupply(WorldState world, MarketOrderState market, CharacterState actor, WorldRegion region)
    {
        var venue = market.Settings.Rules.Venues.SingleOrDefault(item => item.Id == region.MarketOwner);
        string target = region.Resource.ToString();
        bool OnSupplyTrip(ActionIntent intent) => intent.TargetId == target && intent.Id.StartsWith("herb-trip:", StringComparison.Ordinal);
        if (venue is null || !MarketOrders.IsAtVenue(world, actor, venue) ||
            world.Pending.Any(item => OnSupplyTrip(item.Intent)) || world.Scheduled.Any(item => OnSupplyTrip(item.Intent)))
            return false;
        var quote = MarketOrders.Observe(world, actor.Id, venue.Id, "herb");
        return quote is not null && FairHerbQuote(quote, market.Settings.Rules.DemoSurplusBidRatio!.Value);
    }
    private static bool FairHerbQuote(KnownOrderBook quote, decimal ratio) =>
        quote.ReferencePrice > 0 && quote.Bids.Any(bid => bid.Price >= quote.ReferencePrice * ratio);

    internal static ActionIntent? LocalPatientPurchase(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (world.HexMap?.Regional?.Frontier is null || world.LifeSystem is null || world.Time?.MarketOrders is not { } market ||
            market.Settings.Rules.DemoPatientPurchaseHealth is not int purchaseHealth ||
            actor is not { TestProfession: TestProfession.None, SeverelyInjured: false, Hostile: false, Health: > 0, LifeSkills: not null } ||
            actor.Health > purchaseHealth || Inventory.Balance(world, actor.Id, "ointment") > 0 ||
            market.Settings.Rules.Venues.FirstOrDefault(venue => MarketOrders.IsAtVenue(world, actor, venue)) is not { } local)
            return null;
        long cash = Inventory.Balance(world, actor.Id, "spirit-stone");
        if (cash <= 0 || market.Orders.Values.Any(order => order.OwnerId == actor.Id && order.ResourceId == "ointment" &&
            order.Side == MarketOrderSide.Buy && order.Phase is MarketOrderPhase.Open or MarketOrderPhase.Submitting))
            return null;

        long now = MarketOrders.Now(world);
        decimal affordable = Math.Min(cash, MarketOrders.Reference(world, local.Id, "ointment"));
        var ask = market.Orders.Values.Where(order => order.VenueId == local.Id && order.ResourceId == "ointment" &&
            order.Side == MarketOrderSide.Sell && order.Phase == MarketOrderPhase.Open &&
            order.ExpiresAt > now && order.OwnerId != actor.Id && order.LimitPrice <= affordable)
            .OrderBy(order => order.LimitPrice).ThenBy(order => order.Sequence).FirstOrDefault();
        if (ask is null) return null;
        var intent = new ActionIntent($"patient-ointment:{actor.Id}:{world.NextSequence}", actor.Id, local.Id, "ointment", 1, 0,
            source, ActionKind.PlaceMarketBuy, "依現有掛單購買一份自用藥膏", LimitPrice: ask.LimitPrice);
        return ActionValidator.Validate(world, intent) is null ? intent : null;
    }

    internal static ActionIntent? LocalMaterialOrder(WorldState w, CharacterState actor, DecisionSource source, bool observe = true)
    {
        if (w.HexMap?.Regional?.Frontier is null || w.Time?.MarketOrders is not { } market ||
            w.LifeSystem is not { } life || actor.Health <= 0 || actor.Hostile) return null;
        if (actor.TestProfession is not (TestProfession.Pharmacist or TestProfession.Physician or TestProfession.Smith) &&
            market.Orders.Count==0) return null;
        var venue=market.Settings.Rules.Venues.FirstOrDefault(v=>MarketOrders.IsAtVenue(w,actor,v));
        if (venue is null) return null;
        if (observe) DemoMarketTransport.RememberHerbBid(w, actor, source, market, venue);
        var skill = DemoMarketTransport.ProductionSkill(actor);
        var materials = DemoMarketTransport.MaterialRequirements(w, actor, life);
        long cash=Inventory.Balance(w,actor.Id,"spirit-stone");
        if (observe && materials.Count > 0) DemoMarketTransport.RememberSurvey(w, actor, market, venue, materials);
        bool HasAffordableAsk(string resource, long budget) => market.Orders.Values.Any(order =>
            order.VenueId == venue.Id && order.ResourceId == resource && order.Side == MarketOrderSide.Sell &&
            order.Phase == MarketOrderPhase.Open && order.ExpiresAt > MarketOrders.Now(w) &&
            order.OwnerId != actor.Id && order.LimitPrice <= budget);
        foreach (var (item,needed) in materials.OrderBy(pair=>pair.Key,StringComparer.Ordinal))
        {
            long shortage=needed-Inventory.Balance(w,actor.Id,item);
            if (shortage<=0 || !market.Settings.BasePrices.ContainsKey(item)) continue;
            long price=checked((long)decimal.Ceiling(MarketOrders.Reference(w,venue.Id,item)));
            if (price <= 0) continue;
            if (item == "iron-material" && actor.TestProfession == TestProfession.Smith &&
                life.Recipes.SingleOrDefault(recipe => recipe.Id == "refine-iron") is { } refine &&
                refine.Inputs.TryGetValue("mineral", out long oreUnits))
            {
                if (Inventory.Balance(w, actor.Id, "mineral") >= oreUnits)
                {
                    var processing = new ActionIntent($"smith-owned-ore:{actor.Id}:{w.NextSequence}", actor.Id, actor.Id,
                        refine.Id, 1, 0, source, ActionKind.CraftLifeItem);
                    if (ActionValidator.Validate(w, processing) is null) continue;
                }
                else if (actor.DemoLocationId == refine.RequiredLocation &&
                    !HasAffordableAsk(item, Math.Min(price, cash)) &&
                    BuySettlementOre(w, actor, source) is { } localOre)
                    return localOre;
            }
            if (item == "mineral" && w.SettlementDailyEconomy?.Mines is not null &&
                !HasAffordableAsk(item, Math.Min(price, cash)))
            {
                var localOre = BuySettlementOre(w, actor, source);
                if (localOre is not null) return localOre;
                if (cash < price && BarterForMaterial(w, actor, source, item, materials) is { } oreBarter)
                    return oreBarter;
                continue;
            }
            if (cash < price)
            {
                long now = MarketOrders.Now(w);
                var lowAsk = market.Orders.Values.Where(order => order.VenueId == venue.Id && order.ResourceId == item &&
                    order.Side == MarketOrderSide.Sell && order.Phase == MarketOrderPhase.Open && order.ExpiresAt > now &&
                    order.OwnerId != actor.Id && order.LimitPrice <= cash)
                    .OrderBy(order => order.LimitPrice).ThenBy(order => order.Sequence).FirstOrDefault();
                if (lowAsk is null)
                {
                    if (BarterForMaterial(w, actor, source, item, materials) is { } barter) return barter;
                    continue;
                }
                price = lowAsk.LimitPrice;
                shortage = Math.Min(shortage, lowAsk.Remaining);
            }
            var order=Offer(ActionKind.PlaceMarketBuy,item,Math.Min(shortage,cash/price),price,"為本業預備一批材料");
            if (order is not null) return order;
        }
        bool needsCash = cash < actor.DesiredStones;
        decimal? surplusBidRatio = market.Settings.Rules.DemoSurplusBidRatio;
        if (market.Settings.Rules.DemoContinueTradeAfterSavings &&
            DemoMarketTransport.OwnedHerbReserve(w, actor, source, market) is { } herbReserve)
            materials.TryAdd("herb", herbReserve);
        if (w.ExplorationIntelligence is not null && market.Settings.Rules.DemoOrdinaryHerbHaul &&
            source == DecisionSource.Npc && !actor.Hostile && !actor.SeverelyInjured &&
            actor.TestProfession == TestProfession.None)
        {
            long reserve = Math.Max(w.LifeSkillRules?.TreatmentHerbs ?? 0, InventoryGoal.MinimumHeld(actor, "herb"));
            if (Inventory.Balance(w, actor.Id, "herb") > reserve)
                materials.TryAdd("herb", reserve);
        }
        if (DemoSmallGameDecisions.VoluntaryHideReserve(w, actor, source, market) is { } hideReserve &&
            Inventory.Balance(w, actor.Id, DemoWildHuntingActions.Hide) > 0)
            materials.TryAdd(DemoWildHuntingActions.Hide, hideReserve);
        int? pharmacyReserve = skill == LifeSkillKind.Pharmacy ? market.Settings.Rules.DemoMedicineOfferReserve : null;
        bool mayListSpareMedicine = market.Settings.Rules.DemoPharmacistSurplusListings &&
            source == DecisionSource.Npc && actor.TestProfession == TestProfession.Pharmacist && pharmacyReserve is not null;
        if (!needsCash && !mayListSpareMedicine && (materials.Count == 0 || surplusBidRatio is null)) return null;
        foreach (var bid in market.Orders.Values.Where(o=>o.VenueId==venue.Id && o.Side==MarketOrderSide.Buy &&
                     o.Phase==MarketOrderPhase.Open && o.ExpiresAt>MarketOrders.Now(w) && o.OwnerId!=actor.Id)
                     .OrderByDescending(o=>o.LimitPrice).ThenBy(o=>o.Sequence))
        {
            bool residentMedicine = actor.TestProfession == TestProfession.None && bid.ResourceId == "ointment";
            if (!residentMedicine && !(surplusBidRatio is not null && materials.ContainsKey(bid.ResourceId)) &&
                !life.Recipes.Any(recipe => !recipe.ManualOnly &&
                    (recipe.Inputs.ContainsKey(bid.ResourceId) || recipe.Skill == skill && recipe.Output == bid.ResourceId))) continue;
            long reserve = residentMedicine ? 1 : materials.GetValueOrDefault(bid.ResourceId);
            if (bid.ResourceId == "herb" && market.Settings.Rules.DemoContinueTradeAfterSavings &&
                actor is { TestProfession: TestProfession.None, LifeSkills: not null, Health: < 80 })
                reserve = Math.Max(reserve, w.LifeSkillRules?.TreatmentHerbs ?? 0);
            reserve = Math.Max(reserve, InventoryGoal.MinimumHeld(actor, bid.ResourceId));
            long surplus = Inventory.Balance(w, actor.Id, bid.ResourceId) - reserve;
            if (surplus<=0) continue;
            if (!needsCash && (surplusBidRatio is not decimal ratio || !materials.ContainsKey(bid.ResourceId) ||
                bid.LimitPrice < MarketOrders.Reference(w, venue.Id, bid.ResourceId) * ratio)) continue;
            var order=Offer(ActionKind.PlaceMarketSell,bid.ResourceId,Math.Min(surplus,bid.Remaining),bid.LimitPrice,"出售自用以外材料以滿足當地買單");
            if (order is not null)
            {
                if (observe && surplusBidRatio is not null && materials.ContainsKey(bid.ResourceId))
                    MarketOrders.Observe(w, actor.Id, venue.Id, bid.ResourceId);
                return order;
            }
        }
        if ((needsCash || mayListSpareMedicine) && pharmacyReserve is int medicineReserve &&
            market.Settings.BasePrices.ContainsKey("ointment") &&
            life.Recipes.FirstOrDefault(recipe => recipe.Skill == skill && recipe.Output == "ointment") is { } medicineRecipe)
        {
            long stock = Inventory.Balance(w, actor.Id, "ointment") -
                Math.Max(medicineReserve, InventoryGoal.MinimumHeld(actor, "ointment"));
            if (stock > 0)
            {
                int? interval = market.Settings.Rules.DemoMedicineOfferIntervalDays;
                var prior = interval.HasValue ? PreviousMedicineListing() : null;
                if (prior is not null)
                {
                    long intervalSeconds = (long)interval!.Value * w.Time!.Rules.TicksPerDay * DiscreteTime.SecondsPerStep(w);
                    if (MarketOrders.Now(w) - prior.CreatedAt < intervalSeconds) return null;
                }
                long price = checked((long)decimal.Ceiling(MarketOrders.Reference(w, venue.Id, "ointment")));
                bool reprice = market.Settings.Rules.DemoMedicineReprice && prior is { Phase: MarketOrderPhase.Expired };
                if (!needsCash || reprice)
                {
                    long? floor = MedicineReplacementFloor(w, venue.Id, medicineRecipe, price);
                    if (!needsCash && floor is null) return null;
                    if (reprice) price = Math.Clamp(prior!.LimitPrice - 1, floor ?? price, price);
                }
                if (!needsCash) stock = 1;
                return Offer(ActionKind.PlaceMarketSell, "ointment", stock, price, "掛售可交付的餘藥，籌措本業資金並保留自用。",
                    interval.HasValue ? MedicineListingPrefix : "material-order:");
            }
        }
        return null;

        MarketOrder? PreviousMedicineListing() => market.Orders.Values
            .Where(order => order.ActorId == actor.Id && order.VenueId == venue.Id && order.ResourceId == "ointment" &&
                order.Side == MarketOrderSide.Sell && order.Id.StartsWith(MedicineListingPrefix, StringComparison.Ordinal))
            .MaxBy(order => order.Sequence);

        ActionIntent? Offer(ActionKind kind,string item,long quantity,long price,string reason,string prefix="material-order:")
        {
            var side=kind==ActionKind.PlaceMarketBuy ? MarketOrderSide.Buy : MarketOrderSide.Sell;
            if (market.Orders.Values.Any(o=>o.OwnerId==actor.Id && o.VenueId==venue.Id && o.ResourceId==item &&
                    o.Side==side && o.Phase is MarketOrderPhase.Open or MarketOrderPhase.Submitting)) return null;
            var intent=new ActionIntent($"{prefix}{actor.Id}:{w.NextSequence}",actor.Id,venue.Id,item,quantity,0,source,kind,reason,LimitPrice:price);
            return ActionValidator.Validate(w,intent) is null ? intent : null;
        }
    }

    private static long? MedicineReplacementFloor(WorldState world, string venueId, LifeRecipe recipe, long reference)
    {
        decimal replacementCost = 0;
        foreach (var (ingredient, units) in recipe.Inputs)
        {
            decimal quote = MarketOrders.Reference(world, venueId, ingredient);
            if (quote <= 0 || units > (reference - replacementCost) / quote) return null;
            replacementCost += units * quote;
        }
        return Math.Max(1, (long)decimal.Ceiling(replacementCost));
    }
    private static ActionIntent? BuySettlementOre(WorldState world, CharacterState actor, DecisionSource source)
    {
        var map = world.HexMap!;
        var position = HexNavigation.Position(map, actor);
        foreach (var site in SceneSites.At(world, position))
        {
            var settlement = world.Settlements.SingleOrDefault(town => town.SiteId == site.Id);
            if (settlement is null) continue;
            var intent = new ActionIntent($"ore-shop:{actor.Id}:{world.NextSequence}", actor.Id, settlement.Id,
                "mineral", 1, 0, source, ActionKind.SettlementBuy, "向同地聚落購買已有庫存的礦料。");
            if (ActionValidator.Validate(world, intent) is null) return intent;
        }
        return null;
    }

    private static ActionIntent? BarterForMaterial(WorldState world, CharacterState actor, DecisionSource source,
        string item, IReadOnlyDictionary<string, long> reserves)
    {
        if (source != DecisionSource.Npc || world.SettlementRules is not { BarterEnabled: true } rules ||
            rules.Prices.SingleOrDefault(price => price.Item == item) is not { Sell: > 0 } requested)
            return null;
        var map = world.HexMap!;
        var position = HexNavigation.Position(map, actor);
        var offers = rules.Prices.Where(price => price.Item != item && price.Buy > 0 && price.Item is not
                ("food" or "spirit-stone" or "spirit-crystal" or "contribution" or "pill"))
            .Select(price =>
            {
                long reserve = Math.Max(reserves.GetValueOrDefault(price.Item), InventoryGoal.MinimumHeld(actor, price.Item));
                if (price.Item == "ointment")
                    reserve = Math.Max(reserve, world.Time!.MarketOrders?.Settings.Rules.DemoMedicineOfferReserve ?? 1);
                long payment = (requested.Sell - 1) / price.Buy + 1;
                return (price.Item, Payment: payment, Value: (Int128)payment * price.Buy,
                    Surplus: Inventory.Balance(world, actor.Id, price.Item) - reserve);
            })
            .Where(offer => offer.Surplus >= offer.Payment)
            .OrderBy(offer => offer.Value).ThenBy(offer => offer.Payment).ThenBy(offer => offer.Item, StringComparer.Ordinal)
            .ToArray();
        foreach (var site in SceneSites.At(world, position))
        {
            var settlement = world.Settlements.SingleOrDefault(town => town.SiteId == site.Id);
            if (settlement is null) continue;
            foreach (var offer in offers)
            foreach (var shop in settlement.Buildings.Where(building => building.Kind == SettlementBuildingKind.Shop)
                .OrderBy(building => building.Id, StringComparer.Ordinal))
            {
                var intent = new ActionIntent($"trade-material-barter:{actor.Id}:{world.NextSequence}", actor.Id,
                    settlement.Id, item, 1, 0, source, ActionKind.SettlementBarter, "現金不足時，以自用保留之外的實物換取一份缺料。",
                    SettlementShopId: shop.Id)
                {
                    BarterPayment = new(offer.Item, offer.Payment)
                };
                if (ActionValidator.Validate(world, intent) is null) return intent;
            }
        }
        return null;
    }

    internal static ScoredAction? Map(WorldState w,CharacterState actor,ScoredAction candidate)
    {
        var i=candidate.Intent;
        if(w.Time?.MarketOrders is not {} m||i.Kind is not (ActionKind.Buy or ActionKind.Sell))return candidate;
        var venue=m.Settings.Rules.Venues.FirstOrDefault(v=>MarketOrders.IsAtVenue(w,actor,v));
        if(venue is null||!MarketOrders.Tradable(w,i.ResourceId))return null;
        if(m.Orders.Values.Any(o=>o.OwnerId==actor.Id&&o.VenueId==venue.Id&&o.ResourceId==i.ResourceId&&o.Side==(i.Kind==ActionKind.Buy?MarketOrderSide.Buy:MarketOrderSide.Sell)&&o.Phase is MarketOrderPhase.Open or MarketOrderPhase.Submitting))
            return null;
        var book=MarketOrders.Observe(w,actor.Id,venue.Id,i.ResourceId)!;
        long price=i.Kind==ActionKind.Buy?book.Asks.FirstOrDefault()?.Price??checked((long)decimal.Ceiling(book.ReferencePrice)):book.Bids.FirstOrDefault()?.Price??checked((long)decimal.Floor(book.ReferencePrice));
        if (price <= 0) return null;
        return candidate with {Intent=i with {TargetId=venue.Id,Kind=i.Kind==ActionKind.Buy?ActionKind.PlaceMarketBuy:ActionKind.PlaceMarketSell,LimitPrice=price,DurationTicks=0,MissionId=null,Plan=null},Reason=candidate.Reason+"；依本地公開訂單簿掛限價單"};
    }
}
