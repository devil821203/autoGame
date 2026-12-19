using Cultivation.Domain;
using System.Globalization;

namespace Cultivation.Simulation;

public static partial class ExplorationIntelligence
{
    internal static IEnumerable<ActionIntent> Candidates(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (world.ExplorationIntelligence is not { } state || world.HexMap is not { } map || actor.HexPosition is not { } here)
            yield break;
        long now = Now(world);
        if (state.Commissions.TryGetValue(actor.Id, out var assignment) && now - assignment.AcceptedAt < state.Policy.FreshnessSeconds &&
            world.Settlements.FirstOrDefault(item => item.Id == assignment.CenterId) is { } commissioningCenter &&
            map.Sites.FirstOrDefault(site => site.Id == commissioningCenter.SiteId) is { } commissioningSite)
        {
            IntelligenceObservation? OwnObservation(IntelligenceField field) =>
                Known(world, actor.Id, assignment.Target, field) is { } fact &&
                fact.Observer == actor.Id && fact.ObservedAt >= assignment.AcceptedAt ? fact : null;
            var food = OwnObservation(IntelligenceField.Food);
            bool surveyed = OwnObservation(IntelligenceField.Herbs) is not null || food is { Amount: > 0 } ||
                food is not null && OwnObservation(IntelligenceField.Wildlife) is not null;
            if (!surveyed && here == assignment.Target)
                yield return Intent(world, actor, source, ActionKind.SurveyIntelligence, here.ToString(),
                    (food is null ? IntelligenceField.Food : IntelligenceField.Wildlife).ToString(),
                    reason: "抵達委託地塊，實地調查補給或野生動物。");
            else if (surveyed && here == commissioningSite.Anchor)
            {
                foreach (var report in Reports(world, actor, commissioningCenter.Id).Where(report =>
                             report.Cell == assignment.Target && CommissionField(report.Field))
                             .OrderByDescending(report => OwnObservation(report.Field) is { } fact &&
                                 (fact.Amount > 0 || fact.SmallGame > 0)).ThenBy(report => report.Version))
                    yield return Intent(world, actor, source, ActionKind.ReportIntelligence, commissioningCenter.Id,
                        report.Version.ToString(CultureInfo.InvariantCulture), report.Reward, "提交委託所需的親自調查結果。");
            }
            else if (Travel(world, actor, source, surveyed ? commissioningSite.Anchor : assignment.Target,
                         surveyed ? "返回任務中心回報實地發現。" : "前往已承接的探索委託區域。") is { } trip)
                yield return trip;
            yield break;
        }

        bool reportWhileExploring = ControlsOwnSchedule(world, actor, source) && actor.DemoRole?.Id == "wanderer" &&
            actor.AutonomousPriorities?.Any(priority =>
                (priority.Category is AutonomousActionCategory.Trade or AutonomousActionCategory.Exploration) && !priority.Enabled) != true;
        bool seekingReport = reportWhileExploring && (Inventory.Balance(world, actor.Id, "spirit-stone") < actor.DesiredStones ||
            !state.Receipts.Any(receipt => receipt.ActorId == actor.Id && receipt.Report));
        var local = LocalCenter(world, actor);
        if (local is not null && (source == DecisionSource.Npc || reportWhileExploring))
        {
            foreach (var report in Reports(world, actor, local.Id).Take(1))
                yield return Intent(world, actor, source, ActionKind.ReportIntelligence, local.Id,
                    report.Version.ToString(CultureInfo.InvariantCulture), report.Reward, "將探索途中實際取得的見聞回報任務中心。");
        }
        else if (seekingReport &&
                 state.People.GetValueOrDefault(actor.Id)?.Values.Any(reference =>
                     reference.Source == IntelligenceSource.Direct && state.Observations[reference.ObservationId - 1] is { } fact &&
                     fact.Observer == actor.Id && (fact.Amount > 0 || fact.SmallGame > 0) && !IsStale(world, fact) &&
                     !state.Receipts.Any(receipt => receipt.Report && receipt.ObservationId == fact.Id)) == true)
        {
            foreach (var settlement in Known(world, actor.Id, IntelligenceField.Geography)
                         .Where(fact => fact.Geography?.SiteKind is SiteKind.Village or SiteKind.Town or SiteKind.City)
                         .OrderBy(fact => fact.Cell.DistanceTo(here)).ThenBy(fact => fact.Id))
                if (TravelToward(world, actor, source, settlement.Cell, "將有價值的親自調查帶到本人已知的聚落。") is { } trip)
                {
                    yield return trip;
                    break;
                }
        }
        else if (seekingReport)
        {
            foreach (var terrain in Known(world, actor.Id, IntelligenceField.Geography)
                         .Where(fact => fact.Cell.DistanceTo(here) <= PlayerSight && fact.Geography is
                             { Forest: true, Mountain: false, Terrain: not (HexTerrain.Ocean or HexTerrain.Lake), SiteName: null })
                         .OrderBy(fact => fact.Cell.DistanceTo(here)).ThenBy(fact => fact.Id))
            {
                var field = NeedsSurvey(terrain.Cell, IntelligenceField.Wildlife) ? IntelligenceField.Wildlife :
                    NeedsSurvey(terrain.Cell, IntelligenceField.Food) ? IntelligenceField.Food : (IntelligenceField?)null;
                if (field is null) continue;
                if (terrain.Cell == here)
                    yield return Intent(world, actor, source, ActionKind.SurveyIntelligence, here.ToString(), field.Value.ToString(),
                        reason: "按探索策略調查已抵達的野地，取得能向聚落回報的實際見聞。");
                else if (Travel(world, actor, source, terrain.Cell, "前往本人已看見但還未調查的附近林地。") is { } surveyTrip)
                    yield return surveyTrip;
            }

            bool NeedsSurvey(HexCoord cell, IntelligenceField field) =>
                Known(world, actor.Id, cell, field) is not { } current || IsStale(world, current);
        }

        if (ControlsOwnSchedule(world, actor, source) && actor.DemoRole?.Id == "mortal" &&
            actor.AutonomousPriorities?.Any(priority => priority.Category == AutonomousActionCategory.Work && !priority.Enabled) != true &&
            now >= DiscreteTime.SecondsPerStep(world) * world.Time!.Rules.TicksPerDay &&
            (Inventory.Balance(world, actor.Id, "spirit-stone") < actor.DesiredStones ||
                !state.Receipts.Any(receipt => receipt.ActorId == actor.Id && receipt.Report && receipt.Commission)) &&
            local is not null && CommissionTarget(world, local.Id) is not null)
            yield return Intent(world, actor, source, ActionKind.AcceptExplorationCommission, local.Id,
                "intelligence", reason: "按工作策略承接所在地的有償調查，完成後向任務中心請款。");
    }

