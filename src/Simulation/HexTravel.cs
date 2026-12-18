using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class HexTravel
{
    internal enum StepOutcome { InProgress, Arrived, Interrupted }

    internal static string? Validate(WorldState w, ActionIntent i)
    {
        var map = w.HexMap!; var actor = w.Characters.Single(c => c.Id == i.ActorId);
        if (!w.DemoMapEnabled || (map.Regional is null&&actor.RegionId != "valley") || i.ResourceId != "travel" || i.Quantity != 1 || i.DurationTicks != 0 || i.MissionId is not null ||
            w.Scheduled.Any(t => t.Intent.ActorId == actor.Id) || RegionGeometry.Resolve(map,actor,i.TargetId) is not { } target)
            return "旅行條件不符：請確認角色可行動且目的地有效";
        if (DemoTravelLoad.For(w, actor) is { Overloaded: true }) return "負重超出上限，須先卸下物品。";
        long duration = HexNavigation.Duration(w, actor, target.ToString());
        if (duration is long.MaxValue or 0) return "目的地無法抵達，或已位於該地塊";
        return duration > long.MaxValue - w.Clock.Tick ? "旅行時間超出上限" : null;
    }
    internal static void Start(WorldState w, ActionIntent i)
    {
        var map = w.HexMap!; var actor = w.Characters.Single(c => c.Id == i.ActorId);
        var target=RegionGeometry.Resolve(map,actor,i.TargetId)!.Value;
        if(map.Regional is not null)i=i with {TargetId=map.Tiles.Single(t=>t.Coord==target).PlaceId??target.ToString()};
        var burden = DemoTravelLoad.For(w, actor)?.Burden;
        var path = HexNavigation.Path(map, HexNavigation.Position(map, actor), target, out _, null, burden?.StepTicks ?? 0)!;
        map.Journeys.Add(new(actor.Id, i.Id, i.TargetId, path) { Burden = burden });
        Schedule(w, i, HexNavigation.Position(map,actor), path[0], burden);
        ActionExecutor.Emit(w, i.Id, "TravelStarted", $"{actor.Id}:{actor.DemoLocationId}->{i.TargetId};hex steps={path.Count}");
    }
    private static void Schedule(WorldState w, ActionIntent i, HexCoord from, HexCoord next, HexTravelBurden? burden) =>
        w.Scheduled.Add(new(w.NextSequence++, checked(w.Clock.Tick + HexNavigation.StepCost(w.HexMap!, from,
            w.HexMap!.Tiles.Single(t => t.Coord == next)) + (burden?.StepTicks ?? 0)), i));
    internal static StepOutcome CompleteStep(WorldState w, ActionIntent i)
    {
        ActionLifecycle.RequireRunning(w,i.Id);
        var map = w.HexMap!; var trip = map.Journeys.Single(t => t.IntentId == i.Id);
        int index = w.Characters.FindIndex(c => c.Id == i.ActorId);
        var actor = w.Characters[index]; var next = trip.Remaining[0];
        var tile = map.Tiles.SingleOrDefault(t => t.Coord == next);
        var here = HexNavigation.Position(map, actor);
        if (DemoNaturalDeath.IsDead(actor))
            return Interrupt(w, i, trip, index, actor, here, "旅行因角色壽終而中斷。");
        if (DemoTravelLoad.For(w, actor) is { Overloaded: true })
            return Interrupt(w, i, trip, index, actor, here, "負重超出上限，須先卸下物品。");
        if (tile is null || !HexNavigation.Passable(tile) || !here.IsAdjacentTo(next) ||
            !RegionGeometry.Allows(map, here, next))
            return Interrupt(w, i, trip, index, actor, here, "下一格無法通行");
        int crossing = HexNavigation.CrossingStamina(map, here, next);
        int burdenCost = trip.Burden?.StepStamina ?? 0;
        int stepStamina = crossing + burdenCost;
        if (stepStamina > 0 && actor.Stamina is { } stamina && w.StaminaRules is { } rules)
        {
            // Preserve the ordinary activity cost charged when the whole trip completes.
            if (stamina.Current < stepStamina + StaminaCalculator.Cost(w, actor, ActionKind.Travel, rules))
                return Interrupt(w, i, trip, index, actor, here, crossing > 0 ? "渡河體力不足" : "負重旅行體力不足");
            actor = actor with { Stamina = stamina with { Current = stamina.Current - stepStamina } };
            if (w.Time?.ActionRuntime?.Actions.GetValueOrDefault(i.Id) is { } action)
                action.StaminaConsumed = checked(action.StaminaConsumed + stepStamina);
            if (crossing > 0) ActionExecutor.Emit(w, i.Id, "RiverCrossingStaminaSpent", $"{actor.Id}:{here}->{next}:{crossing}");
            if (burdenCost > 0) ActionExecutor.Emit(w, i.Id, "TravelBurdenStaminaSpent", $"{actor.Id}:{here}->{next}:{burdenCost}");
        }
        actor = DemoTravelMeals.CompleteStep(w, actor, i) with { HexPosition = next, RegionId = RegionGeometry.At(map,next)?.Id ?? actor.RegionId };
        w.Characters[index] = actor;
        ActionExecutor.Emit(w, i.Id, "HexArrived", $"{actor.Id}:{next}");
        RegionalFrontierGeneration.Observe(map,next);
        ExplorationIntelligence.ObserveArrival(w, actor);
        DemoFrontierCommerceActions.RecordPublications(w);
        if (w.Time?.TravelRations is not null && actor.Stamina is { } remainingStamina && w.StaminaRules is { } travelRules &&
            remainingStamina.Current < StaminaCalculator.Cost(w, actor, ActionKind.Travel, travelRules))
            return Interrupt(w, i, trip, index, actor, next, "抵達後體力不足，於此地塊停止旅行。");
        map.Journeys.Remove(trip);
        if (trip.Remaining.Count > 1)
        {
            var remaining = trip.Remaining.Skip(1).ToList(); map.Journeys.Add(trip with { Remaining = remaining });
            Schedule(w, i, next, remaining[0], trip.Burden);
            return StepOutcome.InProgress;
        }
        w.Characters[index] = w.Characters[index] with { DemoLocationId = RegionGeometry.LocalPlace(map,next) };
        ActionExecutor.Emit(w, i.Id, "TravelCompleted", $"{actor.Id}:{i.TargetId}");
        ActionLifecycle.Checkpoint(w,i.Id);
        ActionLifecycle.Finish(w,i.Id,ActionPhase.Completed,"六角旅行抵達");
        return StepOutcome.Arrived;
    }

    private static StepOutcome Interrupt(WorldState world, ActionIntent intent, HexJourney trip, int index,
        CharacterState actor, HexCoord here, string reason)
    {
        var map = world.HexMap!;
        map.Journeys.Remove(trip);
        world.Characters[index] = actor with { DemoLocationId = RegionGeometry.LocalPlace(map, here) };
        ActionExecutor.Emit(world, intent.Id, "TravelInterrupted", reason == "下一格無法通行" ? "Next hex is no longer passable" : reason);
        ActionLifecycle.Finish(world, intent.Id, ActionPhase.Interrupted, reason);
        return StepOutcome.Interrupted;
    }
}
