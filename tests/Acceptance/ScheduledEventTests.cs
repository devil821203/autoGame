using Cultivation.Domain;
using Cultivation.Simulation;
using Cultivation.Persistence;

internal static class ScheduledEventTests
{
    private static void Check(bool ok,string why){if(!ok)throw new Exception(why);}
    private static HexCoord Neighbor(WorldState w,string actor="player"){
        var at=HexNavigation.Position(w.HexMap!,w.Characters.Single(a=>a.Id==actor));
        return w.HexMap!.Tiles.First(t=>at.Neighbors().Contains(t.Coord)&&HexNavigation.Passable(t)&&RegionGeometry.Allows(w.HexMap,at,t.Coord)&&HexNavigation.Cost(w.HexMap,t)==1).Coord;
    }
    private static ActionIntent Travel(string id,string target,string actor="player")=>new(id,actor,target,"travel",1,0,actor=="player"?DecisionSource.Player:DecisionSource.Npc,ActionKind.Travel);
    private static void CheckFailedProduction(ActionKind kind)
    {
        foreach (bool discrete in new[] { false, true })
        {
            bool facility = kind == ActionKind.SectBrew;
            var world = facility ? SectEconomyScenario.Create() : PlayerDemoScenario.Create("生產測試");
            world.TestProcurement = null;
            world.SectPayroll = null;
            world.SectDuty = null;
            int index = world.Characters.FindIndex(actor => actor.Id == "player");
            world.Characters[index] = world.Characters[index] with { DemoLocationId = "alchemy", AlchemyChance = double.Epsilon };
            if (facility)
            {
                world.SectWorkAssignments.Add(new("player", "sect", "pill"));
                world.SectFacilities = world.SectFacilities! with { ReservedHerbs = 0 };
            }
            string supplier = facility ? "sect" : "player";
            world.Ledger.Add(new(world.NextSequence++, 0, "failed-production-fixture", "$genesis", supplier, "herb",
                world.Rules.HerbsPerPill, "Genesis"));
            long herbs = Inventory.Balance(world, supplier, "herb");
            long pills = Inventory.Balance(world, supplier, "pill");
            if (discrete)
            {
                var config = GameConfiguration.Find();
                var driven = config.Read<ActionDrivenRules>("time/action-driven.json");
                world.Time = new()
                {
                    Rules = config.Read<TimeRules>("time/calendar.json") with
                        { TicksPerDay = driven.MinutesPerDay!.Value / driven.MinutesPerActionPoint!.Value },
                    ActionDriven = driven,
                    IndependentLifeEvents = true,
                    IndependentScheduledEvents = true
                };
                DiscreteTime.EnableFresh(world);
                ActionLifecycle.EnableFresh(world);
                EventDecisions.EnableFresh(world);
            }

            var work = new ActionIntent("failed-production", "player", kind == ActionKind.SectBrew ? "alchemy" : "player",
                "herb", 1, 0, DecisionSource.Player, kind, Plan: new("player", "Produce then sell", [kind, ActionKind.Sell], 20));
            var engine = new SimulationEngine(world);
            string? error = ActionValidator.Validate(engine.Snapshot(), work);
            Check(error is null, "Production fixture is invalid: " + error);
            engine.Submit(work);
            if (discrete) engine.AdvanceTo(0);
            else Check(engine.Step().Single().Accepted, "Production did not start");
            var pending = engine.Snapshot();
            var task = pending.Scheduled.Single(entry => entry.Intent.Id == work.Id);
            var restored = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(pending)));
            if (discrete)
            {
                engine.AdvanceTo(task.DueAtSeconds!.Value);
                restored.AdvanceTo(task.DueAtSeconds.Value);
            }
            else while (engine.Snapshot().Clock.Tick < task.DueTick) { engine.Step(); restored.Step(); }