    internal static IEnumerable<ActionIntent> FoodCandidates(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (actor.HexPosition is not { } here) yield break;
        var current = Known(world, actor.Id, here, IntelligenceField.Food);
        var wildlife = Known(world, actor.Id, here, IntelligenceField.Wildlife);
        var geography = Known(world, actor.Id, here, IntelligenceField.Geography)?.Geography;
        if (current is { Amount: > 0 } && !IsStale(world, current))
            yield return Intent(world, actor, source, ActionKind.GatherWildFood, here.ToString(), "food",
                reason: "依近期實地情報採集當地糧食。");
        if (wildlife is { SmallGame: > 0 } && !IsStale(world, wildlife))
            yield return Intent(world, actor, source, ActionKind.HuntSmallGame, here.ToString(), "food",
                reason: "依近期實地情報在當地狩獵。");
        if (geography is { SiteName: null, Mountain: false, Terrain: not (HexTerrain.Ocean or HexTerrain.Lake) } &&
            (current is null || IsStale(world, current)))
            yield return Intent(world, actor, source, ActionKind.SurveyIntelligence, here.ToString(), nameof(IntelligenceField.Food),
                reason: "實地查明目前能否取得糧食，不先猜測存量。");

        if (geography is { SiteName: null, Mountain: false, Terrain: not (HexTerrain.Ocean or HexTerrain.Lake) } &&
            (wildlife is null || IsStale(world, wildlife)))
            yield return Intent(world, actor, source, ActionKind.SurveyIntelligence, here.ToString(), nameof(IntelligenceField.Wildlife),
                reason: "在當前地塊查找小型獵物與活動跡象。");

        var food = Known(world, actor.Id, IntelligenceField.Food).Where(fact => fact.Amount > 0)
            .Concat(Known(world, actor.Id, IntelligenceField.Wildlife).Where(fact => fact.SmallGame > 0))
            .Where(fact => fact.Cell != here && !IsStale(world, fact))
            .OrderBy(fact => here.DistanceTo(fact.Cell)).ThenBy(fact => fact.Id).ToArray();
        foreach (var fact in food)
            if (Travel(world, actor, source, fact.Cell, "依本人掌握的近期糧食情報前往查找食材。") is { } trip)
                yield return trip;

        if (food.Length == 0 && (PurchaseCandidate(world, actor, source, IntelligenceField.Wildlife,
                "缺少糧食線索，向本鎮任務中心查詢狩獵情報。") ??
            PurchaseCandidate(world, actor, source, IntelligenceField.Food,
                "缺少糧食線索，向本鎮任務中心查詢付費情報。")) is { } purchase)
            yield return purchase;

        var destinations = Known(world, actor.Id, IntelligenceField.Geography).Where(fact => fact.Cell != here &&
            fact.Geography is { Mountain: false, Terrain: not (HexTerrain.Ocean or HexTerrain.Lake) });
        foreach (var place in destinations.Where(place => place.Geography?.SiteKind is SiteKind.Town or SiteKind.City or SiteKind.Village)
                     .OrderBy(place => here.DistanceTo(place.Cell)).ThenBy(place => place.Id))
            if (!HexTravelKnowledge.HasArrived(world, actor.Id, place.Cell) &&
                Travel(world, actor, source, place.Cell, "本地供給不足，前往已知聚落詢問補給。") is { } trip) yield return trip;

        foreach (var frontier in destinations.Where(place => place.Geography?.SiteName is null && place.Cell.IsAdjacentTo(here) &&
                     Known(world, actor.Id, place.Cell, IntelligenceField.Food) is null).OrderBy(place => place.Id))
            if (Travel(world, actor, source, frontier.Cell, "欠缺資源情報，探索已觀察地形的相鄰地塊。") is { } trip)
                yield return trip;
    }

