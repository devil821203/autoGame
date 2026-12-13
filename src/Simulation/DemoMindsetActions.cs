using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class DemoMindsetActions
{
    internal static void CompleteWork(WorldState world, int actorIndex, string actionId, bool training = false)
    {
        if (world.MindsetRules?.DemoDynamics is not { } rules ||
            world.Characters[actorIndex] is not { Mindset: int previous } actor) return;
        int next = Math.Max(0, previous - (training ? rules.TrainingCost : rules.WorkCost));
        if (next == previous) return;
        world.Characters[actorIndex] = actor with { Mindset = next };
        if (previous >= rules.CollapseThreshold && next < rules.CollapseThreshold)
            ActionExecutor.Emit(world, actionId, "MindsetCollapseThresholdReached", actor.Id);
    }

    internal static bool NeedsRest(WorldState world, CharacterState actor) =>
        world.MindsetRules?.DemoDynamics is { } rules && actor.Mindset is int current && current < rules.RestTarget;

    internal static void Recover(WorldState world, int actorIndex)
    {
        var actor = world.Characters[actorIndex];
        if (world.MindsetRules?.DemoDynamics is not { } rules || actor.Mindset is not int current ||
            current >= rules.RestTarget || actor.Stamina?.Unconscious == true) return;
        world.Characters[actorIndex] = actor with { Mindset = Math.Min(rules.RestTarget, current + rules.RestRecovery) };
    }
}
