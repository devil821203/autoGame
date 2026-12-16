using Cultivation.AI;
using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class EventDecisions
{
    internal static string RetryKey(string actor)=>"$decision:"+actor;
    internal static void MarketChanged(WorldState world, string regionId, string locationId)
    {
        if (world.Time?.EventDecisions is not {} mode) return;
        var venue=world.Time.MarketOrders?.Settings.Rules.Venues.FirstOrDefault(v=>
            v.RegionId==regionId && v.LocationId==locationId);
        foreach (var actor in world.Characters.Where(a => a.RegionId == regionId && a.DemoLocationId == locationId &&
            a.MonsterKind == MonsterKind.None && a.Health > 0 && (venue is null || MarketOrders.IsAtVenue(world,a,venue))).OrderBy(a => a.Id, StringComparer.Ordinal))
            Request(world,mode,actor,DecisionTrigger.KnownNotification);
    }
    internal static void OrganizationChanged(WorldState w,string organizationId)
    {
        if(w.Time?.EventDecisions is null)return;
        var organization=w.Organizations.SingleOrDefault(o=>o.Id==organizationId);
        if(organization?.LeaderId is not {} leader)return;
        if(w.Characters.Any(a=>a.Id==leader&&a.MonsterKind==MonsterKind.None&&a.Health>0))
            Request(w,leader,DecisionTrigger.StateChanged);
    }
    internal static void SettlementPlanningChanged(WorldState w,SettlementState settlement)
    {
        if(w.Time?.EventDecisions is null)return;
        // Public capacity/workforce changes concern only managers with a stake here.
        // Each manager still reads only the existing rules and assets it may manage.
        var owners=w.OrganizationSites.Where(s=>s.SettlementId==settlement.Id).Select(s=>s.OrganizationId)
            .Concat(settlement.Buildings.Select(b=>b.OwnerOrganizationId??settlement.OrganizationId))
            .Append(settlement.OrganizationId).Distinct(StringComparer.Ordinal).OrderBy(id=>id,StringComparer.Ordinal);
        foreach(string owner in owners)OrganizationChanged(w,owner);
    }
    public static void EnableFresh(WorldState w)
    {
        if(w.Time?.ActionRuntime is null||w.Time.DiscreteEvents is not {WorldTime:0}||w.Time.EventDecisions is not null||w.Time.Charges.Count!=0||w.Pending.Count!=0)
            throw new InvalidOperationException("R3 requires a new idle R2 world; no old-save conversion");
        var mode = new EventDecisionState();
        w.Time.EventDecisions = mode;
        foreach (var actor in w.Characters.Where(a => a.MonsterKind == MonsterKind.None &&
                     (a.Id != w.ControlledCharacterId || w.PlayerAutoSchedule)).OrderBy(a => a.Id, StringComparer.Ordinal))
            Request(w, mode, actor, DecisionTrigger.Startup);
    }
    public static void Request(WorldState w,string actorId,DecisionTrigger reason)
    {
        if(w.Time?.EventDecisions is not {} mode)return;
        if(!Enum.IsDefined(reason))throw new ArgumentException("Invalid decision trigger");
        var actor=w.Characters.SingleOrDefault(a=>a.Id==actorId)??throw new ArgumentException("Unknown decision recipient");
        Request(w,mode,actor,reason);
    }

    // Internal callers may pass a character already resolved from this world's roster.
    internal static void Request(WorldState w,EventDecisionState mode,CharacterState actor,DecisionTrigger reason)
    {
        string actorId=actor.Id;
        // Capture wakes even while the compatibility adapter temporarily suppresses player AI.
        // Drain alone decides whether the player is currently autonomous.
        if(actor.MonsterKind!=MonsterKind.None)return;
        if(mode.Ready.TryGetValue(actorId,out var existing)){existing.Reasons.Add(reason);return;}
        long sequence=mode.NextSequence;mode.NextSequence=checked(sequence+1);
        var events=w.Time!.DiscreteEvents!;
        mode.Ready.Add(actorId,new(actorId,sequence,events.WorldTime,[reason]));
        EventScheduler.Cancel(events,RetryKey(actorId));
    }
    internal static void RecordCandidates(WorldState w,string actorId,IReadOnlyList<(ScoredAction Candidate, string? Rejection)> candidates,ActionIntent? selected,
        KnownMarketFact[] marketKnowledge, DecisionKnowledge[] localKnowledge)
    {
        if(w.Time?.EventDecisions is not {} mode)return;
        mode.Traces.TryGetValue(actorId, out var previous);
        var reasons = previous?.Reasons ?? [];
        mode.Traces[actorId]=new(actorId,w.Time.DiscreteEvents!.WorldTime,reasons,true,selected?.Id,
            [.. previous?.Candidates ?? [], .. candidates.Select(c => new DecisionCandidate(c.Candidate.Intent.Kind, c.Candidate.Intent.TargetId,
                c.Candidate.Score, c.Candidate.Reason, c.Rejection))], "Evaluated shared utility candidates")
            {Knowledge=marketKnowledge,LocalKnowledge=localKnowledge};
    }
    internal static void RecordPriorityCandidate(WorldState world, ActionIntent intent, string reason, string? rejection, double score = 0)
    {
        if (world.Time?.EventDecisions is not { } mode || !mode.Traces.TryGetValue(intent.ActorId, out var trace))
            return;
        mode.Traces[intent.ActorId] = trace with
        {
            Candidates = [.. trace.Candidates, new(intent.Kind, intent.TargetId, score, reason, rejection)]
        };
    }
    internal static void RecordEvaluation(WorldState world, string actorId)
    {
        if (world.Time?.EventDecisions is not { } mode || !mode.Traces.TryGetValue(actorId, out var trace))
            return;
        mode.Evaluations = checked(mode.Evaluations + 1);
        mode.Traces[actorId] = trace with { Evaluated = true };
    }
    private sealed class CountedPlanner(IActionPlanner inner,EventDecisionState state):IActionPlanner
    {
        public IReadOnlyList<ScoredAction> Evaluate(LocalObservation observation){state.PlannerCalls++;return inner.Evaluate(observation);}
    }
    // A running action already owns its completion wake; keep the request without polling.
    // AP-only occupancy instead has a known first available decision window.
    // Read-only view for a single scheduling or selection pass.
    internal sealed class Readiness(WorldState world, bool autonomous)
    {
        private readonly WorldTimeState time = world.Time!;
        private readonly HashSet<string> busy = BusyActors(world);
        private readonly bool battleDelay = WorldPeriodEvents.Enabled(world) && world.Time!.BattleTime.Any(battle => battle.RemainingTicks > 0);

        internal IReadOnlyDictionary<string, ActionPointBudget> Budgets { get; } = world.Time!.Budgets
            .ToDictionary(budget => budget.ActorId, StringComparer.Ordinal);

        private static HashSet<string> BusyActors(WorldState world)
        {
            var state = world.Time!;
            var actors = new HashSet<string>(state.ApRestingActors, StringComparer.Ordinal);
            actors.UnionWith(world.MortalTrainingWork.Select(work => work.Intent.ActorId));
            actors.UnionWith(world.Scheduled.Select(work => work.Intent.ActorId));
            actors.UnionWith(state.Deferred.Select(work => work.Intent.ActorId));
            actors.UnionWith(world.Pending.Select(work => work.Intent.ActorId));
            if (state.MarketOrders is { } orders) actors.UnionWith(orders.Commands.Select(command => command.Intent.ActorId));
            if (state.EquipmentRepair is { } repair)
                foreach (var work in repair.Work)
                {
                    actors.Add(work.Intent.ActorId);
                    actors.Add(work.Intent.TargetId);
                }
            if (world.LifeSystem is { } life)
                foreach (var work in life.Work)
                {
                    actors.Add(work.Intent.ActorId);
                    if (work.Service is { } service) actors.Add(service.ClientId);
                }
            if (world.BoardBattle is { Phase: BoardBattlePhase.Active } battle) actors.UnionWith(battle.Fighters.Select(fighter => fighter.ActorId));
            if (WorldPeriodEvents.Enabled(world)) actors.UnionWith(state.DiscreteEvents!.BattleReleaseDeadlines.Keys);
            return actors;
        }

        internal long? NextDrainAt(CharacterState actor)
        {
            if (PlayerControl.IsControlled(world, actor.Id)
                ? !world.PlayerAutoSchedule && !AutonomousDecisions.RequiresManualPlayerCare(world, actor)
                : !autonomous) return null;
            if (battleDelay || busy.Contains(actor.Id) || actor.Stamina?.Resting == true) return null;
            var mode = time.EventDecisions!;
            long now = time.DiscreteEvents!.WorldTime, step = DiscreteTime.SecondsPerStep(world);
            long busyThrough = Budgets.GetValueOrDefault(actor.Id)?.BusyThroughTick ?? -1;
            long due = Math.Max(now, checked(busyThrough * step));
            if (mode.Traces.TryGetValue(actor.Id, out var previous) && previous.AtSeconds == now ||
                mode.BudgetTick == world.Clock.Tick && mode.BudgetUsed >= world.Rules.DecisionBudget)
                due = Math.Max(due, checked((world.Clock.Tick + 1) * step));
            return due;
        }
    }

    internal static void Drain(WorldState w,IActionPlanner planner,EventScheduler queue,bool autonomous, Action<long>? recordPathTicks = null)
    {
        if (w.Time?.EventDecisions is not { } mode || mode.Ready.Count == 0 ||
            !autonomous && !w.PlayerAutoSchedule && !w.Characters.Any(actor => AutonomousDecisions.RequiresManualPlayerCare(w, actor))) return;
        long now=w.Time.DiscreteEvents!.WorldTime, step=DiscreteTime.SecondsPerStep(w);
        // A retry may precede the compatibility event at the same second; wait for its projection.
        if(now/step!=w.Clock.Tick)return;
        if(mode.BudgetTick!=w.Clock.Tick){mode.BudgetTick=w.Clock.Tick;mode.BudgetUsed=0;}
        int remaining=w.Rules.DecisionBudget-mode.BudgetUsed;if(remaining<=0)return;
        var index=w.Characters.ToDictionary(a=>a.Id,StringComparer.Ordinal);
        var readiness = new Readiness(w, autonomous);
        var selected=new List<DecisionRequest>();
        foreach(var request in mode.Ready.Values.OrderBy(r=>r.Sequence))
        {
            if(readiness.NextDrainAt(index[request.ActorId]) is not {} due||due>now)continue;
            selected.Add(request);if(selected.Count==remaining)break;
        }
        if(selected.Count==0)return;
        foreach(var request in selected)
        {
            mode.Ready.Remove(request.ActorId);
            mode.Traces[request.ActorId]=new(request.ActorId,now,request.Reasons.Order().ToArray(),false,null,[],"Decision request processed");
        }
        mode.BudgetUsed+=selected.Count;
        AutonomousDecisions.Queue(w, new CountedPlanner(planner, mode), requestedActors: selected.Select(r => r.ActorId).ToArray(),
            charactersById: index, budgets: readiness.Budgets, recordPathTicks: recordPathTicks);
        foreach(var request in selected)
        {
            var pending=w.Pending.LastOrDefault(p=>p.Intent.ActorId==request.ActorId);
            var trace=mode.Traces[request.ActorId];
            if(pending is not null)
            {
                var candidates = trace.Candidates;
                if (!candidates.Any(c => c.Kind == pending.Intent.Kind && c.TargetId == pending.Intent.TargetId))
                    candidates = [.. candidates, new(pending.Intent.Kind, pending.Intent.TargetId, 0, pending.Intent.DecisionDetail ?? "Selected by a priority rule", null)];
                mode.Traces[request.ActorId]=trace with {SelectedAction=pending.Intent.Id,Candidates=candidates,Detail=pending.Intent.DecisionDetail??trace.Detail};
            }
            else
            {
                int ticks=w.Time.ActionDriven!.IdleRetryTicks;
                if(w.Performance is {} lod)ticks=Math.Max(ticks,index[request.ActorId].RegionId!=index[w.ControlledCharacterId].RegionId?lod.RemoteIntervalTicks:lod.RegionalIntervalTicks);
                queue.Schedule(checked(now+checked(ticks*step)),SimulationEventKind.DecisionRetry,RetryKey(request.ActorId),request.ActorId);
                mode.Traces[request.ActorId]=trace with {Detail=trace.Evaluated ? "No action selected; scheduled retry" : "Actor unavailable; scheduled retry"};
            }
        }
    }
}