    internal static ActionIntent? PurchaseCandidate(WorldState world, CharacterState actor, DecisionSource source,
        IntelligenceField field, string reason)
    {
        if (source != DecisionSource.Npc && !ControlsOwnSchedule(world, actor, source) ||
            world.ExplorationIntelligence is not { } state ||
            LocalCenter(world, actor) is not { } center) return null;
        long now = Now(world);
        long balance = Inventory.Balance(world, actor.Id, "spirit-stone");
        var quote = Catalog(world, actor, center.Id).FirstOrDefault(entry => entry.Field == field && !entry.AlreadyKnown &&
            entry.Price <= balance && now - entry.ObservedAt < state.Policy.FreshnessSeconds);
        return quote is null ? null : Intent(world, actor, source, ActionKind.AcquireIntelligence, center.Id,
            quote.Version.ToString(CultureInfo.InvariantCulture), quote.Price, reason);
    }

    private static bool ControlsOwnSchedule(WorldState world, CharacterState actor, DecisionSource source) =>
        source == DecisionSource.Player && world.PlayerAutoSchedule && actor.Id == world.ControlledCharacterId;

    internal static IEnumerable<ActionIntent> HerbCandidates(WorldState world, CharacterState actor, DecisionSource source,
        bool exploreWithoutLead = true)
    {
        if (actor.HexPosition is not { } here || world.HexMap is not { } map) yield break;
        // A sighting records the stock, while public gathering access follows the existing regional rules.
        bool CanGatherAt(HexCoord cell) => !TravelActions.RequiresGatheringAssignment(world, RegionGeometry.At(map, cell)?.Id);
        foreach (var fact in Known(world, actor.Id, IntelligenceField.Herbs)
                     .Where(fact => fact.Amount > 0 && !IsStale(world, fact) && CanGatherAt(fact.Cell))
                     .OrderBy(fact => here.DistanceTo(fact.Cell)).ThenBy(fact => fact.Id))
        {
            if (fact.Cell == here)
                yield return Intent(world, actor, source, ActionKind.Gather, "grove", "herb",
                    reason: "依本人所見在當地採集所需藥材。");
            else if (TravelToward(world, actor, source, fact.Cell, "沿已知路線前往有近期藥材情報且可採取的地點。") is { } trip)
                yield return trip;
        }
        if (PurchaseCandidate(world, actor, source, IntelligenceField.Herbs, "目前缺藥材，查詢本地任務中心的近況。") is { } purchase)
            yield return purchase;

        var forests = Known(world, actor.Id, IntelligenceField.Geography)
                     .Where(fact => CanGatherAt(fact.Cell) && fact.Geography is { Forest: true, Mountain: false } &&
                         (Known(world, actor.Id, fact.Cell, IntelligenceField.Herbs) is not { } known ||
                          IsStale(world, known)))
                     .OrderByDescending(fact => fact.Geography!.HerbGroveLandmark)
                     .ThenBy(fact => here.DistanceTo(fact.Cell)).ThenBy(fact => fact.Id);
        const string trailReason = "沿親眼看到的藥林步道前往尚未調查的路段，實地確認藥材。";
        foreach (var terrain in forests.Where(fact => fact.Geography!.HerbGroveLandmark))
            if (ExploreForest(terrain) is { } landmark) yield return landmark;
        if (CanGatherAt(here) && ExploreFrontier(world, actor, source, trailReason, preferHerbTrail: true) is { } trail)
            yield return trail;
        foreach (var terrain in forests.Where(fact => !fact.Geography!.HerbGroveLandmark))
            if (ExploreForest(terrain) is { } forest) yield return forest;
        if (exploreWithoutLead &&
            ExploreFrontier(world, actor, source, "既有見聞沒有可用藥地，沿已知道路探索尚未觀察的鄰地。") is { } frontier)
            yield return frontier;

        ActionIntent? ExploreForest(IntelligenceObservation terrain)
        {
            if (terrain.Cell == here)
                return Intent(world, actor, source, ActionKind.SurveyIntelligence, here.ToString(), nameof(IntelligenceField.Herbs),
                    reason: "在已抵達的林地調查是否有工作需要的藥材。");
            return Travel(world, actor, source, terrain.Cell, "缺藥時前往已觀察、尚無近期藥材情報的林地調查。");
        }
    }

