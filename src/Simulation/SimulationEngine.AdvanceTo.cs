using Cultivation.Domain;

namespace Cultivation.Simulation;

public sealed partial class SimulationEngine
{
    public AdvanceResult? LastAdvance { get; private set; }
    public long? WorldTimeSeconds { get { lock (gate) return state.Time?.DiscreteEvents?.WorldTime; } }

    // Signals are an engine/debug integration API, never a player command to alter NPC assets.
    public long ScheduleWorldSignal(long dueAt, string correlationId, string detail, bool blocking = false)
    {
        lock (gate) return new EventScheduler(state.Time?.DiscreteEvents ?? throw new InvalidOperationException("Discrete time not enabled"))
            .Schedule(dueAt, SimulationEventKind.Signal, SignalKey(correlationId), detail: detail, blocking: blocking).EventId;
    }
    public void CancelWorldSignal(string correlationId)
    {
        lock (gate) EventScheduler.Cancel(state.Time?.DiscreteEvents ?? throw new InvalidOperationException("Discrete time not enabled"),
            SignalKey(correlationId));
    }
    private static string SignalKey(string value) => !string.IsNullOrWhiteSpace(value) ? "$signal:" + value : throw new ArgumentException("Signal id required");
    public AdvanceResult AdvanceTo(long targetSeconds, bool autonomous = false)
    {
        lock (gate) return AdvanceDiscrete(targetSeconds, autonomous, []);
    }

    // Long-run observation advances NPCs without choosing a replacement player or transferring assets.
    public AdvanceResult? ObserveWorldAfterNaturalDeath(long targetSeconds)
    {
        lock (gate)
        {
            var controlled = state.Characters.Single(actor => actor.Id == state.ControlledCharacterId);
            return DemoNaturalDeath.IsDead(controlled)
                ? AdvanceDiscrete(targetSeconds, autonomous: true, actions: [], pauseForControl: false)
                : null;
        }
    }

