using Cultivation.Domain;
using Cultivation.Simulation;

internal static class DemoEssenceTests
{
    internal static readonly (string Name, Action Body)[] Cases =
    [
        ("ES zero or insufficient essence rejects training without spending", Insufficient),
        ("ES eating caps essence, debits inventory once and survives serialization", EatOnce),
        ("ES earliest legacy upgrade installs rules without awarding stock or essence", Upgrade),
        ("ES cooking the same recipe at two skill levels settles real ingredients and grades", Quality),
        ("ES a town cook purchases ingredients and sells the produced dish", TownCook),
        ("ES the home cook resumes paid sales beyond the first week", TownCookWorkingCapital),
        ("ES meal speed and conversion remain separate across an active-work reload", TrainingEffect)
    ];

    private static WorldState Opening()
    {
        var config = GameConfiguration.Find();
        var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "mortal");
        return PlayableDemoScenario.Create("行者", 12345, role, config);
    }

    private static void Insufficient()
    {
        var world = Opening();
        int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
        int cost = world.Time!.DemoEssence!.TrainingCost;
        foreach (int amount in new[] { 0, cost - 1 })
        {
            world.Characters[index] = world.Characters[index] with { DemoEssence = amount };
            var intent = new ActionIntent("essence-test-train", world.ControlledCharacterId, world.ControlledCharacterId,
                nameof(MortalAttribute.Strength), 1, 0, DecisionSource.Player, ActionKind.TrainMortalAttribute);
            if (ActionValidator.Validate(world, intent)?.Contains("精元不足") != true)
                throw new InvalidOperationException("Training did not explain the essence shortfall.");
        }
    }

    private static void EatOnce()
    {
        var world = Opening();
        int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
        string player = world.ControlledCharacterId;
        int maximum = world.Time!.DemoEssence!.Maximum;
        world.Characters[index] = world.Characters[index] with { DemoEssence = maximum - 1 };
        world.Ledger.Add(new(world.NextSequence++, 0, "essence-test-food", "$genesis", player, "food", 1, "Genesis"));
        var engine = new SimulationEngine(world);
        var intent = new ActionIntent("essence-test-eat", player, player, "food", 1, 0, DecisionSource.Player, ActionKind.EatFood);
        engine.Submit(intent);
        engine.Step();
        var after = engine.Snapshot();
        var restored = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(after)));
        restored.Submit(intent);
        restored.Step();
        var repeat = restored.Snapshot();
        if (repeat.Characters[index].DemoEssence != maximum || Inventory.Balance(repeat, player, "food") != 0 ||
            repeat.Ledger.Count(row => row.ActionId == intent.Id && row.Reason == "FoodEaten") != 1)
            throw new InvalidOperationException("Food was lost, granted twice, or exceeded the cap.");
    }

    private static void Upgrade()
    {
        var world = Opening();
        // Simulate an otherwise unchanged world written before the optional fields existed.
        world.Time!.DemoEssence = null;
        world.LifeSystem!.Recipes.RemoveAll(recipe => recipe.Skill == LifeSkillKind.Cooking);
        var prepared = world.Items.Where(item => item.Category == "料理").Select(item => item.Id).ToHashSet();
        world.Items.RemoveAll(item => prepared.Contains(item.Id));
        world.SettlementRules!.Prices.RemoveAll(price => prepared.Contains(price.Item));
        int ledgerCount = world.Ledger.Count;
        var config = GameConfiguration.Find();
        PlayableDemoScenario.EnableEssence(world, config, oldSave: true);
        string digest = WorldCodec.Digest(world);
        PlayableDemoScenario.EnableEssence(world, config, oldSave: true);
        if (world.Time.DemoEssence!.Initial != 0 || world.Ledger.Count != ledgerCount || WorldCodec.Digest(world) != digest)
            throw new InvalidOperationException("Legacy initialization granted resources or ran again.");
    }

    private static void Quality()
    {
        foreach (bool experienced in new[] { false, true })
        {
            var world = Opening();
            string player = world.ControlledCharacterId;
            int index = world.Characters.FindIndex(actor => actor.Id == player);
            var actor = world.Characters[index];
            world.Characters[index] = actor with { LifeSkills = (actor.LifeSkills ?? new()) with
                { CookingExperience = experienced ? world.LifeSkillRules!.ExperiencePerLevel : 0 } };
            world.Ledger.Add(new(world.NextSequence++, 0, "essence-test-ingredients", "$genesis", player, "food", 1, "Genesis"));
            var recipe = world.LifeSystem!.Recipes.Single(item => item.CookingGrades is not null);
            string item = experienced ? recipe.CookingGrades!.Single().ItemId : recipe.Output;
            var engine = new SimulationEngine(world);
            engine.Submit(new("essence-test-cook", player, player, recipe.Id, 1, 0, DecisionSource.Player, ActionKind.CraftLifeItem));
            for (int step = 0; step <= recipe.Ticks; step++) engine.Step();
            var cooked = engine.Snapshot();
            if (Inventory.Balance(cooked, player, item) != 1 ||
                Inventory.Balance(cooked, player, "food") != 0 || Inventory.Balance(cooked, player, "herb") != 0)
                throw new InvalidOperationException("Recipe did not settle its actual ingredients and configured quality.");
            engine.Submit(new("essence-test-taste", player, player, item, 1, 0, DecisionSource.Player, ActionKind.EatFood));
            engine.Step();
            var eaten = engine.Snapshot();
            var effects = eaten.Time!.DemoEssence!.Effects[item];
            var eater = eaten.Characters[index];
            if (eater.DemoEnjoyment != effects.Enjoyment || DemoActiveMeal.At(eaten, eater)?.Effect != effects ||
                eater.DemoEssence != eaten.Time.DemoEssence.Initial + eaten.Time.DemoEssence.Food[item])
                throw new InvalidOperationException("The meal did not apply its configured grade effects.");
        }
    }

    private static void TownCook()
    {
        var world = Opening();
        var cooks = world.Characters.Where(actor => actor.TestProfession == TestProfession.Cook).Select(actor => actor.Id).ToHashSet();
        var recipe = world.LifeSystem!.Recipes.Single(item => item.CookForShop);
        var engine = new SimulationEngine(world);
        engine.AdvanceTo(86400, autonomous: true);
        var after = engine.Snapshot();
        if (!after.Ledger.Any(row => cooks.Contains(row.To) && row.ResourceId == "food" && row.Reason == "SettlementShopGoods") ||
            !after.Ledger.Any(row => cooks.Contains(row.To) && row.ResourceId == recipe.Output && row.Reason == "LifeProduced") ||
            !after.Ledger.Any(row => cooks.Contains(row.From) && row.ResourceId == recipe.Output && row.Reason == "SettlementShopGoods"))
            throw new InvalidOperationException("The town cook did not complete the stocked, paid supply chain.");
        var villageCooks = world.Characters.Where(actor => cooks.Contains(actor.Id) && world.HexMap!.Sites.Any(site =>
            site.Kind == SiteKind.Village && site.Anchor == actor.HexPosition)).Select(actor => actor.Id).ToHashSet();
        if (!after.Ledger.Any(row => villageCooks.Contains(row.From) && row.ResourceId == recipe.Output && row.Reason == "SettlementShopGoods"))
            throw new InvalidOperationException("A regional village cook must be able to sell to the local shop.");

        var cook = world.Characters.First(actor => villageCooks.Contains(actor.Id));
        var site = world.HexMap!.Sites.Single(site => site.Kind == SiteKind.Village && site.Anchor == cook.HexPosition);
        var shop = world.Settlements.Single(settlement => settlement.SiteId == site.Id);
        if (recipe.DesiredStock is not { } target || DemoEssenceActions.CookForShop(world, cook, DecisionSource.Npc) is null)
            throw new InvalidOperationException("An empty shop must create a cooking supply candidate.");
        world.Ledger.Add(new(world.NextSequence++, 0, "fixture-meal-stock", "$genesis", shop.OrganizationId,
            recipe.Output, target, "Genesis"));
        if (DemoEssenceActions.CookForShop(world, cook, DecisionSource.Npc) is not null)
            throw new InvalidOperationException("A stocked shop must not commission additional production.");
        world.Ledger.Add(new(world.NextSequence++, 0, "fixture-meal-purchase", shop.OrganizationId, world.ControlledCharacterId,
            recipe.Output, 1, "SettlementShopGoods"));
        if (DemoEssenceActions.CookForShop(world, cook, DecisionSource.Npc) is null)
            throw new InvalidOperationException("Production must resume when existing stock is bought.");
    }

    private static void TownCookWorkingCapital()
    {
        var world = Opening();
        var home = world.HexMap!.Regional!.Regions[0].Town;
        string cook = world.Characters.Single(actor => actor.TestProfession == TestProfession.Cook && actor.HexPosition == home).Id;
        var role = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId).DemoRole!;
        var engine = new SimulationEngine(world);
        engine.SavePlayerStrategy(world.ControlledCharacterId, AutonomousPriority.Preset(role.PriorityFocus), null);
        engine.SetPlayerAutonomy(true);
        long daySeconds = world.Time!.ActionDriven!.MinutesPerDay!.Value * 60L;
        int firstWeekSales = 0;
        for (int day = 1; day <= 30; day++)
        {
            engine.AdvanceTo(daySeconds * day, autonomous: true);
            if (day == 7) firstWeekSales = CountSales(engine.Snapshot());
        }

        var after = engine.Snapshot();
        long ingredientCost = world.LifeSystem!.Recipes.Single(recipe => recipe.CookForShop).Inputs["food"] *
            world.SettlementRules!.Prices.Single(price => price.Item == "food").Sell;
        if (engine.WorldTimeSeconds != daySeconds * 30 || CountSales(after) <= firstWeekSales ||
            Inventory.Balance(after, cook, "spirit-stone") < ingredientCost)
            throw new InvalidOperationException("The home cook did not sustain sales and retain enough money for the next batch.");

        int CountSales(WorldState state) => state.Ledger.Count(row => row.From == cook &&
            row.ResourceId == "millet-porridge" && row.Reason == "SettlementShopGoods");
    }

    private static void TrainingEffect()
    {
        var plain = Train(null);
        var speed = Train(new(0, 1800, 1.2m, 1));
        var efficient = Train(new(0, 1800, 1, 1.2m));
        if (speed.Duration >= plain.Duration || speed.Gain != plain.Gain || efficient.Duration != plain.Duration ||
            efficient.Gain != plain.Gain * 1.2m)
            throw new InvalidOperationException("Speed modified experience or conversion modified work duration.");

        static (long Duration, decimal Gain) Train(DemoMealEffect? effect)
        {
            var world = Opening();
            string player = world.ControlledCharacterId;
            int index = world.Characters.FindIndex(actor => actor.Id == player);
            var rules = world.Time!.DemoEssence!;
            if (effect is not null)
            {
                rules.Effects["herb-soup"] = effect;
                world.Characters[index] = world.Characters[index] with { DemoMeal = new("herb-soup", effect.Seconds, effect) };
            }
            var engine = new SimulationEngine(world);
            engine.Submit(new("essence-training-effects", player, player, nameof(MortalAttribute.Strength),
                1, 0, DecisionSource.Player, ActionKind.TrainMortalAttribute));
            engine.AdvanceTo(0);
            var running = engine.Snapshot();
            long due = running.MortalTrainingWork.Single(work => work.Intent.ActorId == player).DueAtSeconds!.Value;
            var resumed = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(running)));
            engine.AdvanceTo(due);
            resumed.AdvanceTo(due);
            var completed = engine.Snapshot();
            var actor = completed.Characters[index];
            if (actor.DemoEssence != rules.Initial - rules.TrainingCost ||
                WorldCodec.Digest(completed) != WorldCodec.Digest(resumed.Snapshot()))
                throw new InvalidOperationException("Training essence charged incorrectly after reloading active work.");
            if (effect is not null)
            {
                resumed.AdvanceTo(effect.Seconds);
                var expired = resumed.Snapshot();
                if (DemoActiveMeal.At(expired, expired.Characters[index]) is not null)
                    throw new InvalidOperationException("Meal effect remained active after its world deadline.");
            }
            return (due, actor.MortalCultivation!.Experience.GetValueOrDefault(MortalAttribute.Strength));
        }
    }
}