    internal static ActionIntent? ExploreFrontier(WorldState world, CharacterState actor, DecisionSource source, string reason,
        bool preferHerbTrail = false)
    {
        if (actor.HexPosition is not { } here || world.HexMap is not { } map) return null;
        var geography = Known(world, actor.Id, IntelligenceField.Geography).ToArray();
        var knownCells = geography.Select(fact => fact.Cell).ToHashSet();
        var publishedCells = PublishedPositions(map.Tiles);
        var passable = geography.Where(fact => CanWalk(fact.Geography)).Select(fact => fact.Cell).ToHashSet();
        var dangerous = Known(world, actor.Id, IntelligenceField.Wildlife)
            .Where(fact => fact.Amount > 0 && !IsStale(world, fact) && fact.Cell != here)
            .Select(fact => fact.Cell).ToHashSet();
        var edges = geography.Where(fact => fact.Cell != here &&
            (!preferHerbTrail || fact.Geography?.HerbGroveTrail == true) &&
            fact.Cell.Neighbors().Any(neighbor => publishedCells.ContainsKey(neighbor) && !knownCells.Contains(neighbor) &&
                RegionGeometry.Allows(map, fact.Cell, neighbor))).ToArray();
        if (edges.Length == 0) return null;
        if (dangerous.Count > 0)
        {
            var safe = passable.Where(cell => !dangerous.Contains(cell)).ToHashSet();
            if (ReachableEdge(safe) is { } safeTrip) return safeTrip;
        }
        return ReachableEdge(passable);

        ActionIntent? ReachableEdge(IReadOnlySet<HexCoord> ground)
        {
            var distance = new Dictionary<HexCoord, int>();
            RouteTree(here, ground, (from, to) => RegionGeometry.Allows(map, from, to), distance);
            // Rank by reachable route length so each move advances toward the same frontier until new information arrives.
            foreach (var edge in edges.Where(fact => distance.ContainsKey(fact.Cell))
                         .OrderByDescending(fact => fact.Geography!.HasRoad).ThenBy(fact => distance[fact.Cell]).ThenBy(fact => fact.Id))
                if (Travel(world, actor, source, edge.Cell, reason) is { } trip) return trip;
            return null;
        }
    }