    private AdvanceResult AdvanceDiscrete(long targetSeconds, bool autonomous, List<ActionResult> actions,
        bool pauseForControl = true)
    {
        var initial = state.Time?.DiscreteEvents ?? throw new InvalidOperationException("Discrete time not enabled");
        if (targetSeconds < initial.WorldTime) throw new ArgumentOutOfRangeException(nameof(targetSeconds));
        if (pauseForControl && StopForControlSelection()) return LastAdvance!;
        var original = state; var diagnostics = LastDiagnostics;
        var watch=System.Diagnostics.Stopwatch.StartNew();long allocation=GC.GetAllocatedBytesForCurrentThread();
        long evaluationsBefore=state.Time!.EventDecisions?.Evaluations??0;
        int tradesBefore=state.Trades.Count;
        // Completed action instances are read-only inside the engine's advance transaction.
        state = WorldCodec.CloneForAdvance(state); Inventory.BeginFrame(state);
        double cloneMilliseconds=watch.Elapsed.TotalMilliseconds;
        try
        {
            var events = state.Time!.DiscreteEvents!;
            var queue = new EventScheduler(events);
            long decisionTicks = 0;
            int pathSearches = 0;
            long pathTicks = 0;
            void RecordPath(long ticks) { pathSearches++; pathTicks += ticks; }
            void DrainReadyDecisions()
            {
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                EventDecisions.Drain(state, planner, queue, autonomous, captureEventTimings ? RecordPath : null);
                decisionTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
            }
            void DrainOrSchedule()
            {
                if (WorldPeriodEvents.Enabled(state)) ScheduleReadyDecisions(queue, autonomous);
                else DrainReadyDecisions();
            }
            bool PlayerBattle() => state.BoardBattle is { Phase: BoardBattlePhase.Active } b && b.Fighters.Any(f => f.ActorId == state.ControlledCharacterId);
            if (PlayerBattle()) return LastAdvance = new(events.WorldTime, 0, 0, AdvanceStopReason.PlayerBattle);
            TimedPending(state, actions, combatOnly: false);
            SyncTrainingEvents(queue);
            DrainOrSchedule();
            TimedPending(state,actions,combatOnly:false);
            SyncTrainingEvents(queue);
            if (PlayerBattle())
            {
                WorldIntegrity.ValidateAdvance(state);
                return LastAdvance = new(events.WorldTime, 0, 0, AdvanceStopReason.PlayerBattle);
            }
            void ResolveEvent(SimulationEvent item)
            {
                WorldPeriodEvents.ProjectClock(state);
                if (WorldPeriodEvents.Handles(item.Kind)) { WorldPeriodEvents.Resolve(state,item,queue); }
                else if (item.Kind == SimulationEventKind.DecisionDrain) { DrainReadyDecisions(); }
                else
                if (item.Kind == SimulationEventKind.CompatibilityStep)
                {
                    // Mission refunds must precede same-time automatic publication and payroll.
                    if(MissionExpiryEvents.HasDue(state,item.DueAt)){
                        queue.Schedule(item.DueAt,SimulationEventKind.CompatibilityStep,"$compatibility");return;
                    }
                    // Complete the preceding legacy interval first. New work starts at this event's time,
                    // not at the previous projected Tick (which would shorten its duration).
                    bool playerAuto = state.PlayerAutoSchedule;
                    state.PlayerAutoSchedule = false;
                    actions.AddRange(StepTimed(false, drainCatchup: false, cloneState: false, validate: false));
                    state.PlayerAutoSchedule = playerAuto && !PlayerControl.NeedsSelection(state);
                    if(state.Time!.EventDecisions is null){
                        if (autonomous) AutonomousDecisions.Queue(state, planner);
                        else if (state.PlayerAutoSchedule) AutonomousDecisions.Queue(state, planner, playerOnly: true);
                    }
                    TimedPending(state, actions, combatOnly: false);
                    queue.Schedule(checked(item.DueAt + DiscreteTime.SecondsPerStep(state)), SimulationEventKind.CompatibilityStep, "$compatibility");
                }
                else if (item.Kind == SimulationEventKind.MortalTraining)
                {
                    var task = state.MortalTrainingWork.SingleOrDefault(t => t.Intent.Id == item.CorrelationId && t.DueAtSeconds == item.DueAt);
                    if (task is not null) MortalTrainingActions.Complete(state, task.Intent.Id);
                }
                else if(item.Kind==SimulationEventKind.SocialExpiry){SocialActions.Expire(state,item.Detail!);ActionExecutor.Emit(state,item.CorrelationId,"SocialExpiryResolved",$"{item.DueAt}秒:{item.Detail}");}
                else if(item.Kind==SimulationEventKind.MissionExpiry){MissionActions.Expire(state,item.Detail!);ActionExecutor.Emit(state,item.CorrelationId,"MissionExpiryResolved",$"{item.DueAt}秒:{item.Detail}");}
                else if(item.Kind==SimulationEventKind.SectPayroll)PayrollEvents.Resolve(state,item,queue);
                else if(item.Kind==SimulationEventKind.ResourceRegeneration)ResourceEvents.Resolve(state,item,queue);
                else if (item.Kind == SimulationEventKind.EcologyMigration) ResolveEcologyMigration(item);
                else if(item.Kind==SimulationEventKind.RestRecovery)RecoveryEvents.Rest(state,item);
                else if(item.Kind==SimulationEventKind.MedicinePulse)RecoveryEvents.Medicine(state,item);
                else if(item.Kind==SimulationEventKind.ScheduledWork)CompleteScheduledEvent(item);
                else if(item.Kind==SimulationEventKind.DeferredWork)CompleteDeferredEvent(item);
                else if(item.Kind==SimulationEventKind.LifeWork)CompleteLifeWork(state,item.CorrelationId);
                else if(item.Kind==SimulationEventKind.EquipmentRepair)EquipmentRepairActions.Complete(state,item.CorrelationId);
                else if (item.Kind == SimulationEventKind.MarketCommand)
                {
                    if (MarketOrders.Complete(state, item.Detail!) is { } completion)
                    {
                        if (completion.Succeeded) ActionPlans.Advance(state, completion.Intent);
                        else ActionPlans.Invalidate(state, completion.Intent, "市場指令未完成，需重新評估");
                    }
                }
                else if(item.Kind==SimulationEventKind.MarketOrderExpiry)MarketOrders.Expire(state,item.Detail!);
                else if(item.Kind==SimulationEventKind.DecisionRetry)EventDecisions.Request(state,item.ActorId!,DecisionTrigger.IdleRetry);
                else ActionExecutor.Emit(state, item.CorrelationId, "WorldSignal", $"{item.DueAt}秒:{item.Detail}");
                DrainOrSchedule();
                TimedPending(state,actions,combatOnly:false);
                SyncTrainingEvents(queue);
            }
            var eventTimings = captureEventTimings ? new Dictionary<SimulationEventKind, (int Count, long Ticks)>() : null;
            void TimedEvent(SimulationEvent item)
            {
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                ResolveEvent(item);
                var total = eventTimings!.GetValueOrDefault(item.Kind);
                eventTimings[item.Kind] = (total.Count + 1, total.Ticks + System.Diagnostics.Stopwatch.GetTimestamp() - started);
            }
            var progress = queue.AdvanceTo(targetSeconds, eventTimings is null ? ResolveEvent : TimedEvent,
                () => PlayerBattle() || (pauseForControl && PlayerControl.NeedsSelection(state)));
            WorldPeriodEvents.ProjectClock(state);
            if (PlayerControl.NeedsSelection(state))
            {
                state.PlayerAutoSchedule = false;
                if (pauseForControl)
                    progress = progress with { Reason = AdvanceStopReason.ControlRequired, Detail = "目前角色無法控制，請選擇合格角色" };
            }
            double validationStart=watch.Elapsed.TotalMilliseconds;
            WorldIntegrity.ValidateAdvance(state);
            double elapsed=watch.Elapsed.TotalMilliseconds;
            if(state.Time!.EventDecisions is {} decisions)LastDiagnostics=new(state.Clock.Tick,elapsed,cloneMilliseconds,decisionTicks * 1000d / System.Diagnostics.Stopwatch.Frequency,elapsed-validationStart,
                checked((int)(decisions.Evaluations-evaluationsBefore)),events.Pending.Count,state.Trades.Count-tradesBefore,
                state.Characters.Count-1,GC.GetAllocatedBytesForCurrentThread()-allocation,GC.GetTotalMemory(false))
            {
                EventCallbacks = eventTimings?.OrderBy(entry => entry.Key).Select(entry => new EventCallbackTiming(entry.Key,
                    entry.Value.Count, entry.Value.Ticks * 1000d / System.Diagnostics.Stopwatch.Frequency)).ToArray(),
                DecisionPathSearchCount = pathSearches,
                DecisionPathSearchMilliseconds = pathTicks * 1000d / System.Diagnostics.Stopwatch.Frequency
            };
            return LastAdvance = progress;
        }
        catch { state = original; LastDiagnostics = diagnostics; throw; }
    }
    private void ScheduleReadyDecisions(EventScheduler queue, bool autonomous)
    {
        const string drainId = "$decision-drain";
        var events = state.Time!.DiscreteEvents!;
        var decisions = state.Time.EventDecisions;
        if (decisions is null || decisions.Ready.Count == 0 ||
            !autonomous && !state.PlayerAutoSchedule &&
            !state.Characters.Any(actor => AutonomousDecisions.RequiresManualPlayerCare(state, actor))) return;
        long version = events.Versions.GetValueOrDefault(drainId);
        long? pendingAt = null;
        bool duplicate = false;
        foreach (var scheduled in events.Pending)
        {
            if (scheduled.CorrelationId != drainId || scheduled.Version != version) continue;
            duplicate |= pendingAt.HasValue;
            pendingAt = Math.Min(pendingAt ?? scheduled.DueAt, scheduled.DueAt);
        }
        long now = events.WorldTime;
        long earliest = decisions.BudgetTick == state.Clock.Tick && decisions.BudgetUsed >= state.Rules.DecisionBudget
            ? Math.Max(now,checked((state.Clock.Tick + 1) * DiscreteTime.SecondsPerStep(state))) : now;
        if (!duplicate && pendingAt <= earliest) return;
        var actors = state.Characters.ToDictionary(actor => actor.Id, StringComparer.Ordinal);
        var readiness = new EventDecisions.Readiness(state, autonomous);
        long? due = null;
        foreach (string actorId in decisions.Ready.Keys)
        {
            if (readiness.NextDrainAt(actors[actorId]) is not { } candidate) continue;
            if (due is null || candidate < due.Value) due = candidate;
            if (due == earliest) break;
        }
        if (!duplicate && (due is null || pendingAt <= due)) return;
        // Replace a later wake when work becomes ready early, including schedules saved with duplicate wakes.
        if (pendingAt is { } oldDue)
        {
            queue.Cancel(drainId);
            due = Math.Min(due ?? oldDue, oldDue);
        }
        queue.Schedule(due!.Value, SimulationEventKind.DecisionDrain, drainId);
    }

