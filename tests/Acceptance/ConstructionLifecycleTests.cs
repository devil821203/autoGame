using Cultivation.Domain;
using Cultivation.Simulation;
using Cultivation.Persistence;

internal static class ConstructionLifecycleTests
{
    private sealed record MineTestStock(long InitialMineral);
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    private static (WorldState,ActionIntent) Fixture(){
        var w=LifeEventScenario.Create();var def=w.HexMap!.BuildingDefinitions.First(d=>d.Kind==OrganizationKind.Sect);int n=w.HexMap.BuildingDefinitions.IndexOf(def);w.HexMap.BuildingDefinitions[n]=def with {Ticks=10};w.Time!.Costs[ActionKind.ConstructBuilding]=10;
        var tile=w.HexMap.Tiles.First(t=>t.LocalOrganizationId=="sect"&&HexNavigation.Passable(t)&&!w.HexMap.Buildings.Any(b=>b.Coord==t.Coord));
        return (w,new("r2-building","player",tile.Coord.ToString(),"spirit-stone",def.Cost,0,DecisionSource.Player,ActionKind.ConstructBuilding,MissionId:def.Id,OrganizationId:"sect"));
    }
    private static SimulationEngine Start(WorldState w,ActionIntent i){var e=new SimulationEngine(w);e.AdvanceTo(1020);e.Submit(i);e.AdvanceTo(1020);return e;}
    public static IEnumerable<(string Name,Action Body)> Cases=>new (string,Action)[]{
        ("W3 isolated mine builds, extracts its finite deposit and cannot issue twice", () =>
        {
            var world = LifeEventScenario.Create();
            var map = world.HexMap!;
            var configuration = GameConfiguration.Find();
            var mine = configuration.Read<BuildingDefinition>("buildings/mine-test.json");
            var stock = configuration.Read<MineTestStock>("buildings/mine-test-stock.json");
            Check(stock.InitialMineral == 1, "Depletion fixture requires the last unit of mineral");
            world.Items.Add(configuration.Read<List<ItemDefinition>>("settlements/items.json")
                .Single(item => item.Id == "mineral"));
            map.BuildingDefinitions.Add(mine);
            var tile = map.Tiles.First(t => t.LocalOrganizationId == "sect" && HexNavigation.Passable(t) &&
                !map.Buildings.Any(b => b.Coord == t.Coord));
            int player = world.Characters.FindIndex(actor => actor.Id == "player");
            var region = map.Regional!.Regions.Single(r => r.Id == world.Characters[player].RegionId);
            world.Ledger.Add(new(world.NextSequence++, 0, "w3-deposit", "$genesis", region.ResourceOwner,
                "mineral", stock.InitialMineral, "Genesis"));
            var intent = new ActionIntent("w3-test-mine", "player", tile.Coord.ToString(), "spirit-stone",
                mine.Cost, 0, DecisionSource.Player, ActionKind.ConstructBuilding, MissionId: mine.Id, OrganizationId: "sect");
            var gather = new ActionIntent("w3-extract", "player", intent.Id, "mineral", 1, 0,
                DecisionSource.Player, ActionKind.Gather);
            var engine = Start(world, intent);
            var pending = engine.Snapshot();
            Check(pending.HexMap!.Buildings.Single(b => b.Id == intent.Id).Status == BuildingStatus.Constructing &&
                pending.Time!.ActionRuntime!.Reservations[intent.Id + ":building-funds"].Remaining == mine.Cost,
                "Mine did not reserve construction funds");
            long due = pending.Scheduled.Single(t => t.Intent.Id == intent.Id).DueAtSeconds!.Value;
            engine.AdvanceTo(due);
            var complete = engine.Snapshot();
            Check(complete.HexMap!.Buildings.Single(b => b.Id == intent.Id).Status == BuildingStatus.Complete &&
                complete.Ledger.Count(entry => entry.ActionId == intent.Id && entry.Reason == "BuildingConsumed") == 1,
                "Mine did not complete and settle exactly once");
            Check(ActionValidator.Validate(complete, gather) is not null, "Mining was allowed from a remote tile");
            player = complete.Characters.FindIndex(actor => actor.Id == "player");
            complete.Characters[player] = complete.Characters[player] with { HexPosition = tile.Coord, DemoLocationId = tile.Coord.ToString() };
            long initialInventory = Inventory.Balance(complete, "player", "mineral");
            engine = new SimulationEngine(WorldCodec.Clone(complete));
            engine.Submit(gather);
            engine.AdvanceTo(due);
            var extracting = engine.Snapshot();
            long extractDue = extracting.Scheduled.Single(t => t.Intent.Id == gather.Id).DueAtSeconds!.Value;
            Check(Inventory.Balance(extracting, region.ResourceOwner, "mineral") == 0 &&
                Inventory.Balance(extracting, "player", "mineral") == initialInventory &&
                extracting.Time!.ActionRuntime!.Reservations[gather.Id + ":gather-resource"].Remaining == 1,
                "The last mineral was not reserved before delivery");
            engine.AdvanceTo(extractDue);
            engine.Submit(gather);
            engine.Submit(gather with { Id = "w3-depleted" });
            engine.AdvanceTo(extractDue);
            var exhausted = engine.Snapshot();
            Check(Inventory.Balance(exhausted, "player", "mineral") == initialInventory + 1 &&
                Inventory.Balance(exhausted, region.ResourceOwner, "mineral") == 0 &&
                exhausted.Ledger.Count(entry => entry.ActionId == gather.Id && entry.Reason == "Gathered") == 1 &&
                !exhausted.Time!.ActionRuntime!.Actions.ContainsKey("w3-depleted"), "Mine overproduced or delivered twice");
            WorldIntegrity.Validate(exhausted);
        }),
        ("R2 historical construction remains in old mode",()=>{
            var w=RegionalWorldScenario.Create();var def=w.HexMap!.BuildingDefinitions.First(d=>d.Kind==OrganizationKind.Sect);var tile=w.HexMap.Tiles.First(t=>t.LocalOrganizationId=="sect"&&HexNavigation.Passable(t)&&!w.HexMap.Buildings.Any(b=>b.Coord==t.Coord));
            var i=new ActionIntent("legacy-building","player",tile.Coord.ToString(),"spirit-stone",def.Cost,0,DecisionSource.Player,ActionKind.ConstructBuilding,MissionId:def.Id,OrganizationId:"sect");
            var e=new SimulationEngine(w);e.Submit(i);e.AdvanceTo(0);w=e.Snapshot();Check(!w.Time!.ActionRuntime!.Actions.ContainsKey(i.Id),"Historical construction mode changed");
            var task=w.Scheduled.Single(t=>t.Intent.Id==i.Id);e.AdvanceTo(task.DueTick*DiscreteTime.SecondsPerStep(w));Check(e.Snapshot().HexMap!.Buildings.Single(b=>b.Id==i.Id).Status==BuildingStatus.Complete,"Historical construction stopped");
        }),
        ("R2 construction suspension preserves funds and resumes",()=>{
            var (world,i)=Fixture();
            var plan = new NpcPlan(i.ActorId, "Build before travelling", [ActionKind.ConstructBuilding, ActionKind.Travel], 30, i.MissionId);
            i = i with { Plan = plan };
            var e=Start(world,i);var w=e.Snapshot();long due=w.Scheduled.Single(t=>t.Intent.Id==i.Id).DueAtSeconds!.Value;
            int n=w.HexMap!.Tiles.FindIndex(t=>t.Coord==w.HexMap.Buildings.Single(b=>b.Id==i.Id).Coord);w.HexMap.Tiles[n]=w.HexMap.Tiles[n] with {LocalOrganizationId=null};
            e=new SimulationEngine(w);e.AdvanceTo(due);w=e.Snapshot();
            Check(w.HexMap!.Buildings.Single(b=>b.Id==i.Id).Status==BuildingStatus.Suspended&&w.Time!.ActionRuntime!.Actions[i.Id].Phase==ActionPhase.Running&&w.Time.ActionRuntime.Reservations[i.Id+":building-funds"].Remaining==i.Quantity,"Suspension lost resources");
            Check(w.Plans.Single(candidate => candidate.ActorId == i.ActorId).Steps.SequenceEqual(plan.Steps),
                "Suspended construction advanced its plan before completion");
            var decisions = w.Time?.EventDecisions ?? throw new InvalidOperationException("Missing decision fixture");
            Check(decisions.Ready.GetValueOrDefault(i.ActorId)?.Reasons.Contains(DecisionTrigger.ActionCompleted) != true,
                "Suspended construction notified the planner of a successful completion");
            w.HexMap.Tiles[n]=w.HexMap.Tiles[n] with {LocalOrganizationId="sect"};long next=w.Scheduled.Single(t=>t.Intent.Id==i.Id).DueAtSeconds!.Value;e=new SimulationEngine(w);e.AdvanceTo(next);
            var restored = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(w)));
            restored.AdvanceTo(next);
            var completed = e.Snapshot();
            Check(completed.Time!.ActionRuntime!.Actions[i.Id].Phase==ActionPhase.Completed,"Construction failed to resume");
            Check(completed.Plans.Single(candidate => candidate.ActorId == i.ActorId).Steps.SequenceEqual([ActionKind.Travel]) &&
                WorldCodec.Digest(completed) == WorldCodec.Digest(restored.Snapshot()), "Resumed construction did not settle its plan identically after reload");
        }),
        ("R2 construction JSON and SQLite continuation",()=>{
            var (world,i)=Fixture();var w=Start(world,i).Snapshot();long due=w.Scheduled.Single(t=>t.Intent.Id==i.Id).DueAtSeconds!.Value;
            string dir=Path.Combine(Path.GetTempPath(),"r2-building-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
            try{foreach(IWorldStore store in new IWorldStore[]{new JsonWorldStore(),new SqliteWorldStore()}){string path=Path.Combine(dir,store.GetType().Name);store.Save(path,w);var a=new SimulationEngine(w);var b=new SimulationEngine(store.Load(path));a.AdvanceTo(due);b.AdvanceTo(due);Check(WorldCodec.Digest(a.Snapshot())==WorldCodec.Digest(b.Snapshot())&&b.Snapshot().Time!.ActionRuntime!.Actions[i.Id].Phase==ActionPhase.Completed,"Construction continuation differs");}}
            finally{foreach(string file in Directory.GetFiles(dir))File.Delete(file);Directory.Delete(dir);}
        }),
        ("R2 construction reserves funds and completes once",()=>{
            var (world,i)=Fixture();var e=Start(world,i);var w=e.Snapshot();var a=w.Time!.ActionRuntime!.Actions[i.Id];var r=w.Time.ActionRuntime.Reservations[i.Id+":building-funds"];
            Check(a.Phase==ActionPhase.Running&&r.OwnerId=="sect"&&r.Remaining==i.Quantity,"Missing construction reservation");long due=w.Scheduled.Single(t=>t.Intent.Id==i.Id).DueAtSeconds!.Value;
            e.AdvanceTo(due-1);Check(e.Snapshot().HexMap!.Buildings.Single(b=>b.Id==i.Id).Status==BuildingStatus.Constructing,"Early completion");e.AdvanceTo(due);w=e.Snapshot();
            Check(w.Time!.ActionRuntime!.Actions[i.Id].Phase==ActionPhase.Completed&&w.Time.ActionRuntime.Reservations[r.Id].Consumed==i.Quantity&&w.HexMap!.Buildings.Single(b=>b.Id==i.Id).Status==BuildingStatus.Complete&&w.Ledger.Count(x=>x.ActionId==i.Id&&x.Reason=="BuildingConsumed")==1,"Incorrect settlement");
        }),
        ("R2 construction cancellation refunds and invalidates completion",()=>{
            var (world,i)=Fixture();
            i = i with { Plan = new(i.ActorId, "Build before travelling", [ActionKind.ConstructBuilding, ActionKind.Travel], 30, i.MissionId) };
            var e=Start(world,i);var w=e.Snapshot();long balance=Inventory.Balance(w,"sect","spirit-stone")+i.Quantity;long due=w.Scheduled.Single(t=>t.Intent.Id==i.Id).DueAtSeconds!.Value;
            Check(w.Time!.Budgets.Single(b=>b.ActorId=="player").BusyThroughTick > w.Clock.Tick, "Construction did not reserve the builder's time");
            var cancel = new ActionIntent("r2-cancel","player",i.Id,"spirit-stone",1,0,DecisionSource.Player,ActionKind.CancelBuilding,OrganizationId:"sect");
            e.Submit(cancel);
            e.AdvanceTo(e.WorldTimeSeconds!.Value);
            var pending = e.Snapshot();
            long cancelDue = pending.Time!.Deferred.Single(work => work.Intent.Id == cancel.Id).DueAtSeconds!.Value;
            Check(cancelDue < due, "Cancellation fixture must settle before original completion");
            var restored = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(pending)));
            e.AdvanceTo(cancelDue);
            restored.AdvanceTo(cancelDue);
            w = e.Snapshot();
            Check(WorldCodec.Digest(w) == WorldCodec.Digest(restored.Snapshot()), "Cancellation changed after reload");
            Check(w.Time!.ActionRuntime!.Actions["r2-cancel"].Phase==ActionPhase.Completed&&w.Time.ActionRuntime.Actions[i.Id].Phase==ActionPhase.Cancelled&&w.Time.ActionRuntime.Reservations[i.Id+":building-funds"].Released==i.Quantity&&Inventory.Balance(w,"sect","spirit-stone")==balance&&w.Ledger.Count(x=>x.ActionId==i.Id&&x.Reason=="BuildingRefund")==1&&!w.Ledger.Any(x=>x.ActionId==i.Id&&x.Reason=="BuildingConsumed"),"Refund or cancellation failed");
            Check(w.Plans.All(plan => plan.ActorId != i.ActorId), "Cancelled construction retained its plan");
            var budget = w.Time.Budgets.Single(b => b.ActorId == i.ActorId);
            Check(budget.BusyThroughTick <= w.Clock.Tick, "Cancelled construction kept the leader busy until the old completion");
            Check(budget.Remaining == w.Time.Rules.DailyActionPoints - 11, "Construction or cancellation AP was refunded");
            var next = new ActionIntent("wait-after-cancel", i.ActorId, i.ActorId, "time", 1, 0, DecisionSource.Player, ActionKind.Wait);
            Check(ActionValidator.Validate(w, next) is null, "Leader could not act immediately after cancellation");
            e.AdvanceTo(due);
            Check(!e.Snapshot().Ledger.Any(entry => entry.ActionId == i.Id && entry.Reason == "BuildingConsumed"),
                "The cancelled event consumed reserved materials at its old deadline");
        }),
        ("R2 construction rejects missing reservation",()=>{
            var (world,i)=Fixture();var w=Start(world,i).Snapshot();w.Time!.ActionRuntime!.Reservations.Remove(i.Id+":building-funds");bool rejected=false;try{WorldIntegrity.Validate(w);}catch(InvalidDataException){rejected=true;}Check(rejected,"Invalid building reservation accepted");
        })
    };
}
