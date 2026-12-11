using Cultivation.Domain;

namespace Cultivation.Simulation;

public sealed partial class SimulationEngine
{
    private static bool PreciseScheduledAction(WorldState w,ActionKind kind)=>WorldPeriodEvents.Enabled(w)||w.Time?.IndependentScheduledEvents==true&&kind is not (ActionKind.Engage or ActionKind.ExploreDungeon)&&(kind!=ActionKind.Rest||w.Time.IndependentRecoveryEvents);
    private void SyncScheduledEvents(EventScheduler queue)
    {
        if(state.Time?.IndependentScheduledEvents!=true)return;
        var events = state.Time.DiscreteEvents!;
        long now=events.WorldTime,step=DiscreteTime.SecondsPerStep(state);
        var scheduledIds = state.Scheduled.Select(work => work.Intent.Id).ToHashSet(StringComparer.Ordinal);
        var deferredIds = state.Time.Deferred.Select(work => work.Intent.Id).ToHashSet(StringComparer.Ordinal);
        var obsolete = events.Pending.Where(item => (item.Kind switch
        {
            SimulationEventKind.ScheduledWork => !scheduledIds.Contains(item.CorrelationId),
            SimulationEventKind.DeferredWork => !deferredIds.Contains(item.CorrelationId),
            _ => false
        }) && item.Version == events.Versions[item.CorrelationId]).ToArray();
        foreach (var item in obsolete) queue.Cancel(item.CorrelationId);

        for(int n=0;n<state.Scheduled.Count;n++){
            var work=state.Scheduled[n];if(work.DueAtSeconds is null)state.Scheduled[n]=work with{DueAtSeconds=checked(now+(work.DueTick-state.Clock.Tick)*step)};
        }
        for(int n=0;n<state.Time.Deferred.Count;n++){
            var work=state.Time.Deferred[n];if(work.DueAtSeconds is null)state.Time.Deferred[n]=work with{DueAtSeconds=checked(now+(work.DueTick-state.Clock.Tick)*step)};
        }
        var pending=state.Scheduled.Select(t=>(t.Sequence,Due:t.DueAtSeconds!.Value,t.Intent,Kind:SimulationEventKind.ScheduledWork))
            .Concat(state.Time.Deferred.Select(t=>(t.Sequence,Due:t.DueAtSeconds!.Value,t.Intent,Kind:SimulationEventKind.DeferredWork))).OrderBy(t=>t.Sequence);
        var liveWork = events.Pending
            .Where(item => item.Kind is SimulationEventKind.ScheduledWork or SimulationEventKind.DeferredWork &&
                item.Version == events.Versions[item.CorrelationId])
            .Select(item => (item.Kind, item.CorrelationId, item.Detail)).ToHashSet();
        foreach (var work in pending)
        {
            string sequence = work.Sequence.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (liveWork.Add((work.Kind, work.Intent.Id, sequence)))
                queue.Schedule(work.Due, work.Kind, work.Intent.Id, work.Intent.ActorId, sequence);
        }
    }
    private void CompleteScheduledEvent(SimulationEvent item)
    {
        var w=state;var task=w.Scheduled.SingleOrDefault(t=>t.Intent.Id==item.CorrelationId&&t.DueAtSeconds==item.DueAt&&t.Sequence.ToString(System.Globalization.CultureInfo.InvariantCulture)==item.Detail);
        if(task is null)return;
        var i=task.Intent;
        ActionExecutor.Emit(w,i.Id,"ScheduledWorkResolved",$"{item.DueAt}秒:{i.Kind}:{task.Sequence}");
        if (i.Kind == ActionKind.Travel && w.HexMap is not null)
        {
            w.Scheduled.Remove(task);
            var outcome = HexTravel.CompleteStep(w, i);
            if (outcome == HexTravel.StepOutcome.Interrupted &&
                w.Time!.ActionRuntime?.Actions.GetValueOrDefault(i.Id)?.Phase == ActionPhase.Interrupted)
            {
                int index = w.Time.Budgets.FindIndex(b => b.ActorId == i.ActorId);
                if (index >= 0) w.Time.Budgets[index] = w.Time.Budgets[index] with { BusyThroughTick = w.Clock.Tick };
            }
            CompleteHexTravelPlan(w, i, outcome);
            return;
        }
        if (i.Kind == ActionKind.ConstructBuilding)
        {
            CompleteConstruction(w, task);
            return;
        }
        bool succeeded = true;
        if(i.Kind is ActionKind.SectGather or ActionKind.SectBrew) succeeded = SectFacilityActions.Complete(w,i);
        else if(i.Kind==ActionKind.Travel)TravelActions.Complete(w,i);
        else if(AdvancementActions.Handles(i.Kind))AdvancementActions.Complete(w,i);
        else if(i.Kind!=ActionKind.Transfer) succeeded = ProductionActions.Complete(w,i);
        else ActionExecutor.CompleteScheduledTransfer(w,i);
        SettleScheduledPlan(w, task, succeeded);
    }
    private void CompleteDeferredEvent(SimulationEvent item)
    {
        var w=state;var work=w.Time!.Deferred.SingleOrDefault(t=>t.Intent.Id==item.CorrelationId&&t.DueAtSeconds==item.DueAt&&t.Sequence.ToString(System.Globalization.CultureInfo.InvariantCulture)==item.Detail);
        if(work is null)return;w.Time.Deferred.Remove(work);w.Time.CompletingActionId=work.Intent.Id;
        ActionExecutor.Emit(w,work.Intent.Id,"DeferredWorkResolved",$"{item.DueAt}秒:{work.Sequence}");
        try{
            string? error=ActionValidator.ValidateAcceptedCompletion(w,work.Intent);
            bool trackedDeferred=(ActionLifecycle.AdditionalDeferred(work.Intent.Kind) || ActionLifecycle.PartyHuntCommand(work.Intent.Kind) || ActionLifecycle.SectCommand(work.Intent.Kind) || ActionLifecycle.EquipmentChange(work.Intent.Kind) || MissionActions.IsMission(work.Intent.Kind) || work.Intent.Kind is ActionKind.Transfer or ActionKind.Buy or ActionKind.Sell or ActionKind.UseMedicine) && w.Time.ActionRuntime?.Actions.ContainsKey(work.Intent.Id)==true;
            if(trackedDeferred)ActionLifecycle.RequireRunning(w,work.Intent.Id);
            if(error is null){ActionExecutor.Execute(w,work.Intent);if(trackedDeferred){ActionLifecycle.Checkpoint(w,work.Intent.Id);ActionLifecycle.Finish(w,work.Intent.Id,ActionPhase.Completed,"延時行動完成");}ConvertTimedCombats(w);CompletePlan(w,work.Intent);}
            else
            {
                if (trackedDeferred) ActionLifecycle.Finish(w, work.Intent.Id, ActionPhase.Failed, "行動資格、價格或資源已變更");
                RejectDeferredCompletion(w, work.Intent, error);
            }
        }finally{w.Time.CompletingActionId=null;}
    }
    private static long? NextActivityDeadline(WorldState w,string actor)
    {
        var values=w.Scheduled.Where(t=>t.Intent.ActorId==actor).Select(t=>t.DueAtSeconds)
            .Concat(w.Time!.MarketOrders?.Commands.Where(t=>t.Intent.ActorId==actor).Select(t=>(long?)t.DueAt)??[])
            .Concat(w.Time!.DiscreteEvents?.Pending.Where(e=>e.Kind==SimulationEventKind.BattleCatchup&&e.Version==w.Time.DiscreteEvents.Versions[e.CorrelationId]).Select(e=>(long?)e.DueAt)??[])
            .Concat(w.Time!.DiscreteEvents?.BattleReleaseDeadlines.TryGetValue(actor,out long battleDue)==true?new long?[]{battleDue}:[])
            .Concat(w.Time!.RestDueSeconds.TryGetValue(actor,out long restDue)?new long?[]{restDue}:[])
            .Concat(w.Time!.Deferred.Where(t=>t.Intent.ActorId==actor).Select(t=>t.DueAtSeconds))
            .Concat(w.LifeSystem?.Work.Where(t=>t.Intent.ActorId==actor||t.Service?.ClientId==actor).Select(t=>t.DueAtSeconds)??[])
            .Concat(w.MortalTrainingWork.Where(t=>t.Intent.ActorId==actor).Select(t=>t.DueAtSeconds))
            .Concat(w.Time.EquipmentRepair?.Work.Where(t=>t.Intent.ActorId==actor||t.Intent.TargetId==actor).Select(t=>(long?)t.DueAt)??[]).Where(t=>t is not null).ToArray();
        return values.Length==0?null:values.Min();
    }
}
