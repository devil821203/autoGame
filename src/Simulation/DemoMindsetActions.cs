using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class DemoMindsetActions
{
    internal static void CompleteWork(WorldState world, int actorIndex, string actionId, bool training = false)
    {
        if (world.MindsetRules?.DemoDynamics is not { } rules) return;
        world.Characters[actorIndex] = ApplyCost(world, world.Characters[actorIndex], actionId,
            training ? rules.TrainingCost : rules.WorkCost);
    }

    internal static void CompleteMeditation(WorldState world, int actorIndex, string actionId)
    {
        if (world.MindsetRules?.DemoDynamics is { MeditationRecovery: { } recovery } rules)
            world.Characters[actorIndex] = RecoverMindset(world.Characters[actorIndex], rules.RestTarget, recovery);
        else
            CompleteWork(world, actorIndex, actionId, training: true);
    }

    internal static CharacterState ApplyCost(WorldState world, CharacterState actor, string actionId, int cost)
    {
        if (world.MindsetRules?.DemoDynamics is not { } rules || actor.Mindset is not int previous) return actor;
        int next = Math.Max(0, previous - cost);
        if (next == previous) return actor;
        if (previous >= rules.CollapseThreshold && next < rules.CollapseThreshold)
            ActionExecutor.Emit(world, actionId, "MindsetCollapseThresholdReached", actor.Id);
        return actor with { Mindset = next };
    }

    internal static bool NeedsRest(WorldState world, CharacterState actor) =>
        world.MindsetRules?.DemoDynamics is { } rules && actor.Mindset is int current && current < rules.RestTarget;

    internal static void Recover(WorldState world, int actorIndex)
    {
        var actor = world.Characters[actorIndex];
        if (world.MindsetRules?.DemoDynamics is { } rules && actor.Stamina?.Unconscious != true)
            world.Characters[actorIndex] = RecoverMindset(actor, rules.RestTarget, rules.RestRecovery);
    }

    private static CharacterState RecoverMindset(CharacterState actor, int target, int recovery) =>
        actor.Mindset is int current && current < target
            ? actor with { Mindset = Math.Min(target, current + recovery) }
            : actor;
}