    internal static ActionIntent? SpecialistProcurement(WorldState world, CharacterState actor, DecisionSource source, WorldSpatialIndex spatial)
    {
        if (world.ExplorationIntelligence is null || source != DecisionSource.Npc && !ControlsOwnSchedule(world, actor, source) ||
            world.LifeSystem is not { } life || actor.HexPosition is not { } here)
            return null;
        if (actor.TestProfession == TestProfession.Smith)
            return OreCandidates(world, actor, source, life, spatial).FirstOrDefault(intent => ActionValidator.Validate(world, intent) is null);
        if (actor.TestProfession is not (TestProfession.Pharmacist or TestProfession.Physician)) return null;
        var materials = DemoMarketTransport.MaterialRequirements(world, actor, life);
        long outlinedNeed = materials.GetValueOrDefault("herb");
        if (outlinedNeed <= 0) return null;
        long held = Inventory.Balance(world, actor.Id, "herb");
        var center = LocalCenter(world, actor);
        bool hasLocalDuty = center is not null && DemoMarketTransport.LocalDuty(world, actor, source);
        if (held < outlinedNeed)
        {
            if (center is not null)
            {
                var buy = Intent(world, actor, source, ActionKind.SettlementBuy, center.Id, "herb",
                    reason: "向所在地商舖補足診療或製藥的藥材。");
                if (ActionValidator.Validate(world, buy) is null) return buy;
            }
            if (SpecialistMarketSupply(world, actor, source, here, "herb", outlinedNeed - held, !hasLocalDuty) is { } supply)
                return supply;
            return HerbCandidates(world, actor, source, exploreWithoutLead: false).FirstOrDefault(intent =>
                (!hasLocalDuty || intent.Kind != ActionKind.Travel) && ActionValidator.Validate(world, intent) is null);
        }
        if (actor.TestProfession == TestProfession.Physician && SpecialistMarketSupply(world, actor, source, here,
                "ointment", materials.GetValueOrDefault("ointment") - Inventory.Balance(world, actor.Id, "ointment"), !hasLocalDuty) is { } treatmentSupply)
            return treatmentSupply;
        if (ReturnToWork(world, actor, source, here, spatial) is { } returnTrip) return returnTrip;
        if (center is not null || Known(world, actor.Id, here, IntelligenceField.Herbs) is null) return null;

        foreach (var town in Known(world, actor.Id, IntelligenceField.Geography)
                     .Where(fact => fact.Geography?.SiteKind is SiteKind.Town or SiteKind.City or SiteKind.Village)
                     .OrderBy(fact => here.DistanceTo(fact.Cell)).ThenBy(fact => fact.Id))
            if (TravelToward(world, actor, source, town.Cell, "把已備妥的藥材帶回可用的工作與交易地點。") is { } trip &&
                ActionValidator.Validate(world, trip) is null) return trip;
        return null;
    }

    private static IEnumerable<ActionIntent> OreCandidates(WorldState world, CharacterState actor, DecisionSource source, LifeSystemState life,
        WorldSpatialIndex spatial)
    {
        if (actor.HexPosition is not { } here || life.Recipes.FirstOrDefault(recipe => recipe.Id == "refine-iron") is not { } refinement ||
            !LifeActions.MeetsRecipeSkill(world, actor, refinement) ||
            !refinement.Inputs.TryGetValue("mineral", out long required)) yield break;
        long outputTarget = Math.Max(refinement.DesiredStock ?? 0,
            DemoMarketTransport.MaterialRequirements(world, actor, life).GetValueOrDefault(refinement.Output));
        if (outputTarget > 0 && Inventory.Balance(world, actor.Id, refinement.Output) >= outputTarget) yield break;
        var ore = Known(world, actor.Id, here, IntelligenceField.Ore);
        long shortage = required - Inventory.Balance(world, actor.Id, "mineral");
        if (shortage <= 0)
        {
            if (ReturnToWork(world, actor, source, here, spatial) is { } returnTrip) yield return returnTrip;
            yield break;
        }
        if (LocalCenter(world, actor) is { } center)
        {
            if (ore is null || IsStale(world, ore))
                yield return Intent(world, actor, source, ActionKind.SurveyIntelligence, here.ToString(), nameof(IntelligenceField.Ore),
                    reason: "熔煉缺少礦料，向現地商舖查詢實際存量。");
            if (ore is { Amount: > 0 } && !IsStale(world, ore))
                yield return new($"smith-known-ore:{actor.Id}:{world.NextSequence}", actor.Id, center.Id, "mineral",
                    Math.Min(shortage, ore.Amount.Value), 0, source, ActionKind.SettlementBuy, "購買本人查見可供熔煉的礦料。");
            if (PurchaseCandidate(world, actor, source, IntelligenceField.Ore, "熔煉材料不足，向任務中心詢問礦料商情。") is { } lead)
                yield return lead;
        }
        if (SpecialistMarketSupply(world, actor, source, here, "mineral", shortage, allowTravel: true) is { } supply)
            yield return supply;
        foreach (var fact in Known(world, actor.Id, IntelligenceField.Ore).Where(fact => fact.Cell != here &&
                     fact.Amount > 0 && !IsStale(world, fact)).OrderBy(fact => here.DistanceTo(fact.Cell)).ThenBy(fact => fact.Id))
            if (TravelToward(world, actor, source, fact.Cell, "前往本人有礦料情報的聚落補足熔煉材料。") is { } trip)
                yield return trip;

        foreach (var market in Known(world, actor.Id, IntelligenceField.Geography)
                     .Where(fact => fact.Cell != here && fact.Geography is { TerrainOnly: false, SiteKind: SiteKind.Town or SiteKind.City } &&
                         (Known(world, actor.Id, fact.Cell, IntelligenceField.Ore) is not { } quote || IsStale(world, quote)))
                     .OrderBy(fact => here.DistanceTo(fact.Cell)).ThenBy(fact => fact.Id))
            if (TravelToward(world, actor, source, market.Cell, "缺礦時到本人已知的市集查問近期存量。") is { } surveyTrip)
                yield return surveyTrip;
    }