            var complete = engine.Snapshot();
            Check(WorldCodec.Digest(complete) == WorldCodec.Digest(restored.Snapshot()), "Production failure changed after reload");
            Check(Inventory.Balance(complete, supplier, "herb") == herbs - world.Rules.HerbsPerPill &&
                Inventory.Balance(complete, supplier, "pill") == pills, "Failure changed the original cost or output");
            Check(complete.Plans.All(plan => plan.ActorId != work.ActorId), "Failed production advanced the sales plan");
            if (discrete)
            {
                var wake = complete.Time!.EventDecisions!.Ready[work.ActorId];
                Check(wake.Reasons.Contains(DecisionTrigger.Interrupted) && !wake.Reasons.Contains(DecisionTrigger.ActionCompleted),
                    "Failed production announced successful completion");
            }
        }
    }
    public static IEnumerable<(string Name,Action Body)> Cases=>new (string,Action)[]{
        ("Failed personal production abandons the accepted sales plan", () => CheckFailedProduction(ActionKind.Brew)),
        ("Failed facility production abandons the accepted sales plan", () => CheckFailedProduction(ActionKind.SectBrew)),
        ("Scheduled seconds one hex preserves full duration from minute seventeen",()=>{
            var w=LifeEventScenario.Create();var target=Neighbor(w);var e=new SimulationEngine(w);e.AdvanceTo(1020);var before=e.Snapshot().Characters.Single(a=>a.Id=="player").HexPosition;
            e.Submit(Travel("one-hex",target.ToString()));e.AdvanceTo(1619);Check(e.Snapshot().Characters.Single(a=>a.Id=="player").HexPosition==before,"Early arrival");e.AdvanceTo(1620);
            Check(e.Snapshot().Characters.Single(a=>a.Id=="player").HexPosition==target&&e.Snapshot().Scheduled.Count==0,"Missing exact arrival");
        }),
        ("Scheduled seconds interactive cross-region route advances each segment without grid rounding",()=>{
            var w=LifeEventScenario.Create();string target=RegionGeometry.PlaceId(w.HexMap!,w.HexMap!.Regional!.Regions[1].Id,"town");long ticks=HexNavigation.Duration(w,w.Characters.Single(a=>a.Id=="player"),target);
            var e=new SimulationEngine(w);e.AdvanceTo(1020);var result=e.ExecutePlayerActivity(Travel("cross-region-precise",target));Check(result.Accepted,result.ToString());
            var final=e.Snapshot();Check(e.WorldTimeSeconds==1020+ticks*DiscreteTime.SecondsPerStep(w)&&final.Characters.Single(a=>a.Id=="player").RegionId==w.HexMap.Regional.Regions[1].Id,"Route timing or region incorrect");
            Check(final.Time!.Charges.Single(c=>c.ActionId=="cross-region-precise").Cost==ticks,"Travel charged more than once");
        }),
        ("Scheduled seconds gathering reserves once and completes exactly from off-grid start",()=>{
            var w=LifeEventScenario.Create();var region=w.HexMap!.Regional!.Regions[1];int n=w.Characters.FindIndex(a=>a.Id=="player");w.Characters[n]=w.Characters[n] with{RegionId=region.Id,HexPosition=region.Resource,DemoLocationId="grove"};
            long stock=Inventory.Balance(w,"player","herb");var e=new SimulationEngine(w);e.AdvanceTo(1020);var i=new ActionIntent("precise-gather","player","grove","herb",1,0,DecisionSource.Player,ActionKind.Gather);
            Check(ActionValidator.Validate(e.Snapshot(),i) is null,"Gather rejected: "+ActionValidator.Validate(e.Snapshot(),i));e.Submit(i);e.AdvanceTo(1020);long due=e.Snapshot().Scheduled.Single().DueAtSeconds!.Value;
            e.AdvanceTo(due-1);Check(Inventory.Balance(e.Snapshot(),"player","herb")==stock,"Early gather");e.AdvanceTo(due);Check(Inventory.Balance(e.Snapshot(),"player","herb")==stock+1,"Gather output missing");e.AdvanceTo(due+1200);Check(Inventory.Balance(e.Snapshot(),"player","herb")==stock+1,"Repeated gather");
        }),
        ("Scheduled seconds deferred transfer waits its full duration and keeps shared validation",()=>{
            var e=new SimulationEngine(LifeEventScenario.Create());e.AdvanceTo(1020);long stock=Inventory.Balance(e.Snapshot(),"npc:03","iron-material");
            e.Submit(new("precise-transfer","player","npc:03","iron-material",1,0,DecisionSource.Player));e.AdvanceTo(1619);Check(Inventory.Balance(e.Snapshot(),"npc:03","iron-material")==stock,"Early transfer");e.AdvanceTo(1620);Check(Inventory.Balance(e.Snapshot(),"npc:03","iron-material")==stock+1,"Deferred transfer rejected");
        }),
        ("A completed NPC wait advances only the plan accepted with that action, including after reload", () =>
        {
            const string actor = "npc:03";
            const string actionId = "plan-owned-wait";
            foreach (var (attachPlan, replacePlan) in new[] { (false, false), (true, true), (true, false) })
            {
                var world = LifeEventScenario.Create();
                var plan = new NpcPlan(actor, "Wait before gathering", [ActionKind.Wait, ActionKind.Gather], 25);
                world.Plans.Add(plan);
                var engine = new SimulationEngine(world);
                engine.AdvanceTo(1020);
                var wait = new ActionIntent(actionId, actor, actor, "time", 1, 0, DecisionSource.Npc, ActionKind.Wait,
                    Plan: attachPlan ? plan : null);
                Check(ActionValidator.Validate(engine.Snapshot(), wait) is null, "Wait fixture is invalid");
                engine.Submit(wait);
                engine.AdvanceTo(1020);

                var pending = engine.Snapshot();
                long deadline = pending.Time!.Deferred.Single(work => work.Intent.Id == actionId).DueAtSeconds!.Value;
                if (replacePlan)
                {
                    pending.Plans.RemoveAll(current => current.ActorId == actor);
                    pending.Plans.Add(plan with { Goal = "Wait before travelling", Steps = [ActionKind.Wait, ActionKind.Travel] });
                }
                var direct = new SimulationEngine(pending);
                var restored = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(pending)));
                direct.AdvanceTo(deadline);
                restored.AdvanceTo(deadline);

                var completed = direct.Snapshot();
                Check(WorldCodec.Digest(completed) == WorldCodec.Digest(restored.Snapshot()), "Plan ownership changed across a save");
                Check(completed.Events.Count(entry => entry.Kind == "WaitCompleted" && entry.ActionId == actionId) == 1,
                    "The wait must complete exactly once");
                var expected = replacePlan ? new[] { ActionKind.Wait, ActionKind.Travel } :
                    attachPlan ? [ActionKind.Gather] : new[] { ActionKind.Wait, ActionKind.Gather };
                var actual = completed.Plans.Single(current => current.ActorId == actor).Steps;
                Check(actual.SequenceEqual(expected),
                    $"Wait plan mismatch (attached={attachPlan}, replaced={replacePlan}): {string.Join(", ", actual)}");
            }
        }),
        ("Scheduled and deferred equal-time work follows accepted global sequence",()=>{
            foreach(bool scheduledFirst in new[]{true,false}){
                var w=LifeEventScenario.Create();var e=new SimulationEngine(w);e.AdvanceTo(1020);var trip=Travel("mixed-trip",Neighbor(w,"npc:03").ToString(),"npc:03");var transfer=new ActionIntent("mixed-transfer","player","npc:04","iron-material",1,0,DecisionSource.Player);
                if(scheduledFirst){e.Submit(trip);e.Submit(transfer);}else{e.Submit(transfer);e.Submit(trip);}e.AdvanceTo(1620);
                var rows=e.Snapshot().Events.Where(r=>r.Kind is "ScheduledWorkResolved" or "DeferredWorkResolved").Select(r=>r.ActionId).ToArray();
                Check(rows.SequenceEqual(scheduledFirst?new[]{trip.Id,transfer.Id}:new[]{transfer.Id,trip.Id}),"Same-time order changed");
            }
        }),
        ("Market posting resolves the accepted NPC plan on opening or refund, including after reload", () =>
        {
            const string actor = "npc:03";
            const string orderId = "planned-market-posting";
            foreach (bool rejectAtCompletion in new[] { false, true })
            {
                var world = MarketOrderTests.Fresh();
                var order = MarketOrderTests.Post(orderId, actor, true, 3) with
                {
                    Plan = new(actor, "Post order then travel", [ActionKind.PlaceMarketBuy, ActionKind.Travel], 20)
                };
                long cash = Inventory.Balance(world, actor, "spirit-stone");
                var engine = new SimulationEngine(world);
                Check(ActionValidator.Validate(engine.Snapshot(), order) is null, "Market plan fixture is invalid");
                engine.Submit(order);
                engine.AdvanceTo(0);
                var pending = engine.Snapshot();
                var command = pending.Time!.MarketOrders!.Commands.Single(item => item.Intent.Id == orderId);
                Check(Inventory.Balance(pending, actor, "spirit-stone") == cash - 3, "Order did not reserve the bid");
                if (rejectAtCompletion)
                {
                    int index = pending.Characters.FindIndex(character => character.Id == actor);
                    var traveller = pending.Characters[index];
                    var grove = RegionGeometry.Resolve(pending.HexMap!, traveller, "grove")
                        ?? throw new InvalidOperationException("Market fixture needs a grove");
                    pending.Characters[index] = traveller with { DemoLocationId = "grove", HexPosition = grove };
                }
                var direct = new SimulationEngine(pending);
                var restored = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(pending)));
                direct.AdvanceTo(command.DueAt);
                restored.AdvanceTo(command.DueAt);

                var settled = direct.Snapshot();
                Check(WorldCodec.Digest(settled) == WorldCodec.Digest(restored.Snapshot()), "Market plan changed across a save");
                var orderState = settled.Time!.MarketOrders!.Orders[orderId];
                var activePlan = settled.Plans.SingleOrDefault(plan => plan.ActorId == actor);
                if (rejectAtCompletion)
                {
                    Check(orderState.Phase == MarketOrderPhase.Failed && Inventory.Balance(settled, actor, "spirit-stone") == cash,
                        "Rejected order did not refund its bid");
                    Check(activePlan is null, "Rejected posting left its plan active");
                }
                else
                {
                    Check(orderState.Phase == MarketOrderPhase.Open && orderState.Remaining == 1 &&
                        Inventory.Balance(settled, actor, "spirit-stone") == cash - 3, "Posting should keep the unfilled bid open");
                    Check(activePlan is not null && activePlan.Steps.SequenceEqual([ActionKind.Travel]),
                        "Successful posting did not advance its plan");
                }
            }
        }),
        ("Scheduled work validates a unique current event and discards obsolete versions", () => {
            var world = LifeEventScenario.Create();
            var engine = new SimulationEngine(world);
            engine.AdvanceTo(1020);
            var trip = Travel("versioned-trip", Neighbor(world, "npc:03").ToString(), "npc:03");
            var transfer = new ActionIntent("versioned-transfer", "player", "npc:04", "iron-material", 1, 0, DecisionSource.Player);
            engine.Submit(trip);
            engine.Submit(transfer);
            engine.AdvanceTo(1020);
            var saved = engine.Snapshot();
            var events = saved.Time!.DiscreteEvents!;
            var scheduled = events.Pending.Single(e => e.Kind == SimulationEventKind.ScheduledWork && e.CorrelationId == trip.Id);
            var deferred = events.Pending.Single(e => e.Kind == SimulationEventKind.DeferredWork && e.CorrelationId == transfer.Id);

            var duplicate = WorldCodec.Clone(saved);
            new EventScheduler(duplicate.Time!.DiscreteEvents!).Schedule(scheduled.DueAt, scheduled.Kind, scheduled.CorrelationId, scheduled.ActorId, scheduled.Detail);
            try { _ = new SimulationEngine(duplicate); throw new Exception("Duplicate current completion accepted"); }
            catch (InvalidDataException error) when (error.Message == "Scheduled work deadline/event mismatch") { }

            var wrongSequence = WorldCodec.Clone(saved);
            var pending = wrongSequence.Time!.DiscreteEvents!.Pending;
            pending[pending.IndexOf(deferred)] = deferred with { Detail = "different-sequence" };
            try { _ = new SimulationEngine(wrongSequence); throw new Exception("Mismatched deferred completion accepted"); }
            catch (InvalidDataException error) when (error.Message == "Scheduled work deadline/event mismatch") { }

            var queue = new EventScheduler(events);
            queue.Cancel(scheduled.CorrelationId);
            queue.Schedule(scheduled.DueAt, scheduled.Kind, scheduled.CorrelationId, scheduled.ActorId, scheduled.Detail);
            var actions = saved.Time.ActionRuntime!.Actions;
            actions[trip.Id] = actions[trip.Id] with { Version = events.Versions[trip.Id] };
            queue.Schedule(scheduled.DueAt, SimulationEventKind.ScheduledWork, "obsolete-orphan");
            queue.Schedule(scheduled.DueAt, SimulationEventKind.ScheduledWork, "obsolete-orphan");
            var resumed = new SimulationEngine(saved);
            resumed.AdvanceTo(scheduled.DueAt);
            var finished = resumed.Snapshot();
            Check(finished.Time!.DiscreteEvents!.Versions["obsolete-orphan"] == 2, "Multiple obsolete events changed cancellation behavior");
            var completions = finished.Events.Where(e => e.Kind is "ScheduledWorkResolved" or "DeferredWorkResolved").Select(e => e.ActionId);
            Check(completions.SequenceEqual(new[] { trip.Id, transfer.Id }), "Background event invalidation changed completion order or repeated an action");
        }),
        ("Scheduled construction consumes reserved funds at exact event without invalid building timestamp",()=>{
            var w=LifeEventScenario.Create();var def=w.HexMap!.BuildingDefinitions.First(d=>d.Kind==OrganizationKind.Sect);var tile=w.HexMap.Tiles.First(t=>t.LocalOrganizationId=="sect"&&HexNavigation.Passable(t)&&!w.HexMap.Buildings.Any(b=>b.Coord==t.Coord));
            var e=new SimulationEngine(w);e.AdvanceTo(1020);var i=new ActionIntent("precise-build","player",tile.Coord.ToString(),"spirit-stone",def.Cost,0,DecisionSource.Player,ActionKind.ConstructBuilding,MissionId:def.Id,OrganizationId:"sect");
            Check(ActionValidator.Validate(e.Snapshot(),i) is null,"Build invalid: "+ActionValidator.Validate(e.Snapshot(),i));e.Submit(i);e.AdvanceTo(1020);long due=e.Snapshot().Scheduled.Single().DueAtSeconds!.Value;e.AdvanceTo(due-1);
            Check(e.Snapshot().HexMap!.Buildings.Single(b=>b.Id==i.Id).Status==BuildingStatus.Constructing,"Early build");e.AdvanceTo(due);Check(e.Snapshot().HexMap!.Buildings.Single(b=>b.Id==i.Id).Status==BuildingStatus.Complete,"Missing build");
        }),
        ("Scheduled cross-region closure interrupts at current tile without refunding paid travel AP",()=>{
            var w=LifeEventScenario.Create();var route=w.HexMap!.Regional!.Routes[0];string target=RegionGeometry.PlaceId(w.HexMap,w.HexMap.Regional.Regions[1].Id,"town");long cost=HexNavigation.Duration(w,w.Characters.Single(a=>a.Id=="player"),target);
            var e=new SimulationEngine(w);e.AdvanceTo(1020);e.Submit(Travel("blocked-precise",target));e.AdvanceTo(1020);
            for(int n=0;n<w.HexMap.Tiles.Count;n++){
                var s=e.Snapshot();if(s.HexMap!.Journeys.Single().Remaining[0]==route.To)break;e.AdvanceTo(s.Scheduled.Single().DueAtSeconds!.Value);
            }
            w=e.Snapshot();Check(w.HexMap!.Journeys.Single().Remaining[0]==route.To,"Did not reach route boundary");long due=w.Scheduled.Single().DueAtSeconds!.Value;
            w.HexMap.Regional!.Routes[0]=route with{Open=false};e=new(w);e.AdvanceTo(due);var final=e.Snapshot();
            Check(final.Characters.Single(a=>a.Id=="player").HexPosition==route.From&&final.Scheduled.Count==0&&final.Time!.ActionRuntime!.Actions["blocked-precise"].Phase==ActionPhase.Interrupted,"Travel did not interrupt");
            Check(final.Time!.Budgets.Single(b=>b.ActorId=="player").Remaining==final.Time.Rules.DailyActionPoints-cost,"Travel AP was refunded or charged twice");
        }),
        ("Scheduled construction cancel invalidates pending completion and refunds only once",()=>{
            var w=LifeEventScenario.Create();var def=w.HexMap!.BuildingDefinitions.First(d=>d.Kind==OrganizationKind.Sect);int definition=w.HexMap.BuildingDefinitions.IndexOf(def);w.HexMap.BuildingDefinitions[definition]=def with{Ticks=10};
            // Preserve a long existing timed cost solely in this cancellation fixture.
            w.Time!.Costs[ActionKind.ConstructBuilding]=10;
            var tile=w.HexMap.Tiles.First(t=>t.LocalOrganizationId=="sect"&&HexNavigation.Passable(t)&&!w.HexMap.Buildings.Any(b=>b.Coord==t.Coord));long money=Inventory.Balance(w,"sect","spirit-stone");
            var e=new SimulationEngine(w);e.AdvanceTo(1020);e.Submit(new("cancelled-precise-build","player",tile.Coord.ToString(),"spirit-stone",def.Cost,0,DecisionSource.Player,ActionKind.ConstructBuilding,MissionId:def.Id,OrganizationId:"sect"));e.AdvanceTo(1020);w=e.Snapshot();
            int n=w.Time!.Budgets.FindIndex(b=>b.ActorId=="player");w.Time.Budgets[n]=w.Time.Budgets[n] with{BusyThroughTick=w.Clock.Tick};e=new(w);
            e.Submit(new("cancel-precise-build","player","cancelled-precise-build","spirit-stone",1,0,DecisionSource.Player,ActionKind.CancelBuilding,OrganizationId:"sect"));e.AdvanceTo(7620);
            var final=e.Snapshot();Check(final.HexMap!.Buildings.Single(b=>b.Id=="cancelled-precise-build").Status==BuildingStatus.Cancelled&&final.Ledger.Count(r=>r.ActionId=="cancelled-precise-build"&&r.Reason=="BuildingRefund"&&r.Quantity==def.Cost)==1,"Cancel refund or state incorrect: "+string.Join(";",final.Events.Where(r=>r.Kind=="Rejected"||r.Kind=="TimedCompletionRejected").Select(r=>r.Detail)));
            Check(!final.Events.Any(r=>r.ActionId=="cancelled-precise-build"&&r.Kind=="BuildingCompleted"),"Cancelled event completed");
        }),
        ("Interrupted NPC travel discards the destination plan and wakes an interruption decision", () =>
        {
            const string actor = "npc:03";
            const string order = "blocked-npc-plan";
            var world = LifeEventScenario.Create();
            var map = world.HexMap!;
            var route = map.Regional!.Routes[0];
            var destination = RegionGeometry.PlaceId(map, map.Regional.Regions[1].Id, "town");
            var engine = new SimulationEngine(world);
            engine.AdvanceTo(1020);
            engine.Submit(Travel(order, destination, actor) with
            {
                Plan = new(actor, "Travel for supplies", [ActionKind.Travel, ActionKind.Buy], 100)
            });
            engine.AdvanceTo(1020);
            var started = engine.Snapshot();
            Check(started.Plans.Single(plan => plan.ActorId == actor).Steps.Count == 2, "Travel plan did not start");
            while (engine.Snapshot().HexMap!.Journeys.Single(trip => trip.ActorId == actor).Remaining[0] != route.To)
                engine.AdvanceTo(engine.Snapshot().Scheduled.Single(task => task.Intent.Id == order).DueAtSeconds!.Value);

            var atBorder = engine.Snapshot();
            var due = atBorder.Scheduled.Single(task => task.Intent.Id == order).DueAtSeconds!.Value;
            atBorder.HexMap!.Regional!.Routes[0] = route with { Open = false };
            var direct = new SimulationEngine(atBorder);
            var restored = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(atBorder)));
            direct.AdvanceTo(due);
            restored.AdvanceTo(due);

            var interrupted = direct.Snapshot();
            Check(WorldCodec.Digest(interrupted) == WorldCodec.Digest(restored.Snapshot()), "Interrupted travel changed across a save");
            Check(interrupted.Characters.Single(character => character.Id == actor).HexPosition == route.From,
                "Interrupted NPC reached the destination");
            Check(interrupted.Time!.ActionRuntime!.Actions[order].Phase == ActionPhase.Interrupted,
                "Interrupted NPC action did not terminate");
            Check(interrupted.Plans.All(plan => plan.ActorId != actor), "Failed travel advanced the purchase plan");
            var wake = interrupted.Time.EventDecisions!.Ready[actor];
            Check(wake.Reasons.Contains(DecisionTrigger.Interrupted) && !wake.Reasons.Contains(DecisionTrigger.ActionCompleted),
                "The NPC received a successful completion trigger for an interrupted trip");
            Check(interrupted.Events.Any(entry => entry.Kind == "PlanInvalidated" && entry.ActionId == actor),
                "The abandoned plan has no diagnostic event");

            direct.AdvanceTo(due, autonomous: true);
            var decision = direct.Snapshot().Time!.EventDecisions!.Traces[actor];
            Check(decision.Evaluated && decision.Reasons.Contains(DecisionTrigger.Interrupted),
                "The NPC did not reconsider the interrupted trip at the next decision");
        }),
        ("Latest scheduled travel snapshot resumes the same remaining path and seconds",()=>{
            var w=LifeEventScenario.Create();var region=w.HexMap!.Regional!.Regions[1];var e=new SimulationEngine(w);e.AdvanceTo(1020);e.Submit(Travel("travel-snapshot",RegionGeometry.PlaceId(w.HexMap,region.Id,"town")));e.AdvanceTo(1700);
            var snapshot=e.Snapshot();var replay=new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(snapshot)));e.AdvanceTo(24000);replay.AdvanceTo(24000);
            Check(WorldCodec.Digest(e.Snapshot())==WorldCodec.Digest(replay.Snapshot()),"Latest snapshot continuation changed");
        })
    };
}
