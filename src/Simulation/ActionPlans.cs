using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class ActionPlans
{
    internal static void Advance(WorldState world, ActionIntent intent)
    {
        if (CurrentFor(world, intent) is not { } plan) return;

        world.Plans.Remove(plan);
        if (plan.Steps.Count > 1) world.Plans.Add(plan with
        {
            Steps = plan.Steps.Skip(1).ToList(),
            ResumeTravelTarget = intent.Kind == ActionKind.Travel && plan.RationDetourSettlementId is null
                ? null : plan.ResumeTravelTarget,
            RationDetourSettlementId = intent.Kind == ActionKind.SettlementBuy ? null : plan.RationDetourSettlementId
        });
    }

    internal static void Invalidate(WorldState world, ActionIntent intent, string reason)
    {
        if (CurrentFor(world, intent) is not { } plan) return;

        world.Plans.Remove(plan);
        ActionExecutor.Emit(world, intent.ActorId, "PlanInvalidated", reason);
    }

    private static NpcPlan? CurrentFor(WorldState world, ActionIntent intent)
    {
        if (intent.Plan is not { } accepted) return null;

        // Saved intents and active plans can have separate copies of their step list.
        return world.Plans.SingleOrDefault(plan => plan.ActorId == intent.ActorId &&
            plan.Goal == accepted.Goal && plan.MissionId == accepted.MissionId &&
            plan.ExpiresTick == accepted.ExpiresTick && plan.ResumeTravelTarget == accepted.ResumeTravelTarget &&
            plan.RationDetourSettlementId == accepted.RationDetourSettlementId &&
            plan.ObservedHerbPrice == accepted.ObservedHerbPrice &&
            plan.ObservedPillPrice == accepted.ObservedPillPrice && plan.Steps.SequenceEqual(accepted.Steps));
    }
}
