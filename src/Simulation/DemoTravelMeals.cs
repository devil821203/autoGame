using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class DemoTravelMeals
{
    private const string Food = "food";

    internal static ActionIntent? LocalProvision(WorldState world, CharacterState actor, ActionIntent travel, bool allowDetour = true,
        HexNavigation.DurationEstimator? estimator = null)
    {
        if (travel.Kind != ActionKind.Travel || world.Time?.TravelRations is not { } meals ||
            world.HexMap is not { } map)
            return null;

        var here = HexNavigation.Position(map, actor);
        if (RegionGeometry.Resolve(map, actor, travel.TargetId) is not { } destination || here == destination)
            return null;

        var load = DemoTravelLoad.For(world, actor);
        if (load is { Overloaded: true }) return null;
        int burdenTicks = load?.Burden?.StepTicks ?? 0;
        var routes = estimator ?? new HexNavigation.DurationEstimator(map);
        var path = routes.Path(here, destination, burdenTicks);
        if (path is not { Count: > 0 }) return null;

        long purchase = meals.Needed(actor.Id, path.Count) - Inventory.Balance(world, actor.Id, Food);
        if (purchase <= 0 || !HexTravelKnowledge.KnowsRoute(world, actor.Id, here, path)) return null;

        bool CanCarry(decimal addedWeight) => load is not { } carrying || map.TravelLoadRules is not { } rules ||
            carrying.Weight + addedWeight <= carrying.Limit &&
            (carrying.Burden is not null || carrying.Weight + addedWeight < rules.BurdenWeight);
        int foodWeight = map.TravelLoadRules?.ItemWeight.GetValueOrDefault(Food) ?? 0;
        var site = map.Sites.FirstOrDefault(item => item.Anchor == here && world.Settlements.Any(town => town.SiteId == item.Id));
        var settlement = site is null ? null : world.Settlements.SingleOrDefault(town => town.SiteId == site.Id);
        var trade = settlement is not null
            ? new ActionIntent(travel.Id + ":rations", actor.Id, settlement.Id, Food, purchase, 0, travel.Source,
                ActionKind.SettlementBuy, $"為前往 {destination} 的已知道路購買口糧。")
            : null;
        var provision = BuyRations(trade);
        if (provision is null)
        {
            var forage = new ActionIntent(travel.Id + ":ration-forage", actor.Id, here.ToString(), Food, 1, 0, travel.Source,
                ActionKind.GatherWildFood, $"為前往 {destination} 的已知道路採集野生口糧。");
            provision = CanCarry(foodWeight) && DemoForageActions.Validate(world, forage) is null ? forage : null;
        }
        if (provision is null && map.DemoWildHunting is { } wildlife &&
            map.Tiles.FirstOrDefault(tile => tile.Coord == here) is { } ground)
        {
            int hideWeight = map.TravelLoadRules?.ItemWeight.GetValueOrDefault("beast-hide") ?? 0;
            var hunt = new ActionIntent(travel.Id + ":ration-hunt", actor.Id, here.ToString(), Food, 1, 0, travel.Source,
                ActionKind.HuntSmallGame, $"為前往 {destination} 的已知道路就地狩獵口糧。");
            if (CanCarry(foodWeight + DemoWildHuntingActions.HideYield(wildlife.Rules, ground) * hideWeight) &&
                DemoWildHuntingActions.Validate(world, hunt) is null) provision = hunt;
        }

        string? detour = null;
        if (provision is null && allowDetour && meals.Rules.MaximumDetourSteps > 0 && CanCarry(foodWeight) &&
            world.SettlementRules?.Prices.SingleOrDefault(price => price.Item == Food) is { } foodPrice &&
            CanAffordDetour(foodPrice.Sell))
        {
            var stop = Detour(world, map, routes, actor, here, destination, path.Count, burdenTicks, meals.Rules.MaximumDetourSteps);
            if (stop is { } market)
            {
                detour = market.SettlementId;
                provision = new(travel.Id + ":ration-detour", actor.Id, market.Cell.ToString(), "travel", 1, 0, travel.Source,
                    ActionKind.Travel, "先繞到附近已知的聚落補充口糧。");
            }
        }
        if (provision is null) return null;
        var retained = world.Plans.SingleOrDefault(plan => plan.ActorId == actor.Id && plan.ExpiresTick > world.Clock.Tick);
        List<ActionKind> steps = detour is null
            ? [provision.Kind, ActionKind.Travel, .. retained?.Steps ?? []]
            : [ActionKind.Travel, ActionKind.SettlementBuy, ActionKind.Travel, .. retained?.Steps ?? []];
        var plan = new NpcPlan(actor.Id, retained?.Goal ?? "補給後旅行",
            steps, retained?.ExpiresTick ?? checked(world.Clock.Tick + world.Rules.PlanLifetimeTicks),
            retained?.MissionId, retained?.ObservedHerbPrice, retained?.ObservedPillPrice)
        {
            ResumeTravelTarget = destination.ToString(),
            RationDetourSettlementId = detour
        };
        return provision with { Plan = plan };

        ActionIntent? BuyRations(ActionIntent? request)
        {
            if (request is null) return null;
            if (CanBuy(request)) return request;

            var single = request with { Quantity = 1 };
            if (request.Quantity == 1 || !CanBuy(single)) return null;

            long affordable = 1;
            long unavailable = request.Quantity;
            while (unavailable - affordable > 1)
            {
                long quantity = affordable + (unavailable - affordable) / 2;
                if (CanBuy(request with { Quantity = quantity })) affordable = quantity;
                else unavailable = quantity;
            }
            return request with { Quantity = affordable };
        }

        bool CanBuy(ActionIntent request) => CanCarry((decimal)request.Quantity * foodWeight) &&
            InventoryCapacity.CanReceive(world, actor.Id, Food, request.Quantity) &&
            SettlementActions.Validate(world, request, actor) is null;

        bool CanAffordDetour(long price)
        {
            long cash = Inventory.Balance(world, actor.Id, "spirit-stone");
            return cash >= price && !ActionValidator.WouldSpendPersonalSavings(actor, cash, price);
        }
    }

    private static (string SettlementId, HexCoord Cell)? Detour(WorldState world, HexMapState map,
        HexNavigation.DurationEstimator routes, CharacterState actor, HexCoord origin, HexCoord destination, int directSteps,
        int burdenTicks, int maximumDetour)
    {
        (string SettlementId, HexCoord Cell)? selected = null;
        int bestSteps = directSteps + maximumDetour + 1;
        foreach (var settlement in world.Settlements.OrderBy(town => town.Id, StringComparer.Ordinal))
        {
            var stop = map.Sites.Single(site => site.Id == settlement.SiteId).Anchor;
            if (stop == origin || stop == destination || origin.DistanceTo(stop) > maximumDetour + 1 ||
                origin.DistanceTo(stop) + stop.DistanceTo(destination) >= bestSteps)
                continue;
            var outward = routes.Path(origin, stop, burdenTicks);
            var onward = routes.Path(stop, destination, burdenTicks);
            if (outward is not { Count: > 0 } || onward is not { Count: > 0 } ||
                outward.Count + onward.Count >= bestSteps ||
                !HexTravelKnowledge.KnowsRoute(world, actor.Id, origin, outward) ||
                !HexTravelKnowledge.KnowsRoute(world, actor.Id, origin, onward) ||
                !HexTravelKnowledge.KnowsRoute(world, actor.Id, stop, onward))
                continue;
            bestSteps = outward.Count + onward.Count;
            selected = (settlement.Id, stop);
        }
        return selected;
    }

    internal static ActionIntent? Resume(WorldState world, CharacterState actor, DecisionSource source, NpcPlan plan,
        HexNavigation.DurationEstimator? estimator = null)
    {
        if (plan.ExpiresTick <= world.Clock.Tick ||
            world.HexMap is not { } map || plan.ResumeTravelTarget is not { } target ||
            RegionGeometry.Resolve(map, actor, target) is not { } destination)
            return null;

        var load = DemoTravelLoad.For(world, actor);
        var here = HexNavigation.Position(map, actor);
        if (here == destination) return null;
        var routes = estimator ?? new HexNavigation.DurationEstimator(map);
        var path = routes.Path(here, destination, load?.Burden?.StepTicks ?? 0);
        if (path is not { Count: > 0 } || !HexTravelKnowledge.KnowsRoute(world, actor.Id, here, path)) return null;
        var trip = new ActionIntent($"provisioned-trip:{actor.Id}:{world.Clock.Tick}", actor.Id, destination.ToString(), "travel", 1, 0,
            source, ActionKind.Travel, "補給行動結束，續走原定路線。", plan);
        if (plan.Steps[0] == ActionKind.Travel && plan.RationDetourSettlementId is null) return trip;
        if (plan.Steps[0] != ActionKind.SettlementBuy || plan.RationDetourSettlementId is not { } detour) return null;

        var purchase = LocalProvision(world, actor, trip, allowDetour: false, estimator: routes);
        if (purchase is { Kind: ActionKind.SettlementBuy } && purchase.TargetId == detour)
            return purchase with { Plan = plan };
        return trip with { Plan = plan with { Steps = plan.Steps.Skip(1).ToList(), RationDetourSettlementId = null } };
    }

    internal static bool ValidContinuation(WorldState world, NpcPlan plan) =>
        plan.ResumeTravelTarget is not { } target ? plan.RationDetourSettlementId is null : world.Time?.TravelRations is { } meals &&
        world.HexMap is { } map && HexNavigation.Resolve(map, target)?.ToString() == target &&
        (plan.RationDetourSettlementId is { } settlement
            ? meals.Rules.MaximumDetourSteps > 0 && world.Settlements.Any(town => town.Id == settlement) &&
                (plan.Steps is [ActionKind.Travel, ActionKind.SettlementBuy, ActionKind.Travel, ..]
                    or [ActionKind.SettlementBuy, ActionKind.Travel, ..])
            : plan.Steps is [ActionKind.Travel, ..]
                or [ActionKind.SettlementBuy or ActionKind.HuntSmallGame or ActionKind.GatherWildFood, ActionKind.Travel, ..]);

    internal static bool MatchesDetour(WorldState world, ActionIntent intent)
    {
        if (intent.Plan?.RationDetourSettlementId is not { } id) return true;
        var settlement = world.Settlements.Single(town => town.Id == id);
        return intent.Kind == ActionKind.SettlementBuy
            ? intent.TargetId == id && intent.ResourceId == Food
            : intent.Kind == ActionKind.Travel &&
                intent.TargetId == world.HexMap!.Sites.Single(site => site.Id == settlement.SiteId).Anchor.ToString();
    }

    internal static CharacterState CompleteStep(WorldState world, CharacterState actor, ActionIntent journey)
    {
        if (world.Time?.TravelRations is not { } meals) return actor;
        var rules = meals.Rules;
        var prior = meals.Progress.GetValueOrDefault(actor.Id) ?? new DemoTravelRationProgress(0, 0);
        if (prior.Steps + 1 < rules.StepsPerRation)
        {
            meals.Progress[actor.Id] = prior with { Steps = prior.Steps + 1 };
            return actor;
        }

        if (Inventory.Balance(world, actor.Id, Food) >= 1)
        {
            if (prior.MissedMeals == 0) meals.Progress.Remove(actor.Id);
            else meals.Progress[actor.Id] = prior with { Steps = 0 };
            ActionExecutor.Transfer(world, journey with { ResourceId = Food }, actor.Id, "consumed", "TravelRationConsumed");
            ActionExecutor.Emit(world, journey.Id, "TravelRationConsumed", actor.Id);
            return actor;
        }

        meals.Progress[actor.Id] = new(0, checked(prior.MissedMeals + 1));
        ActionExecutor.Emit(world, journey.Id, "TravelRationMissed", actor.Id);
        actor = DemoMindsetActions.ApplyCost(world, actor, journey.Id, rules.HungryMindset);
        var stamina = actor.Stamina;
        if (stamina is not null)
        {
            int remaining = Math.Max(0, stamina.Current - rules.HungryStamina);
            stamina = stamina with { Current = remaining, Unconscious = stamina.Unconscious || remaining == 0,
                Resting = stamina.Resting || remaining == 0 };
        }
        return actor with
        {
            Health = actor.Health == 0 ? 0 : Math.Max(1, actor.Health - rules.HungryHealth),
            Stamina = stamina
        };
    }

    internal static void Validate(WorldState world)
    {
        if (world.Time?.TravelRations is not { } meals) return;
        meals.Rules.Validate();
        if (world.HexMap is null || !world.Items.Any(item => item.Id == "food") || meals.Progress is null ||
            meals.Progress.Any(pair => pair.Value is null || pair.Value.Steps < 0 || pair.Value.Steps >= meals.Rules.StepsPerRation ||
                pair.Value.MissedMeals < 0 || !world.Characters.Any(actor => actor.Id == pair.Key)))
            throw new InvalidDataException("Invalid travel ration progress");
    }
}
