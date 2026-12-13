using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class DemoTravelMeals
{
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

        const string food = "food";
        if (Inventory.Balance(world, actor.Id, food) >= 1)
        {
            meals.Progress.Remove(actor.Id);
            ActionExecutor.Transfer(world, journey with { ResourceId = food }, actor.Id, "consumed", "TravelRationConsumed");
            ActionExecutor.Emit(world, journey.Id, "TravelRationConsumed", actor.Id);
            return actor;
        }

        meals.Progress[actor.Id] = new(0, checked(prior.MissedMeals + 1));
        ActionExecutor.Emit(world, journey.Id, "TravelRationMissed", actor.Id);
        actor = DemoMindsetActions.ApplyCost(world, actor, journey.Id, rules.HungryMindset);
        return actor with
        {
            Health = actor.Health == 0 ? 0 : Math.Max(1, actor.Health - rules.HungryHealth),
            Stamina = actor.Stamina is { } stamina ? stamina with { Current = Math.Max(0, stamina.Current - rules.HungryStamina) } : null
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