    private static ActionIntent? SpecialistMarketSupply(WorldState world, CharacterState actor, DecisionSource source,
        HexCoord here, string item, long shortage, bool allowTravel)
    {
        if (shortage <= 0 || world.Time?.MarketOrders is not { } market || world.HexMap?.Regional is not { } topology ||
            !market.Settings.BasePrices.TryGetValue(item, out long unitLimit) || unitLimit <= 0)
            return null;
        var local = MarketOrderDecisions.BuyAvailableMaterial(world, actor, source, item, shortage, unitLimit);
        if (local is not null || !allowTravel || !market.Knowledge.TryGetValue(actor.Id, out var known)) return local;

        long now = MarketOrders.Now(world);
        long budget = Inventory.Balance(world, actor.Id, "spirit-stone") - InventoryGoal.MinimumHeld(actor, "spirit-stone");
        foreach (var quote in known.Values.Where(quote => quote.ResourceId == item &&
                     quote.Asks.Any(ask => ask.Quantity > 0 && ask.Price > 0 && ask.Price <= Math.Min(unitLimit, budget)))
                     .OrderByDescending(quote => quote.ObservedAt).ThenBy(quote => quote.VenueId, StringComparer.Ordinal))
        {
            var region = topology.Regions.FirstOrDefault(region => region.Id == quote.RegionId && region.MarketOwner == quote.VenueId);
            if (region is null || region.Town == here || Known(world, actor.Id, region.Town, IntelligenceField.Geography) is null) continue;
            long expires = quote.ExpiresAt;
            if (region.Id != actor.RegionId)
            {
                if (market.Settings.Rules.DemoCrossRegionQuoteTicks is not int travelTicks) continue;
                // CrossRegionExpiresAt tracks bids. A seller's historical ask is a lead to recheck at the market.
                long travelWindow = (long)travelTicks * DiscreteTime.SecondsPerStep(world);
                expires = quote.ObservedAt + Math.Min(expires - quote.ObservedAt, travelWindow);
            }
            long minimumTime = (long)here.DistanceTo(region.Town) * DiscreteTime.SecondsPerStep(world) + MarketOrders.Duration(world);
            if (expires - now <= minimumTime) continue;
            if (TravelToward(world, actor, source, region.Town, $"前往本人曾查到可負擔供應的市集（{item}）。") is { } trip &&
                ActionValidator.Validate(world, trip) is null) return trip;
        }

        // An unfilled order can justify asking at another known market, without assuming that it has stock.
        if (budget < unitLimit || market.Settings.Rules.DemoCrossRegionQuoteTicks is null ||
            !market.Orders.Values.Any(order => order.OwnerId == actor.Id && order.ResourceId == item &&
                order.Side == MarketOrderSide.Buy && order.Phase == MarketOrderPhase.Expired && order.Remaining > 0))
            return null;
        foreach (var region in topology.Regions.Where(region => region.Town != here &&
                     Known(world, actor.Id, region.Town, IntelligenceField.Geography) is not null &&
                     (!known.TryGetValue(region.MarketOwner + ":" + item, out var quote) || quote.ExpiresAt <= now))
                     .OrderBy(region => here.DistanceTo(region.Town)).ThenBy(region => region.Id, StringComparer.Ordinal))
            if (TravelToward(world, actor, source, region.Town, $"補貨訂單到期，前往已知市集詢問供應（{item}）。") is { } inquiry &&
                ActionValidator.Validate(world, inquiry) is null) return inquiry;
        return null;
    }

