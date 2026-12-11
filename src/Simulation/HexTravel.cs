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
        long duration = HexNavigation.Duration(map, HexNavigation.Position(map, actor), target);
        if (duration is long.MaxValue or 0) return "目的地無法抵達，或已位於該地塊";
        return duration > long.MaxValue - w.Clock.Tick ? "旅行時間超出上限" : null;
    }
    internal static void Start(WorldState w, ActionIntent i)
    {
        var map = w.HexMap!; var actor = w.Characters.Single(c => c.Id == i.ActorId);
        var target=RegionGeometry.Resolve(map,actor,i.TargetId)!.Value;
        if(map.Regional is not null)i=i with {TargetId=map.Tiles.Single(t=>t.Coord==target).PlaceId??target.ToString()};
        var path = HexNavigation.Path(map, HexNavigation.Position(map, actor), target)!;
        map.Journeys.Add(new(actor.Id, i.Id, i.TargetId, path));
        Schedule(w, i, HexNavigation.Position(map,actor),path[0]);
        ActionExecutor.Emit(w, i.Id, "TravelStarted", $"{actor.Id}:{actor.DemoLocationId}->{i.TargetId};hex steps={path.Count}");
    }
    private static void Schedule(WorldState w, ActionIntent i, HexCoord from,HexCoord next) => w.Scheduled.Add(new(w.NextSequence++,
        checked(w.Clock.Tick + HexNavigation.StepCost(w.HexMap!, from,w.HexMap!.Tiles.Single(t => t.Coord == next))), i));
    internal static StepOutcome CompleteStep(WorldState w, ActionIntent i)
    {
        ActionLifecycle.RequireRunning(w,i.Id);
        var map = w.HexMap!; var trip = map.Journeys.Single(t => t.IntentId == i.Id);
        int index = w.Characters.FindIndex(c => c.Id == i.ActorId);
        var actor = w.Characters[index]; var next = trip.Remaining[0];
        var tile = map.Tiles.SingleOrDefault(t => t.Coord == next);
        if (tile is null || !HexNavigation.Passable(tile) || !HexNavigation.Position(map, actor).IsAdjacentTo(next)||!RegionGeometry.Allows(map,HexNavigation.Position(map,actor),next))
        {
            map.Journeys.Remove(trip);
            var here = HexNavigation.Position(map, actor);
            w.Characters[index] = actor with { DemoLocationId = RegionGeometry.LocalPlace(map,here) };
            ActionExecutor.Emit(w, i.Id, "TravelInterrupted", "Next hex is no longer passable");
            ActionLifecycle.Finish(w,i.Id,ActionPhase.Interrupted,"下一格無法通行");
            return StepOutcome.Interrupted;
        }
        w.Characters[index] = actor with { HexPosition = next,RegionId=RegionGeometry.At(map,next)?.Id??actor.RegionId };
        map.Journeys.Remove(trip);
        ActionExecutor.Emit(w, i.Id, "HexArrived", $"{actor.Id}:{next}");
        RegionalFrontierGeneration.Observe(map,next);
        if (trip.Remaining.Count > 1)
        {
            var remaining = trip.Remaining.Skip(1).ToList(); map.Journeys.Add(trip with { Remaining = remaining });
            Schedule(w, i, next,remaining[0]);
            return StepOutcome.InProgress;
        }
        w.Characters[index] = w.Characters[index] with { DemoLocationId = RegionGeometry.LocalPlace(map,next) };
        ActionExecutor.Emit(w, i.Id, "TravelCompleted", $"{actor.Id}:{i.TargetId}");
        ActionLifecycle.Checkpoint(w,i.Id);
        ActionLifecycle.Finish(w,i.Id,ActionPhase.Completed,"六角旅行抵達");
        return StepOutcome.Arrived;
    }
}