    private void SyncTrainingEvents(EventScheduler queue)
    {
        WorldPeriodEvents.Sync(state,queue);
        MissionExpiryEvents.Sync(state,queue);
        SocialExpiryEvents.Sync(state,queue);
        SyncMarketEvents(queue);
        SyncScheduledEvents(queue);
        RecoveryEvents.Sync(state,queue);
        foreach(var task in state.LifeSystem?.Work.Where(t=>t.DueAtSeconds is not null)??[])
            if(!state.Time!.DiscreteEvents!.Pending.Any(e=>e.Kind==SimulationEventKind.LifeWork&&e.CorrelationId==task.Intent.Id&&e.Version==state.Time.DiscreteEvents.Versions[e.CorrelationId]))
                queue.Schedule(task.DueAtSeconds!.Value,SimulationEventKind.LifeWork,task.Intent.Id,task.Intent.ActorId);
        foreach(var task in state.Time!.EquipmentRepair?.Work??[])
            if(!state.Time.DiscreteEvents!.Pending.Any(e=>e.Kind==SimulationEventKind.EquipmentRepair&&e.CorrelationId==task.Intent.Id&&e.Version==state.Time.DiscreteEvents.Versions[e.CorrelationId]))
                queue.Schedule(task.DueAt,SimulationEventKind.EquipmentRepair,task.Intent.Id,task.Intent.ActorId);
        SyncMortalTrainingEvents(queue);
    }