    private static ActionIntent? ReturnToWork(WorldState world, CharacterState actor, DecisionSource source, HexCoord here, WorldSpatialIndex spatial)
    {
        if (spatial.LastPaidWorkplace(actor.Id) is not { } workplace || workplace == here ||
            Known(world, actor.Id, workplace, IntelligenceField.Geography) is null)
            return null;
        return TravelToward(world, actor, source, workplace, "帶補妥的材料返回上次完成有償工作的地點。") is { } trip &&
            ActionValidator.Validate(world, trip) is null ? trip : null;
    }

    internal static ActionIntent? TravelToward(WorldState world, CharacterState actor, DecisionSource source,
        HexCoord destination, string reason)
    {
        if (Travel(world, actor, source, destination, reason) is { } trip) return trip;
        if (world.HexMap is not { } map || actor.HexPosition is not { } here || here == destination) return null;
        var local = Known(world, actor.Id, IntelligenceField.Geography).ToDictionary(fact => fact.Cell);
        var reachable = RouteTree(here, local.Values.Where(fact => CanWalk(fact.Geography)).Select(fact => fact.Cell).ToHashSet(),
            (from, to) => RegionGeometry.Allows(map, from, to));
        var dangerous = Known(world, actor.Id, IntelligenceField.Wildlife)
            .Where(fact => fact.Amount > 0 && !IsStale(world, fact)).Select(fact => fact.Cell).ToHashSet();
        var published = PublishedPositions(map.Tiles);
        foreach (var boundary in reachable.Keys.Where(cell => cell != here && !dangerous.Contains(cell) &&
                     cell.Neighbors().Any(neighbor => published.ContainsKey(neighbor) && !local.ContainsKey(neighbor)))
                     .OrderBy(cell => cell.DistanceTo(destination)).ThenByDescending(cell => local[cell].Geography?.HasRoad == true)
                     .ThenBy(cell => cell.Q).ThenBy(cell => cell.R))
            if (Travel(world, actor, source, boundary, reason + " 先探查通往目的地的已知前沿。") is { } explore)
                return explore;
        return null;
    }

    internal static ActionIntent? Travel(WorldState world, CharacterState actor, DecisionSource source, HexCoord destination, string reason)
    {
        if (world.HexMap is not { } map || actor.HexPosition is not { } here || destination == here) return null;
        var known = Known(world, actor.Id, IntelligenceField.Geography).Where(fact => CanWalk(fact.Geography))
            .Select(fact => fact.Cell).ToHashSet();
        known.Add(here);
        if (destination.IsAdjacentTo(here)) known.Add(destination);
        var hazards = Known(world, actor.Id, IntelligenceField.Wildlife).Where(fact => fact.Amount > 0 &&
            !IsStale(world, fact) && fact.Cell != here && fact.Cell != destination).Select(fact => fact.Cell).ToHashSet();
        if (hazards.Count > 0)
        {
            var safer = known.Where(cell => !hazards.Contains(cell)).ToHashSet();
            if (NextStep(safer) is { } detour)
                return Move(detour, reason + " 改走已知路線，避開近期觀察到的危險。");
        }
        return NextStep(known) is { } step ? Move(step, reason) : null;

        HexCoord? NextStep(IReadOnlySet<HexCoord> passable)
        {
            var tree = RouteTree(here, passable, (from, to) => RegionGeometry.Allows(map, from, to));
            if (!tree.TryGetValue(destination, out var previous)) return null;
            var waypoint = destination;
            while (previous != here)
            {
                waypoint = previous;
                previous = tree[waypoint];
            }
            int burden = DemoTravelLoad.For(world, actor)?.Burden?.StepTicks ?? 0;
            return HexTravelKnowledge.Waypoint(map, here, waypoint, passable, burden);
        }

        ActionIntent Move(HexCoord step, string detail) =>
            new($"intel-travel:{actor.Id}:{world.NextSequence}:{step}", actor.Id, step.ToString(), "travel", 1, 0,
                source, ActionKind.Travel, detail);
    }
}
