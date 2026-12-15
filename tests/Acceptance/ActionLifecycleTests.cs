using System.Text.Json;
using Cultivation.Domain;
using Cultivation.Simulation;
using Cultivation.Persistence;

internal static class ActionLifecycleTests
{
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    private static WorldState World()
    {
        var w=TestScenarioCatalog.Create("methods");DiscreteTime.EnableFresh(w);ActionLifecycle.EnableFresh(w);return w;
    }
    private static ActionIntent Train(string id,long count=1,string actor="player")=>new(id,actor,actor,"method:QingyunFist",count,0,
        actor=="player"?DecisionSource.Player:DecisionSource.Npc,ActionKind.TrainMortalAttribute);
    private static WorldState ServiceWorld()
    {
        var w=World();var doctor=w.Characters.Single(a=>a.TestProfession==TestProfession.Physician);
        w.Characters=w.Characters.Select(a=>a.Id=="player"?a with {Health=50,DemoLocationId=doctor.DemoLocationId,HexPosition=doctor.HexPosition,RegionId=doctor.RegionId}:a).ToList();
        w.Ledger.Add(new(w.NextSequence++,0,"fixture-herbs","$genesis","player","herb",30,"Genesis"));
        WorldIntegrity.Validate(w);return w;
    }
    private static ActionIntent Service(WorldState w,ServiceMaterialSource source)=>new("medical","player",w.Characters.Single(a=>a.TestProfession==TestProfession.Physician).Id,"medical",1,0,
        DecisionSource.Player,ActionKind.RequestLifeService,LimitPrice:PaidLifeServices.Quote(w,"medical",source),ServiceMaterials:source);
    public static IEnumerable<(string Name,Action Body)> Cases=>new (string,Action)[]{
        ("QT-D03 failed production uses recipe loss for self-work and honors complete commission refunds", () =>
        {
            foreach (bool commissioned in new[] { false, true })
            {
                var world = World();
                var provider = world.Characters.Single(actor => actor.TestProfession == TestProfession.Pharmacist);
                int playerIndex = world.Characters.FindIndex(actor => actor.Id == "player");
                world.Characters[playerIndex] = world.Characters[playerIndex] with
                {
                    RegionId = provider.RegionId, DemoLocationId = provider.DemoLocationId, HexPosition = provider.HexPosition
                };
                const string item = "ointment";
                world.Ledger.RemoveAll(entry => entry.To == "player" && entry.ResourceId == item);
                int recipeIndex = world.LifeSystem!.Recipes.FindIndex(recipe => recipe.Id == item);
                world.LifeSystem.Recipes[recipeIndex] = world.LifeSystem.Recipes[recipeIndex] with { Outcome = new(0, 0, 50) };
                var recipe = world.LifeSystem.Recipes[recipeIndex];
                foreach (var (resource, quantity) in recipe.Inputs)
                    world.Ledger.Add(new(world.NextSequence++, 0, "failure-stock", "$genesis", "player", resource, quantity, "Genesis"));
                var intent = commissioned
                    ? new ActionIntent("failed-commission", "player", provider.Id, item, 1, 0, DecisionSource.Player,
                        ActionKind.RequestLifeService, LimitPrice: PaidLifeServices.Quote(world, item, ServiceMaterialSource.Client),
                        ServiceMaterials: ServiceMaterialSource.Client)
                    : new ActionIntent("failed-self-work", "player", "player", item, 1, 0, DecisionSource.Player, ActionKind.CraftLifeItem);
                var initialStock = recipe.Inputs.Keys.ToDictionary(resource => resource, resource => Inventory.Balance(world, "player", resource));
                long initialMoney = Inventory.Balance(world, "player", "spirit-stone");
                var engine = new SimulationEngine(world);
                engine.Submit(intent);
                engine.AdvanceTo(0);
                var pending = WorldCodec.Clone(engine.Snapshot());
                long deadline = pending.Time!.ActionRuntime!.Actions[intent.Id].DueAt;
                engine = new(pending);
                engine.AdvanceTo(deadline);
                var failed = WorldCodec.Clone(engine.Snapshot());
                Check(failed.Time!.ActionRuntime!.Actions[intent.Id].Phase == ActionPhase.Failed &&
                    !failed.LifeSystem!.Receipts.Any(receipt => receipt.ActionId == intent.Id) &&
                    failed.Events.Count(row => row.ActionId == intent.Id && row.Kind == "LifeCraftFailed") == 1 &&
                    failed.Time.ActionRuntime.Reservations.Values.Where(reservation => reservation.ActionId == intent.Id)
                        .All(reservation => reservation.Remaining == 0) && Inventory.Balance(failed, "player", "spirit-stone") == initialMoney,
                    "Failed work produced output, charged the customer or stranded an escrow");
                foreach (var (resource, quantity) in recipe.Inputs)
                {
                    long expectedLoss = commissioned ? 0 : (quantity * 50 + 99) / 100;
                    Check(Inventory.Balance(failed, "player", resource) == initialStock[resource] - expectedLoss,
                        "Failed work charged a different material quantity than its contractual rule");
                }
                Check(!commissioned || failed.PaidServiceReceipts.Single(receipt => receipt.ActionId == intent.Id).Success == false,
                    "A failed commission did not preserve its unsuccessful receipt");
            }
        }),
        ("R5 market event integrity requires one current entry with matching due time and owner", () =>
        {
            var engine = new SimulationEngine(MarketOrderTests.Fresh());
            var order = MarketOrderTests.Post("integrity-bid", "player", buy: true, price: 3);
            engine.Submit(order);
            engine.AdvanceTo(0);
            var submitting = engine.Snapshot();
            Verify(submitting, SimulationEventKind.MarketCommand);
            engine.AdvanceTo(submitting.Time!.MarketOrders!.Commands.Single().DueAt);
            Verify(engine.Snapshot(), SimulationEventKind.MarketOrderExpiry);

            void Verify(WorldState baseline, SimulationEventKind kind)
            {
                var valid = WorldCodec.Clone(baseline);
                var pending = valid.Time!.DiscreteEvents!.Pending;
                int index = pending.FindIndex(e => e.Kind == kind && e.Detail == order.Id);
                Check(index >= 0, "The normal order path did not schedule " + kind);
                var expected = pending[index];
                pending.Add(expected with { Version = expected.Version - 1 });
                MarketOrderIntegrity.Validate(valid);
                pending.RemoveAt(pending.Count - 1);
                foreach (var replacement in new[] { expected with { ActorId = "npc:03" },
                    expected with { DueAt = expected.DueAt + 1 }, expected with { Detail = "orphan" } })
                {
                    pending[index] = replacement;
                    ExpectInvalid(valid);
                }
                pending[index] = expected;
                pending.Add(expected);
                ExpectInvalid(valid);
                pending.RemoveAt(pending.Count - 1);
                pending.RemoveAt(index);
                ExpectInvalid(valid);
            }

            static void ExpectInvalid(WorldState world)
            {
                try { MarketOrderIntegrity.Validate(world); }
                catch (InvalidDataException) { return; }
                throw new Exception("Malformed current market event passed integrity checking");
            }
        }),
        ("R2 indexed integrity rejects duplicate character IDs and notifications without their source",()=>{
            var valid=World();
            foreach(bool duplicateActor in new[]{true,false})
            {
                var altered=WorldCodec.Clone(valid);
                if(duplicateActor) altered.Characters.Add(altered.Characters[0] with {});
                else altered.Notifications.Add(new(altered.NextSequence+1,altered.ControlledCharacterId));
                bool rejected=false;
                try { WorldIntegrity.Validate(altered); }
                catch(InvalidDataException) { rejected=true; }
                Check(rejected,"Corrupt action owner or missing delivered event was accepted");
            }
        }),
        ("R2 independent scheduled gathering rejects missing or mismatched action",()=>{
            var w=LifeEventScenario.Create();
            var region=w.HexMap!.Regional!.Regions[1];
            int index=w.Characters.FindIndex(c=>c.Id=="player");
            w.Characters[index]=w.Characters[index] with {RegionId=region.Id,HexPosition=region.Resource,DemoLocationId="grove"};
            var engine=new SimulationEngine(w);
            var intent=new ActionIntent("r2-reverse-gather","player","grove","herb",1,0,DecisionSource.Player,ActionKind.Gather);
            engine.Submit(intent);engine.AdvanceTo(0);w=engine.Snapshot();
            Check(w.Scheduled.Any(t=>t.Intent.Id==intent.Id)&&w.Time!.ActionRuntime!.Actions.ContainsKey(intent.Id),"Gather fixture did not start");
            foreach(bool missing in new[]{true,false}){
                var altered=WorldCodec.Clone(w);var runtime=altered.Time!.ActionRuntime!;
                if(missing){runtime.Actions.Remove(intent.Id);runtime.Reservations.Remove(intent.Id+":gather-resource");}
                else runtime.Actions[intent.Id]=runtime.Actions[intent.Id] with {Kind=ActionKind.Travel};
                bool rejected=false;try{new SimulationEngine(altered);}catch(InvalidDataException){rejected=true;}
                Check(rejected,"Accepted scheduled work without a matching action");
            }
        }),
        ("R2 method batch exposes shared phases checkpoint consumption and terminal version",()=>{
            var e=new SimulationEngine(World());e.Submit(Train("batch",6));e.AdvanceTo(600);
            var w=e.Snapshot();var a=w.Time!.ActionRuntime!.Actions["batch"];
            Check(a.Phase==ActionPhase.Running&&a.CompletedSegments==1&&a.StaminaConsumed==1&&a.ActionPointsPaid==6,"Checkpoint/AP wrong");
            Check(a.Transitions.Select(t=>t.Phase).SequenceEqual(new[]{ActionPhase.Proposed,ActionPhase.Validated,ActionPhase.Reserved,ActionPhase.Running}),"Missing lifecycle phases");
            var runningDraft = WorldCodec.CloneForAdvance(w);
            var draftAction = runningDraft.Time!.ActionRuntime!.Actions["batch"];
            Check(!ReferenceEquals(a, draftAction) && !ReferenceEquals(a.Transitions, draftAction.Transitions),
                "A running action was shared across the advance transaction");
            ActionLifecycle.Checkpoint(runningDraft, "batch");
            Check(a.CompletedSegments == 1 && draftAction.CompletedSegments == 2,
                "A draft checkpoint modified the running action in the source");
            e.AdvanceTo(3600);w=e.Snapshot();a=w.Time!.ActionRuntime!.Actions["batch"];
            Check(a.Phase==ActionPhase.Completed&&a.CompletedSegments==6&&a.StaminaConsumed==6&&a.Version==1&&w.Methods!.Learners["player"]["QingyunFist"]==6,"Terminal settlement wrong");
            var completedDraft = WorldCodec.CloneForAdvance(w);
            var external = WorldCodec.Clone(w);
            Check(ReferenceEquals(a, completedDraft.Time!.ActionRuntime!.Actions["batch"]) &&
                !ReferenceEquals(a, external.Time!.ActionRuntime!.Actions["batch"]),
                "A completed action was not shared exclusively inside the advance transaction");
            ActionLifecycle.Finish(completedDraft, "batch", ActionPhase.Cancelled, "Repeated terminal action");
            external.Time!.ActionRuntime!.Actions["batch"].Transitions.Clear();
            Check(WorldCodec.Digest(completedDraft) == WorldCodec.Digest(w) && a.Transitions.Count == 5,
                "A repeated finish or external snapshot changed the retained terminal action");
            string before=WorldCodec.Digest(w);e.Submit(Train("batch",6));e.AdvanceTo(3600);
            Check(e.Snapshot().Methods!.Learners["player"]["QingyunFist"]==6&&e.Snapshot().Time!.ActionRuntime!.Actions["batch"].Version==1,"Duplicate completed twice");
        }),
        ("R2 paid treatment routes fee and materials through existing ledger escrow once",()=>{
            foreach(var source in Enum.GetValues<ServiceMaterialSource>()){
                var w=ServiceWorld();var i=Service(w,source);long client=Inventory.Balance(w,"player","spirit-stone"),provider=Inventory.Balance(w,i.TargetId,"spirit-stone");
                var e=new SimulationEngine(w);e.Submit(i);e.AdvanceTo(0);w=e.Snapshot();
                Check(w.Time!.ActionRuntime!.Actions[i.Id].Phase==ActionPhase.Running&&w.Time.ActionRuntime.Reservations.Count==2,"Missing real fee/material reservation");
                long reserved=w.Events.Single(x=>x.ActionId==i.Id&&x.Kind=="ActionPhaseChanged"&&x.Detail.StartsWith("Reserved:",StringComparison.Ordinal)).Sequence;
                Check(w.Ledger.Where(x=>x.ActionId==i.Id&&x.Reason is "ServiceFeeReserved" or "LifeReserved").All(x=>x.Sequence<reserved),"Reserved phase emitted before actual escrow");
                Check(Inventory.Balance(w,i.TargetId,"spirit-stone")==provider,"Paid early");
                e.AdvanceTo(1200);w=e.Snapshot();
                Check(w.Time!.ActionRuntime!.Actions[i.Id].Phase==ActionPhase.Completed&&w.PaidServiceReceipts.Single().Success&&
                    Inventory.Balance(w,"player","spirit-stone")==client-i.LimitPrice&&Inventory.Balance(w,i.TargetId,"spirit-stone")==provider+i.LimitPrice,"Payment wrong");
                Check(w.Time.ActionRuntime.Reservations.Values.All(r=>r.Remaining==0),"Leaked escrow");
            }
        }),
        ("R2 a terminal action cannot retain even one resource reservation or capacity lease", () =>
        {
            var engine = new SimulationEngine(World());
            var intent = Train("terminal-holds", 1);
            engine.Submit(intent);
            engine.AdvanceTo(600);
            var world = engine.Snapshot();
            var runtime = world.Time!.ActionRuntime!;
            Check(runtime.Actions[intent.Id].Phase == ActionPhase.Completed, "The test action did not complete");
            var charges = TimeActions.IndexUniqueCharges(world.Time.Charges);
            var processed = world.ProcessedIntentIds.ToHashSet(StringComparer.Ordinal);
            var ledgerByAction = world.Ledger.ToLookup(entry => entry.ActionId, StringComparer.Ordinal);
            var reservation = new ResourceReservation("terminal-resource", intent.Id, intent.ActorId,
                "herb", ActionExecutor.Escrow(intent.Id), 1);
            runtime.Reservations.Add(reservation.Id, reservation);
            RequireRejection("Terminal action retains an open resource reservation");
            runtime.Reservations.Remove(reservation.Id);
            runtime.Capacities.Add("terminal-capacity", new CapacityPool { Capacity = 1, Leases = { [intent.Id] = 1 } });
            RequireRejection("Invalid R2 capacity lease");

            void RequireRejection(string expected)
            {
                try { ActionRuntimeIntegrity.Validate(world, charges, processed, actionId => ledgerByAction[actionId]); }
                catch (InvalidDataException exception) when (exception.Message.Contains(expected, StringComparison.Ordinal)) { return; }
                throw new Exception("The terminal resource check did not reject " + expected);
            }
        }),
        ("R2 service invalidation refunds fee and supplied material while retaining paid AP",()=>{
            var w=ServiceWorld();var i=Service(w,ServiceMaterialSource.Client);long money=Inventory.Balance(w,"player","spirit-stone"),herbs=Inventory.Balance(w,"player","herb");
            var e=new SimulationEngine(w);e.Submit(i);e.AdvanceTo(0);w=e.Snapshot();
            w.Characters=w.Characters.Select(a=>a.Id=="player"?a with {Hostile=true}:a).ToList();e=new(w);e.AdvanceTo(1200);w=e.Snapshot();
            Check(w.Time!.ActionRuntime!.Actions[i.Id].Phase==ActionPhase.Failed&&Inventory.Balance(w,"player","spirit-stone")==money&&Inventory.Balance(w,"player","herb")==herbs,"Refund changed");
            Check(w.Time.Charges.Any(c=>c.ActionId==i.Id)&&w.Time.ActionRuntime.Reservations.Values.All(r=>r.Remaining==0),"AP refunded or resources leaked");
        }),
        ("R2 capacity contention and resource reservations cannot overbook authoritative assets",()=>{
            var e=new SimulationEngine(World());e.Submit(Train("first",2));e.AdvanceTo(0);var w=e.Snapshot();
            ReservationService.DefineCapacity(w,"fixture-slot",1);ReservationService.ReserveCapacity(w,"fixture-slot","first",1);
            string other=w.Characters.Single(a=>a.Id=="npc:method-trainee").Id;
            e=new(w);e.Submit(Train("second",2,other));e.AdvanceTo(0);w=e.Snapshot();
            string before=WorldCodec.Digest(w);
            try{ReservationService.ReserveCapacity(w,"fixture-slot","second",1);throw new Exception("Overbooked");}catch(InvalidOperationException){}
            Check(before==WorldCodec.Digest(w),"Rejected slot reservation mutated state");
            w.Ledger.Add(new(w.NextSequence++,0,"fixture-scarce-herbs","$genesis","player","herb",5,"Genesis"));
            long stock=Inventory.Balance(w,"player","herb");Check(stock>0,"Fixture lacks finite herbs");
            var transfer=Train("first",2) with {ResourceId="herb",Quantity=stock};
            ReservationService.Reserve(w,transfer,"fixture-herbs","player","$escrow:first","FixtureReserved");
            ReservationService.Reserve(w,transfer,"fixture-herbs","player","$escrow:first","FixtureReserved");
            Check(Inventory.Balance(w,"player","herb")==0,"Duplicate reservation deducted twice");
            try{ReservationService.Reserve(w,transfer with {Id="second"},"fixture-extra","player","$escrow:second","FixtureReserved");throw new Exception("Over-reserved");}catch(InvalidOperationException){}
            e=new(w);e.AdvanceTo(1200);w=e.Snapshot();
            Check(w.Time!.ActionRuntime!.Capacities["fixture-slot"].Leases.Count==0&&Inventory.Balance(w,"player","herb")==stock,"Terminal unused resources not released");
        }),
        ("R2 live action reservations and versions survive format five save continuation",()=>{
            var e=new SimulationEngine(ServiceWorld());var i=Service(e.Snapshot(),ServiceMaterialSource.Client);e.Submit(i);e.AdvanceTo(600);
            string path=Path.Combine(Path.GetTempPath(),"r2-"+Guid.NewGuid().ToString("N")+".json");
            try{var store=new JsonWorldStore();store.Save(path,e.Snapshot());using var json=JsonDocument.Parse(File.ReadAllText(path));
                Check(json.RootElement.GetProperty("SchemaVersion").GetInt32()==5,"Old engine format guard missing");
                var restored=new SimulationEngine(store.Load(path));e.AdvanceTo(1200);restored.AdvanceTo(1200);
                Check(WorldCodec.Digest(e.Snapshot())==WorldCodec.Digest(restored.Snapshot()),"Resumed action differs");
            }finally{File.Delete(path);}
        }),
        ("R2 forged reservation totals and terminal work are rejected",()=>{
            var e=new SimulationEngine(ServiceWorld());e.Submit(Service(e.Snapshot(),ServiceMaterialSource.Provider));e.AdvanceTo(0);var w=e.Snapshot();
            w.Time!.ActionRuntime!.Reservations.Values.First().Released++;
            try{new SimulationEngine(w);throw new Exception("Forged escrow accepted");}catch(InvalidDataException){}
            w=e.Snapshot();w.Time!.ActionRuntime!.Actions["medical"].Phase=ActionPhase.Completed;
            try{new SimulationEngine(w);throw new Exception("Forged terminal action accepted");}catch(InvalidDataException){}
            w=e.Snapshot();var action=w.Time!.ActionRuntime!.Actions["medical"];
            w.Time.ActionRuntime.Actions["medical"]=action with {ActorId=action.WorkerId,ActionPointsPaid=w.Time.Charges.Where(c=>c.ActionId=="service-work:medical"&&c.ActorId==action.WorkerId).Sum(c=>c.Cost)};
            try{new SimulationEngine(w);throw new Exception("Forged service owner accepted");}catch(InvalidDataException){}
        }),
        ("R2 validates the provider's actual AP charge for a paid service", () => {
            var engine = new SimulationEngine(ServiceWorld());
            var intent = Service(engine.Snapshot(), ServiceMaterialSource.Provider);
            engine.Submit(intent);
            engine.AdvanceTo(0);

            var world = engine.Snapshot();
            var time = world.Time!;
            var action = time.ActionRuntime!.Actions[intent.Id];
            int providerCharge = time.Charges.FindIndex(charge =>
                charge.ActionId == "service-work:" + intent.Id && charge.ActorId == action.WorkerId);
            Check(providerCharge >= 0, "Provider AP charge missing");
            WorldIntegrity.Validate(world);
            time.ChargeIndex = TimeActions.IndexUniqueCharges(time.Charges);
            var recorded = time.Charges[providerCharge];
            time.Charges[providerCharge] = recorded with { Cost = recorded.Cost + 1 };

            try { WorldIntegrity.Validate(world); }
            catch (InvalidDataException error) when (error.Message.StartsWith("Invalid R2 action state", StringComparison.Ordinal))
            {
                return;
            }
            throw new InvalidOperationException("Forged provider AP charge was accepted");
        }),
        ("R2 exhaustion terminates a batch without refunding AP or retaining event versions",()=>{
            var w=World();w.Characters=w.Characters.Select(a=>a.Id=="player"?a with {Stamina=a.Stamina! with {Current=2}}:a).ToList();
            var e=new SimulationEngine(w);e.Submit(Train("exhaust",6));e.AdvanceTo(1200);w=e.Snapshot();
            var action=w.Time!.ActionRuntime!.Actions["exhaust"];
            Check(action.Phase==ActionPhase.Interrupted&&action.CompletedSegments==2&&action.StaminaConsumed==2&&action.ActionPointsPaid==6&&
                w.Time.Budgets.Single(b=>b.ActorId=="player").Remaining==24,"Exhaustion refunded AP or lost progress");
        }),
        ("R2 actual attack interrupts paid work and refunds escrow exactly once",()=>{
            var w=ServiceWorld();var i=Service(w,ServiceMaterialSource.Client);long funds=Inventory.Balance(w,"player","spirit-stone"),herbs=Inventory.Balance(w,"player","herb");
            var e=new SimulationEngine(w);e.Submit(i);e.AdvanceTo(0);w=e.Snapshot();var player=w.Characters.Single(a=>a.Id=="player");
            string enemy=w.Characters.First(a=>a.Id!="player"&&a.Id!=i.TargetId&&a.MonsterKind==MonsterKind.None).Id;
            w.Characters=w.Characters.Select(a=>a.Id=="player"?a with {Hostile=true}:a.Id==enemy?a with {DemoLocationId=player.DemoLocationId,HexPosition=player.HexPosition,RegionId=player.RegionId}:a).ToList();
            e=new(w);e.Submit(new("attack",enemy,"player","combat",1,0,DecisionSource.Npc,ActionKind.Engage));e.AdvanceTo(600);w=e.Snapshot();
            Check(w.Time!.ActionRuntime!.Actions[i.Id].Phase==ActionPhase.Interrupted&&w.Time.ActionRuntime.Reservations.Values.All(r=>r.Remaining==0)&&
                Inventory.Balance(w,"player","spirit-stone")==funds&&Inventory.Balance(w,"player","herb")==herbs&&w.PaidServiceReceipts.Count==1,"Interrupted refund duplicated/missing");
        }),
        ("R2 demo and hex travel share lifecycle without changing routes or arrival",()=>{
            foreach(string scenario in new[]{"methods","settlement"}){
                var w=TestScenarioCatalog.Create(scenario);DiscreteTime.EnableFresh(w);ActionLifecycle.EnableFresh(w);
                var e=new SimulationEngine(w);e.Submit(new("journey","player","grove","travel",1,0,DecisionSource.Player,ActionKind.Travel));e.AdvanceTo(0);w=e.Snapshot();
                Check(w.Time!.ActionRuntime!.Actions.ContainsKey("journey"),"Travel rejected: "+scenario);
                e.AdvanceTo(w.Time.ActionRuntime.Actions["journey"].DueAt);w=e.Snapshot();
                Check(w.Time!.ActionRuntime!.Actions["journey"].Phase==ActionPhase.Completed&&w.Characters.Single(a=>a.Id=="player").DemoLocationId=="grove","Travel failed: "+scenario);
            }
        }),
        ("R2 cannot masquerade as R1 wire format when loading",()=>{
            string path=Path.Combine(Path.GetTempPath(),"r2-forged-"+Guid.NewGuid().ToString("N")+".json");
            try{var root=System.Text.Json.Nodes.JsonNode.Parse(WorldCodec.Serialize(World()))!;root["SchemaVersion"]=4;File.WriteAllText(path,root.ToJsonString());
                try{new JsonWorldStore().Load(path);throw new Exception("R2 accepted as schema four");}catch(InvalidDataException){}
            }finally{File.Delete(path);}
        }),
        ("R2 is opt in and new game preserves the explicit lifecycle mode",()=>{
            var old=TestScenarioCatalog.Create("methods");Check(old.Time!.ActionRuntime is null,"Legacy mode enabled silently");
            var w=World();var fresh=NewGameFactory.CreateLike(w,"new");Check(fresh.Time!.ActionRuntime is not null&&fresh.Time.ActionRuntime.Actions.Count==0,"New game lost mode");
        }),
        ("R2 pharmacy and smithing deliver real products with both material sources",()=>{
            foreach(var source in Enum.GetValues<ServiceMaterialSource>())foreach(string service in new[]{"ointment","bleeding-powder","iron-sword","leather-armor"}){
                var w=World();var role=service is "ointment" or "bleeding-powder"?TestProfession.Pharmacist:TestProfession.Smith;
                if(service is "ointment" or "bleeding-powder")w.Ledger.RemoveAll(l=>l.To=="player"&&l.ResourceId==service);
                var provider=w.Characters.Single(a=>a.TestProfession==role);
                w.Characters=w.Characters.Select(a=>a.Id=="player"?a with {DemoLocationId=provider.DemoLocationId,HexPosition=provider.HexPosition,RegionId=provider.RegionId,EquippedWeaponId=null,CraftedWeaponId=null,EquippedArmorId=null}:a).ToList();
                string owner=source==ServiceMaterialSource.Client?"player":provider.Id;
                foreach(var input in w.LifeSystem!.Recipes.Single(r=>r.Id==service).Inputs)
                    w.Ledger.Add(new(w.NextSequence++,0,"fixture:"+service+":"+input.Key,"$genesis",owner,input.Key,input.Value,"Genesis"));
                var i=new ActionIntent("craft","player",provider.Id,service,1,0,DecisionSource.Player,ActionKind.RequestLifeService,
                    LimitPrice:PaidLifeServices.Quote(w,service,source),ServiceMaterials:source);
                var e=new SimulationEngine(w);e.Submit(i);e.AdvanceTo(0);w=e.Snapshot();Check(w.Time!.ActionRuntime!.Actions.ContainsKey(i.Id),"Commission rejected: "+service);
                e.AdvanceTo(w.Time.ActionRuntime.Actions[i.Id].DueAt);w=e.Snapshot();var receipt=w.PaidServiceReceipts.Single();
                Check(receipt.Success&&receipt.Output is not null&&Inventory.Balance(w,"player",receipt.Output)==1&&
                    w.Time!.ActionRuntime!.Actions[i.Id].Phase==ActionPhase.Completed&&w.Time.ActionRuntime.Reservations.Values.All(r=>r.Remaining==0),"Product/settlement wrong: "+service);
            }
        }),
        ("R2 partial settlement releases only unused resources and rejects excess consumption",()=>{
            var w=World();w.Ledger.Add(new(w.NextSequence++,0,"fixture-partial","$genesis","player","herb",5,"Genesis"));
            var e=new SimulationEngine(w);e.Submit(Train("partial",2));e.AdvanceTo(0);w=e.Snapshot();
            ReservationService.Reserve(w,Train("partial",2) with {ResourceId="herb",Quantity=5},"partial-herbs","player","$escrow:partial","FixtureReserved");
            ReservationService.Settle(w,"partial-herbs",2,true,"consumed","FixtureConsumed");
            ReservationService.Settle(w,"partial-herbs",1,false,"player","FixtureRefunded");
            string before=WorldCodec.Digest(w);try{ReservationService.Settle(w,"partial-herbs",3,true,"consumed","FixtureConsumed");throw new Exception("Over-consumed");}catch(InvalidOperationException){}
            Check(before==WorldCodec.Digest(w),"Rejected consumption changed assets");
            e=new(w);e.AdvanceTo(1200);w=e.Snapshot();var r=w.Time!.ActionRuntime!.Reservations["partial-herbs"];
            Check(r.Consumed==2&&r.Released==3&&r.Remaining==0&&Inventory.Balance(w,"player","herb")==3,"Partial settlement or unused refund wrong");
        }),
        ("R2 external actions cannot reuse the provider AP charge namespace",()=>{
            var e=new SimulationEngine(World());string before=WorldCodec.Digest(e.Snapshot());
            Check(!e.ExecutePlayerActivity(Train("service-work:spoof")).Accepted&&before==WorldCodec.Digest(e.Snapshot()),"Internal charge id accepted");
        }),
        ("S10 integrity rebuilds the accepted intent set and rejects duplicates", () =>
        {
            var engine = new SimulationEngine(World());
            engine.Submit(Train("intent-index"));
            engine.AdvanceTo(1);
            var snapshot = engine.Snapshot();
            var duplicate = WorldCodec.Clone(snapshot);
            duplicate.ProcessedIntentIds.Add("intent-index");
            try { WorldIntegrity.ValidateLoadedSnapshot(duplicate); throw new Exception("Duplicate processed ID accepted"); }
            catch (InvalidDataException error) when (error.Message == "Duplicate processed IDs.") { }

            snapshot.ProcessedIntentIndex = snapshot.ProcessedIntentIds.ToHashSet(StringComparer.Ordinal);
            snapshot.ProcessedIntentIds[snapshot.ProcessedIntentIds.IndexOf("intent-index")] = "legacy-index-mismatch";
            try { WorldIntegrity.ValidateLoadedSnapshot(snapshot); throw new Exception("Action passed with a stale accepted intent index"); }
            catch (InvalidDataException error) when (error.Message.Contains("action state/progress/AP/version/history")) { }
        }),
        ("R2 malformed transition snapshots fail with an explicit data error",()=>{
            var engine = new SimulationEngine(World());
            engine.Submit(Train("invalid-history"));
            engine.AdvanceTo(1);
            var snapshot = engine.Snapshot();
            void RejectTransition(Action<List<ActionTransition>> corrupt, string problem)
            {
                var malformed = WorldCodec.Clone(snapshot);
                corrupt(malformed.Time!.ActionRuntime!.Actions["invalid-history"].Transitions);
                try { new SimulationEngine(malformed); }
                catch (InvalidDataException error) when (error.Message.Contains("action state/progress/AP/version/history")) { return; }
                throw new Exception($"Invalid action history accepted: {problem}");
            }
            RejectTransition(items => items[0] = null!, "null transition");
            RejectTransition(items => items.RemoveAt(0), "missing transition");
            RejectTransition(items => items[1] = items[1] with { Phase = ActionPhase.Reserved }, "wrong phase");
            RejectTransition(items => items[0] = items[0] with { AtSeconds = -1 }, "pre-start time");
            RejectTransition(items => items[^1] = items[^1] with { AtSeconds = 2 }, "future time");
            RejectTransition(items => items[1] = items[1] with { AtSeconds = 1 }, "non-monotonic time");
            RejectTransition(items => items[^1] = items[^1] with { Reason = " " }, "missing reason");
        })
    };
}