    private void SyncMortalTrainingEvents(EventScheduler queue)
    {
        var events = state.Time!.DiscreteEvents!;
        var work = state.MortalTrainingWork;
        var current = events.Pending.Where(item => item.Kind == SimulationEventKind.MortalTraining &&
            item.Version == events.Versions[item.CorrelationId]).ToArray();
        var deadlines = work.Select(task => (task.Intent.Id, task.DueAtSeconds)).ToHashSet();
        foreach (var item in current)
            if (!deadlines.Contains((item.CorrelationId, item.DueAt)))
                queue.Cancel(item.CorrelationId);

        // Cancelling one item invalidates all pending versions for the same action.
        var live = current.Where(item => item.Version == events.Versions[item.CorrelationId])
            .Select(item => (item.CorrelationId, (long?)item.DueAt)).ToHashSet();
        foreach (var task in work)
            if (live.Add((task.Intent.Id, task.DueAtSeconds)))
                queue.Schedule(task.DueAtSeconds!.Value, SimulationEventKind.MortalTraining, task.Intent.Id, task.Intent.ActorId);
    }
    private void SyncMarketEvents(EventScheduler queue)
    {
        if(state.Time?.MarketOrders is not {} market)return;
        var events = state.Time.DiscreteEvents!;
        bool HasCurrentEvent(string key) => events.Pending.Any(item => item.CorrelationId == key && item.Version == events.Versions[key]);
        foreach (var command in market.Commands)
        {
            string key = MarketOrders.CommandKey(command.Intent.Id);
            if (!HasCurrentEvent(key))
                queue.Schedule(command.DueAt, SimulationEventKind.MarketCommand, key, command.Intent.ActorId, command.Intent.Id);
        }
        foreach (var order in market.Orders.Values.Where(order => order.Phase == MarketOrderPhase.Open))
        {
            string key = MarketOrders.ExpiryKey(order.Id);
            if (!HasCurrentEvent(key))
                queue.Schedule(order.ExpiresAt, SimulationEventKind.MarketOrderExpiry, key, order.ActorId, order.Id);
        }
    }
}
