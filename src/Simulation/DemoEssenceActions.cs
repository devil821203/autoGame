using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class DemoEssenceActions
{
    internal static string? Validate(WorldState world, CharacterState actor, ActionIntent intent)
    {
        if (world.Time?.DemoEssence is not { } rules || !rules.Food.ContainsKey(intent.ResourceId) ||
            intent.TargetId != actor.Id || intent.Quantity != 1 || intent.DurationTicks != 0 ||
            intent.MissionId is not null || intent.OrganizationId is not null)
            return "沒有可食用的物品或食用行動無效。";
        if (Inventory.Balance(world, actor.Id, intent.ResourceId) < 1) return "背包沒有這項食物。";
        return rules.Current(actor) >= rules.Maximum ? "精元已滿。" : null;
    }

    internal static void Eat(WorldState world, ActionIntent intent)
    {
        var rules = world.Time!.DemoEssence!;
        int index = world.Characters.FindIndex(person => person.Id == intent.ActorId);
        var actor = world.Characters[index];
        int gained = Math.Min(rules.Maximum - rules.Current(actor), rules.Food[intent.ResourceId]);
        var active = DemoActiveMeal.At(world, actor);
        var effect = rules.Effects.GetValueOrDefault(intent.ResourceId);
        if (effect is not null && (active is null || effect.TrainingSpeed > active.Effect.TrainingSpeed ||
            effect.TrainingSpeed == active.Effect.TrainingSpeed && effect.ConversionEfficiency >= active.Effect.ConversionEfficiency))
            active = new(intent.ResourceId, checked((world.Time.DiscreteEvents?.WorldTime ?? 0) + effect.Seconds), effect);
        world.Characters[index] = actor with
        {
            DemoEssence = rules.Current(actor) + gained,
            DemoEnjoyment = Math.Min(100, actor.DemoEnjoyment + (effect?.Enjoyment ?? 0)),
            DemoMeal = active
        };
        ActionExecutor.Transfer(world, intent, actor.Id, "consumed", "FoodEaten");
        string name = world.Items.Single(item => item.Id == intent.ResourceId).Name;
        ActionExecutor.Emit(world, intent.Id, "FoodEaten", $"{actor.Id}:食用{name}，精元 +{gained}");
        EventDecisions.Request(world, actor.Id, DecisionTrigger.StateChanged);
    }

    internal static IEnumerable<ActionIntent> Replenish(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (world.Time?.DemoEssence is not { } rules || actor.MortalCultivation is not { Stage: CultivationStage.Mortal } ||
            rules.Current(actor) >= rules.TrainingCost || actor.AutonomousPriorities?.Any(priority =>
                (priority.Category is AutonomousActionCategory.Cultivation or AutonomousActionCategory.Survival) && !priority.Enabled) == true)
            yield break;

        foreach (var recipe in world.LifeSystem?.Recipes.Where(recipe => recipe.Skill == LifeSkillKind.Cooking &&
                     Inventory.Balance(world, actor.Id, recipe.Output) == 0 &&
                     recipe.CookingGrades?.Any(grade => Inventory.Balance(world, actor.Id, grade.ItemId) > 0) != true) ?? [])
            yield return Intent(ActionKind.CraftLifeItem, actor.Id, recipe.Id, "精元不足，將現有食材製作成料理。");

        foreach (var item in rules.Food.OrderByDescending(item => Benefit(item.Key))
                     .ThenBy(item => item.Key, StringComparer.Ordinal))
            if (Inventory.Balance(world, actor.Id, item.Key) > 0)
                yield return Intent(ActionKind.EatFood, actor.Id, item.Key, "精元不足，食用背包內的食物。");

        if (world.HexMap is not { } map) yield break;
        var here = HexNavigation.Position(map, actor);
        foreach (var site in map.Sites.Where(site => site.Anchor == here))
            if (world.Settlements.SingleOrDefault(settlement => settlement.SiteId == site.Id) is { } settlement)
                foreach (var quote in (world.SettlementRules?.Prices ?? []).Where(quote => rules.Food.ContainsKey(quote.Item))
                             .OrderByDescending(quote => actor.FoodPreference == DemoFoodPreference.Economy
                                 ? Benefit(quote.Item) / quote.Sell : Benefit(quote.Item)).ThenBy(quote => quote.Sell))
                    yield return Intent(ActionKind.SettlementBuy, settlement.Id, quote.Item, "精元不足，向所在地商舖購買食物。");

        if (world.ExplorationIntelligence is not null)
        {
            foreach (var candidate in ExplorationIntelligence.FoodCandidates(world, actor, source)) yield return candidate;
            yield break;
        }

        yield return Intent(ActionKind.GatherWildFood, here.ToString(), "food", "精元不足，在當前地塊尋找可食用食物。");
        yield return Intent(ActionKind.HuntSmallGame, here.ToString(), DemoWildHuntingActions.Resource, "精元不足，在當前地塊狩獵食材。");

        int radius = source == DecisionSource.Player ? 3 : 1;
        var nearby = map.Tiles.Where(tile => here.DistanceTo(tile.Coord) <= radius).ToArray();
        var known = nearby.Select(tile => tile.Coord).ToHashSet();
        int burden = DemoTravelLoad.For(world, actor)?.Burden?.StepTicks ?? 0;
        foreach (var tile in nearby.Where(tile => tile.Coord != here && (tile.Forest || source == DecisionSource.Player))
                     .OrderBy(tile => here.DistanceTo(tile.Coord)).ThenBy(tile => tile.Coord.Q).ThenBy(tile => tile.Coord.R))
        {
            if (DemoForageActions.RemainingAt(world, tile) is not > 0 ||
                HexTravelKnowledge.Waypoint(map, here, tile.Coord, known, burden) is not { } waypoint || waypoint == here)
                continue;
            yield return Intent(ActionKind.Travel, waypoint.ToString(), "travel", "前往可見且有可採食物的野地補充精元。");
        }

        if (source == DecisionSource.Player && Inventory.Balance(world, actor.Id, "spirit-stone") > 0)
            foreach (var site in map.Sites.Where(site => site.Anchor != here && known.Contains(site.Anchor) &&
                         site.Kind is SiteKind.Village or SiteKind.Town or SiteKind.City)
                     .OrderBy(site => here.DistanceTo(site.Anchor)).ThenBy(site => site.Id, StringComparer.Ordinal))
            {
                if (HexTravelKnowledge.HasArrived(world, actor.Id, site.Anchor) ||
                    HexTravelKnowledge.Waypoint(map, here, site.Anchor, known, burden) is not { } waypoint || waypoint == here)
                    continue;
                yield return Intent(ActionKind.Travel, waypoint.ToString(), "travel", $"本地缺糧，前往已知聚落「{site.Name}」查找補給。");
            }

        ActionIntent Intent(ActionKind kind, string target, string item, string reason) =>
            new($"essence:{actor.Id}:{world.NextSequence}:{kind}:{target}:{item}", actor.Id, target, item, 1, 0, source, kind, reason);

        decimal Benefit(string item)
        {
            int effective = Math.Min(rules.Maximum - rules.Current(actor), rules.Food[item]);
            return actor.FoodPreference == DemoFoodPreference.TrainingMeal &&
                rules.Effects.GetValueOrDefault(item) is { } effect
                ? effective * effect.TrainingSpeed * effect.ConversionEfficiency + rules.Maximum
                : effective;
        }
    }

    internal static ActionIntent? SellSurplus(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (world.Time?.DemoEssence is not { } rules || actor.LifeSkills is not { CookingExperience: > 0 } ||
            world.HexMap is not { } map) return null;
        var here = HexNavigation.Position(map, actor);
        var site = map.Sites.FirstOrDefault(site => site.Anchor == here && site.Kind is SiteKind.Village or SiteKind.Town or SiteKind.City);
        var settlement = site is null ? null : world.Settlements.SingleOrDefault(settlement => settlement.SiteId == site.Id);
        if (settlement is null) return null;
        foreach (string item in rules.Effects.Keys.Order(StringComparer.Ordinal))
        {
            long held = Inventory.Balance(world, actor.Id, item);
            if (held <= Math.Max(1, InventoryGoal.MinimumHeld(actor, item))) continue;
            var intent = new ActionIntent($"meal-sale:{actor.Id}:{world.NextSequence}:{item}", actor.Id, settlement.Id,
                item, 1, 0, source, ActionKind.SettlementSell, "把超過自用需求的料理售予所在地商舖。");
            if (SettlementActions.Validate(world, intent, actor) is null) return intent;
        }
        return null;
    }

    internal static ActionIntent? CookForShop(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (source != DecisionSource.Npc || actor.TestProfession != TestProfession.Cook || world.HexMap is not { } map ||
            world.LifeSystem?.Recipes.SingleOrDefault(recipe => recipe.CookForShop) is not { } staple)
            return null;
        if (world.ExplorationIntelligence is not null)
            return CookWithIntelligence(world, actor, source);
        var here = HexNavigation.Position(map, actor);
        var town = map.Sites.FirstOrDefault(site => site.Anchor == here && site.Kind is SiteKind.Village or SiteKind.Town or SiteKind.City);
        if (town is null || world.Settlements.SingleOrDefault(settlement => settlement.SiteId == town.Id) is not { } shop)
            return null;
        var sale = Intent(ActionKind.SettlementSell, shop.Id, staple.Output, 1, "將仙廚做好的料理販售給當地商舖。");
        if (staple.DesiredStock is { } target && SettlementOperations.Shop(world, shop, sale) is { } market &&
            Inventory.Balance(world, SettlementOperations.Owner(world, shop, market), staple.Output) >= target)
            return null;
        if (Inventory.Balance(world, actor.Id, staple.Output) > 0)
            return sale;
        foreach (var input in staple.Inputs)
        {
            long missing = input.Value - Inventory.Balance(world, actor.Id, input.Key);
            if (missing > 0)
                return Intent(ActionKind.SettlementBuy, shop.Id, input.Key, missing, "向城鎮商舖採買今日料理需要的食材。");
        }
        return Intent(ActionKind.CraftLifeItem, actor.Id, staple.Id, 1, "以現有食材製作可販售的料理。");

        ActionIntent Intent(ActionKind kind, string target, string item, long quantity, string reason) =>
            new($"cooking-trade:{actor.Id}:{world.NextSequence}:{kind}", actor.Id, target, item, quantity, 0, source, kind, reason);

    }

    private static ActionIntent? CookWithIntelligence(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (actor.HexPosition is not { } here) return null;
        var recipes = world.LifeSystem!.Recipes.Where(recipe => recipe.Skill == LifeSkillKind.Cooking && recipe.DesiredStock > 0)
            .OrderByDescending(recipe => recipe.CookForShop).ToArray();
        var portfolio = recipes.SelectMany(Products).Distinct(StringComparer.Ordinal).ToArray();
        var market = world.Time?.MarketOrders;
        var recentHerbOrder = market?.Orders.Values.Where(order => order.OwnerId == actor.Id &&
            order.ResourceId == "herb" && order.Side == MarketOrderSide.Buy).MaxBy(order => order.Sequence);
        bool awaitingHerbs = recentHerbOrder is { Phase: MarketOrderPhase.Submitting or MarketOrderPhase.Open } &&
            recentHerbOrder.ExpiresAt > MarketOrders.Now(world);
        long Owned(string item) => Inventory.Balance(world, actor.Id, item);
        ActionIntent Make(ActionKind kind, string target, string item, long quantity, string reason) =>
            new($"cooking-trade:{actor.Id}:{world.NextSequence}:{kind}", actor.Id, target, item, quantity, 0, source, kind, reason);
        bool Feasible(ActionIntent intent) => ActionValidator.Validate(world, intent) is null;

        if (world.Time?.DemoEssence is { } essence && essence.Current(actor) < essence.TrainingCost)
            foreach (string product in portfolio.Where(product => Owned(product) > 0).OrderByDescending(product => essence.Food.GetValueOrDefault(product)))
            {
                var eat = Make(ActionKind.EatFood, actor.Id, product, 1, "仙廚食用已煮好的料理，補充精元後繼續工作。");
                if (Feasible(eat)) return eat;
            }

        if (ExplorationIntelligence.LocalCenter(world, actor) is not { } settlement)
        {
            if (recipes.Any(HasOtherHerbIngredients) &&
                ExplorationIntelligence.Known(world, actor.Id, here, IntelligenceField.Herbs) is { Amount: > 0 } herbs &&
                !ExplorationIntelligence.IsStale(world, herbs) &&
                ExplorationIntelligence.HerbCandidates(world, actor, source)
                    .FirstOrDefault(intent => intent.Kind == ActionKind.Gather && Feasible(intent)) is { } gather)
                return gather;
            if (recentHerbOrder is { Phase: MarketOrderPhase.Expired } &&
                market!.Settings.Rules.Venues.FirstOrDefault(venue => venue.Id == recentHerbOrder.VenueId) is { } venue &&
                world.HexMap?.Regional?.Regions.FirstOrDefault(region => region.Id == venue.RegionId) is { } marketRegion &&
                ExplorationIntelligence.Known(world, actor.Id, marketRegion.Town, IntelligenceField.Geography) is not null &&
                ExplorationIntelligence.TravelToward(world, actor, source, marketRegion.Town, "本人採購單已到期，返市重查食材供應。") is { } reopen &&
                Feasible(reopen))
                return reopen;
            if (portfolio.Any(product => Owned(product) > 0) || Owned("herb") > 0 ||
                recipes.Any(recipe => recipe.Inputs.All(input => Owned(input.Key) >= input.Value)))
                foreach (var town in ExplorationIntelligence.Known(world, actor.Id, IntelligenceField.Geography)
                             .Where(fact => fact.Geography?.SiteKind is SiteKind.Village or SiteKind.Town or SiteKind.City)
                             .OrderBy(fact => here.DistanceTo(fact.Cell)).ThenBy(fact => fact.Id))
                    if (ExplorationIntelligence.Travel(world, actor, source, town.Cell, "帶食材或成品回已知聚落製作、販售。") is { } trip && Feasible(trip))
                        return trip;
            if (recipes.Any(HasOtherHerbIngredients) &&
                ExplorationIntelligence.HerbCandidates(world, actor, source).FirstOrDefault(Feasible) is { } herb)
                return herb;
            return ExplorationIntelligence.FoodCandidates(world, actor, source).FirstOrDefault(Feasible);
        }

        foreach (var recipe in recipes)
        {
            string product = LifeActions.RecipeOutput(world, actor, recipe);
            var quote = Make(ActionKind.SettlementSell, settlement.Id, product, 1, "向當地商舖查詢料理需求。");
            if (SettlementOperations.Shop(world, settlement, quote) is not { } shop) continue;
            string account = SettlementOperations.Owner(world, settlement, shop);
            if (Products(recipe).Sum(item => Inventory.Balance(world, account, item)) >= recipe.DesiredStock) continue;
            foreach (string owned in Products(recipe).Where(item => Owned(item) > 0))
            {
                var sell = Make(ActionKind.SettlementSell, settlement.Id, owned, 1, "將實際完成的料理交給商舖並收取貨款。");
                if (Feasible(sell)) return sell;
            }
            if (Products(recipe).Any(item => Owned(item) > 0)) continue;

            var missing = recipe.Inputs.Where(input => Owned(input.Key) < input.Value).ToArray();
            if (missing.Length == 0)
            {
                var craft = Make(ActionKind.CraftLifeItem, actor.Id, recipe.Id, 1, "依商舖庫存、食譜及已備齊的食材製作料理。");
                if (Feasible(craft)) return craft;
                continue;
            }

            foreach (var input in missing)
            {
                var buy = Make(ActionKind.SettlementBuy, settlement.Id, input.Key, input.Value - Owned(input.Key), "按本輪食譜缺料向商舖採買。");
                if (Feasible(buy)) return buy;
                long earnings = world.SettlementRules!.Prices.SingleOrDefault(price => price.Item == product)?.Buy ?? 0;
                long otherCosts = missing.Where(other => other.Key != input.Key).Sum(other =>
                    (world.SettlementRules.Prices.SingleOrDefault(price => price.Item == other.Key)?.Sell ?? 0) *
                    (other.Value - Owned(other.Key)));
                if (MarketOrderDecisions.BuyAvailableMaterial(world, actor, source, input.Key, buy.Quantity,
                        Math.Max(0, earnings - otherCosts) / buy.Quantity) is { } marketBuy)
                    return marketBuy;
                if (input.Key == "herb" && MarketOrderDecisions.BuyAvailableMaterial(world, actor, source, input.Key,
                        buy.Quantity, Math.Max(0, earnings - otherCosts) / buy.Quantity, postBid: true) is { } bid)
                    return bid;
                if (input.Key == "herb" && awaitingHerbs) continue;
                var candidates = input.Key switch
                {
                    "food" => ExplorationIntelligence.FoodCandidates(world, actor, source),
                    "herb" => ExplorationIntelligence.HerbCandidates(world, actor, source),
                    _ => []
                };
                if (candidates.FirstOrDefault(Feasible) is { } procurement) return procurement;
            }
        }
        return null;

        bool HasOtherHerbIngredients(LifeRecipe recipe) =>
            recipe.Inputs.TryGetValue("herb", out long needed) && Owned("herb") < needed &&
            recipe.Inputs.Where(input => input.Key != "herb").All(input => Owned(input.Key) >= input.Value);

        static IEnumerable<string> Products(LifeRecipe recipe) =>
            new[] { recipe.Output }.Concat(recipe.CookingGrades?.Select(grade => grade.ItemId) ?? []);
    }
}
