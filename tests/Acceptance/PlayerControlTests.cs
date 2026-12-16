using Cultivation.Domain;
using Cultivation.AI;
using Cultivation.Simulation;
using Cultivation.Persistence;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class PlayerControlTests
{
    private sealed class InventoryGoalPlanner : IActionPlanner
    {
        public IReadOnlyList<ScoredAction> Evaluate(LocalObservation observation) =>
        [
            Buy("herb", 100),
            Buy("ointment", 1)
        ];

        private static ScoredAction Buy(string resource, int score) => new(
            new("objective:" + resource, "player", "market", resource, 1, 0, DecisionSource.Player,
                ActionKind.PlaceMarketBuy, LimitPrice: 10), score, "fixture local order");
    }

    private sealed class PriorityFixture : IActionPlanner
    {
        public IReadOnlyList<ScoredAction> Evaluate(LocalObservation observation) =>
        [
            new(Train("train-priority", observation.Actor.Id), 1, "training"),
            new(new("trade-priority", observation.Actor.Id, "sect", "spirit-stone", 1, 0,
                DecisionSource.Player), 50, "transfer")
        ];
    }
    private const string Other="npc:method-trainee";
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    private static ActionIntent Train(string id,string actor="player",DecisionSource source=DecisionSource.Player,long count=1)=>new(id,actor,actor,"method:QingyunFist",count,0,source,ActionKind.TrainMortalAttribute);
    public static IEnumerable<(string Name,Action Body)> Cases=>new (string,Action)[]{
        ("QT-B04 an explicit action supersedes an unstarted routine choice and preserves the original strategy", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "merchant");
            var world = PlayableDemoScenario.Create("玩家指定行動", 73419, role, config);
            string player = world.ControlledCharacterId;
            string recipient = world.Characters.First(actor => actor.Id != player && !actor.Hostile && actor.MonsterKind == MonsterKind.None).Id;
            long cash = Inventory.Balance(world, player, "spirit-stone");
            Check(cash > 0, "Fixture requires finite funds");
            world.Ledger.Add(new(world.NextSequence++, 0, "routine-food-fixture", "$genesis", player, "food", 3, "Genesis"));
            var abandoned = new ActionIntent("ordinary-before-direct", player, recipient, "food", 3, 0, DecisionSource.Player);
            world.Pending.Add(new(world.NextSequence++, abandoned) { PlayerAutonomy = true });
            var paused = new SimulationEngine(world);
            paused.SetPlayerAutonomy(false);
            paused.AdvanceTo(DiscreteTime.SecondsPerStep(world));
            Check(paused.Snapshot().Pending.All(queued => queued.Intent.Id != abandoned.Id) &&
                !paused.Snapshot().Ledger.Any(row => row.ActionId == abandoned.Id), "Pausing let a queued routine choice use assets");
            var engine = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(world)));
            var priorities = AutonomousPriority.Preset().Select(priority => priority with { Enabled = false }).ToArray();
            var goal = new InventoryGoal(InventoryGoalHorizon.Short, "herb", 1);
            engine.SavePlayerStrategy(player, priorities, [goal]);
            engine.SetPlayerAutonomy(true);
            var order = abandoned with { Id = "first-directed-transfer", ResourceId = "spirit-stone", Quantity = 1 };
            string before = WorldCodec.Digest(engine.Snapshot());
            Check(!engine.ExecutePlayerActivity(order with { Quantity = cash + 1 }).Accepted &&
                WorldCodec.Digest(engine.Snapshot()) == before, "An invalid explicit command discarded existing work or moved resources");
            var result = engine.ExecutePlayerActivity(order);
            Check(result.Accepted, result.ToString());
            var final = engine.Snapshot();
            var actor = final.Characters.Single(item => item.Id == player);
            Check(final.Ledger.Count(row => row.ActionId == order.Id && row.To == recipient && row.Quantity == 1) == 1 &&
                !final.Ledger.Any(row => row.ActionId == abandoned.Id) && !final.ProcessedIntentIds.Contains(abandoned.Id),
                "Unstarted routine work used the directed action's assets");
            Check(final.PlayerAutoSchedule && actor.AutonomousPriorities!.SequenceEqual(priorities) &&
                actor.InventoryGoals!.SequenceEqual([goal]), "Directed activity rewrote the original strategy");
        }),
        ("QT-B03 the first unmet inventory goal chooses only a feasible order in its ranked category", () =>
        {
            var world = PlayerControlScenario.Create();
            var map = world.HexMap!;
            int playerIndex = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var player = world.Characters[playerIndex];
            world.Characters[playerIndex] = player with { HexPosition = map.Regional!.Regions[0].Town, DemoLocationId = "town" };
            world.Ledger.Add(new(world.NextSequence++, 0, "objective-funds", "$genesis", player.Id, "spirit-stone", 10000, "Genesis"));
            var priorities = AutonomousPriority.Preset().Select(priority => priority with
                { Enabled = priority.Category == AutonomousActionCategory.Trade }).ToArray();
            long ointmentTarget = Inventory.Balance(world, player.Id, "ointment") + 1;
            long herbTarget = Inventory.Balance(world, player.Id, "herb") + 1;
            var engine = new SimulationEngine(world);
            engine.SavePlayerStrategy(player.Id, priorities, [
                new(InventoryGoalHorizon.Medium, "herb", herbTarget),
                new(InventoryGoalHorizon.Short, "ointment", ointmentTarget)
            ]);
            var persisted = WorldCodec.Deserialize(WorldCodec.Serialize(engine.Snapshot()));
            Check(persisted.Characters[playerIndex].InventoryGoals?.First().Horizon == InventoryGoalHorizon.Short,
                "Saved inventory goals lost their horizon order");
            string Choose(WorldState snapshot)
            {
                snapshot.PlayerAutoSchedule = true;
                AutonomousDecisions.Queue(snapshot, new InventoryGoalPlanner(), requestedActors: [player.Id]);
                return snapshot.Pending.Single(intent => intent.Intent.ActorId == player.Id).Intent.ResourceId;
            }
            Check(Choose(WorldCodec.Clone(persisted)) == "ointment", "A higher same-category utility displaced the short-term goal");
            persisted.Ledger.Add(new(persisted.NextSequence++, 0, "objective-completed", "$genesis", player.Id, "ointment", 1, "Genesis"));
            Check(Choose(persisted) == "herb", "The full short-term goal continued to outrank an unmet medium-term goal");
            try
            {
                engine.SavePlayerStrategy(player.Id, priorities, [new(InventoryGoalHorizon.Short, "missing-item", 1)]);
                throw new Exception("Unknown goal item was accepted");
            }
            catch (InvalidDataException) { }
        }),
        ("QT-B01 all eight Demo role presets remain drafts until applied to the controlled actor", () =>
        {
            var config = GameConfiguration.Find();
            var roles = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath);
            Check(roles.Length == 8 && roles.All(role => role.PriorityFocus?.Length > 0), "Role presets are missing");
            foreach (var role in roles)
            {
                var preset = AutonomousPriority.Preset(role.PriorityFocus);
                AutonomousPriority.Validate(preset);
                Check(preset.Where(priority => priority.Level == 3).Select(priority => priority.Category)
                    .SequenceEqual(role.PriorityFocus!), "Role preference order or level changed");
            }
            var merchant = roles.Single(role => role.Id == "merchant");
            var world = PlayableDemoScenario.Create("Strategy presets", 73419, merchant, config);
            var engine = new SimulationEngine(world);
            string actorId = world.ControlledCharacterId;
            var captured = engine.Snapshot().Characters.Single(actor => actor.Id == actorId);
            Check(captured.AutonomousPriorities is null, "Role preset took effect without applying it");
            captured.DemoRole!.PriorityFocus![0] = AutonomousActionCategory.Management;
            var loadedPreset = engine.Snapshot().Characters.Single(actor => actor.Id == actorId).DemoRole!.PriorityFocus;
            Check(loadedPreset![0] == AutonomousActionCategory.Trade, "A snapshot mutated the engine's preset");
            var priorities = AutonomousPriority.Preset(loadedPreset);
            engine.SetPlayerAutonomousPriorities(actorId, priorities);
            var loaded = WorldCodec.Deserialize(WorldCodec.Serialize(engine.Snapshot()));
            Check(loaded.Characters.Single(actor => actor.Id == actorId).AutonomousPriorities!.SequenceEqual(priorities) &&
                !loaded.Characters.Any(actor => actor.Id != actorId && actor.AutonomousPriorities is not null),
                "Applying the preset modified another actor or did not persist");
            try
            {
                _ = AutonomousPriority.Preset([AutonomousActionCategory.Trade, AutonomousActionCategory.Trade]);
                throw new Exception("A repeated role preference was accepted");
            }
            catch (InvalidDataException) { }
        }),
        ("QT-B02 disabling Demo autonomy keeps world time and legal emergency care running", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "merchant");
            var world = PlayableDemoScenario.Create("急症觀察", 73419, role, config);
            var physician = world.Characters.First(character => character.TestProfession == TestProfession.Physician);
            int index = world.Characters.FindIndex(character => character.Id == world.ControlledCharacterId);
            var player = world.Characters[index] with
            {
                Health = 0, SeverelyInjured = true, RegionId = physician.RegionId,
                DemoLocationId = physician.DemoLocationId, HexPosition = physician.HexPosition
            };
            world.Characters[index] = player;
            world.Ledger.Add(new(world.NextSequence++, 0, "fixture-care", "$genesis", player.Id, "spirit-stone", 1000, "Genesis"));
            world.Ledger.Add(new(world.NextSequence++, 0, "fixture-care-material", "$genesis", player.Id, "bleeding-powder", 1, "Genesis"));
            var engine = new SimulationEngine(world);
            engine.SetPlayerAutonomy(false);
            Check(!engine.WaitsForPlayerAction && !engine.Snapshot().PlayerAutoSchedule,
                "Disabling general autonomy stopped the Demo clock");
            long next = engine.WorldTimeSeconds!.Value + DiscreteTime.SecondsPerStep(world);
            engine.AdvanceTo(next, autonomous: false);
            var result = engine.Snapshot();
            Check(engine.WorldTimeSeconds == next && result.Events.Any(item => item.Kind == "PaidServiceStarted" &&
                item.Detail.StartsWith(player.Id + ":", StringComparison.Ordinal) &&
                item.Detail.Contains(":severe-injury:", StringComparison.Ordinal)),
                "The ordinary clock or authorized severe treatment failed with general autonomy off");
            Check(!result.PlayerAutoSchedule, "Emergency care enabled general autonomy");
        }),
        ("QT-B01 player category levels and same-level order precede candidate utility", () =>
        {
            var engine = new SimulationEngine(PlayerControlScenario.Create());
            string actor = engine.Snapshot().ControlledCharacterId;
            ActionKind Choose(int trainingLevel, bool trainingEnabled, int trainingOrder, int tradeLevel, int tradeOrder)
            {
                var options = Enum.GetValues<AutonomousActionCategory>().Select((category, index) => category switch
                {
                    AutonomousActionCategory.Cultivation => new(category, trainingLevel, trainingOrder, trainingEnabled),
                    AutonomousActionCategory.Trade => new(category, tradeLevel, tradeOrder),
                    _ => new AutonomousPriority(category, 0, index + 3, false)
                }).ToArray();
                engine.SetPlayerAutonomousPriorities(actor, options);
                var loaded = WorldCodec.Deserialize(WorldCodec.Serialize(engine.Snapshot()));
                Check(loaded.Characters.Single(character => character.Id == actor).AutonomousPriorities!.SequenceEqual(options),
                    "Saved priorities changed");
                loaded.PlayerAutoSchedule = true;
                AutonomousDecisions.Queue(loaded, new PriorityFixture(), requestedActors: [actor]);
                return loaded.Pending.Single(intent => intent.Intent.ActorId == actor).Intent.Kind;
            }
            Check(Choose(4, true, 0, 0, 1) == ActionKind.TrainMortalAttribute, "Higher utility bypassed priority levels");
            Check(Choose(2, true, 0, 2, 1) == ActionKind.TrainMortalAttribute, "Higher utility bypassed same-level order");
            Check(Choose(4, false, 0, 0, 1) == ActionKind.Transfer, "Disabled action selected or level zero was excluded");
        }),
        ("B06 existing declared actions map once to the Demo's fourteen autonomy categories", () =>
        {
            Check(Enum.GetValues<AutonomousActionCategory>().Length == 14, "Unexpected strategy category count");
            foreach (var kind in Enum.GetValues<ActionKind>())
                Check(Enum.IsDefined(AutonomousActionCategories.For(kind)), $"Unmapped action {kind}");
            Check(AutonomousActionCategories.For(ActionKind.HuntSmallGame) == AutonomousActionCategory.Gathering &&
                AutonomousActionCategories.For(ActionKind.ExploreDungeon) == AutonomousActionCategory.Exploration &&
                AutonomousActionCategories.For(ActionKind.BoardTurn) == AutonomousActionCategory.Combat,
                "Hunt, exploration and actual battle were conflated");
        }),
        ("B02 playable Demo preserves the same living controlled actor across save and switch requests", () =>
        {
            var configuration = GameConfiguration.Find();
            var role = configuration.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("固定角色", 73419, role, configuration);
            var loaded = WorldCodec.Deserialize(WorldCodec.Serialize(world));
            var engine = new SimulationEngine(loaded);
            string original = loaded.ControlledCharacterId;
            string target = loaded.Characters.First(actor => actor.Id != original && actor.Health > 0 &&
                !actor.Hostile && actor.MonsterKind == MonsterKind.None).Id;
            string before = WorldCodec.Digest(engine.Snapshot());
            Check(!engine.SwitchControlledCharacter(target, paused: true).Accepted &&
                !engine.SwitchControlledCharacter(target, paused: false).Accepted,
                "A living Demo player could switch to another actor");
            Check(engine.Snapshot().ControlledCharacterId == original && WorldCodec.Digest(engine.Snapshot()) == before,
                "Denied Demo switch changed world state");
        }),
        ("R6b scenario grants existing characters without copying money or characters",()=>{
            var a=RegionalWorldScenario.Create();var b=PlayerControlScenario.Create();
            Check(a.Characters.Count==b.Characters.Count&&JsonSerializer.Serialize(a.Ledger)==JsonSerializer.Serialize(b.Ledger)&&a.RandomState==b.RandomState,"Grant created assets or characters");
            Check(b.Time!.PlayerControl!.Grants.Count==2&&PlayerControl.CanSelect(b,"player")&&PlayerControl.CanSelect(b,Other)&&!PlayerControl.HasGrant(b,"npc:03"),"Incorrect initial control eligibility");WorldIntegrity.Validate(b);
        }),
        ("R6b switch requires pause eligibility and preserves all assets AP RNG time",()=>{
            var e=new SimulationEngine(PlayerControlScenario.Create());var before=e.Snapshot();string digest=WorldCodec.Digest(before);
            Check(!e.SwitchControlledCharacter(Other,false).Accepted&&!e.SwitchControlledCharacter("npc:03",true).Accepted&&WorldCodec.Digest(e.Snapshot())==digest,"Rejected switch mutated state");
            e.SetPlayerAutonomy(true);before=e.Snapshot();Check(e.SwitchControlledCharacter(Other,true).Accepted,"Qualified switch rejected");var w=e.Snapshot();
            Check(w.ControlledCharacterId==Other&&!w.PlayerAutoSchedule&&w.Clock==before.Clock&&w.RandomState==before.RandomState&&JsonSerializer.Serialize(w.Characters)==JsonSerializer.Serialize(before.Characters)&&JsonSerializer.Serialize(w.Ledger)==JsonSerializer.Serialize(before.Ledger)&&JsonSerializer.Serialize(w.Time!.Charges)==JsonSerializer.Serialize(before.Time!.Charges),"Switch moved state or charged cost");
            Check(ActionValidator.Validate(w,Train("old")) is not null&&ActionValidator.Validate(w,Train("new",Other)) is null,"Control boundary not updated");
        }),
        ("R6b pending former player commands are rejected after handoff",()=>{
            var e=new SimulationEngine(PlayerControlScenario.Create());e.Submit(Train("old-pending"));Check(e.SwitchControlledCharacter(Other,true).Accepted,"Switch rejected");e.AdvanceTo(600);
            var w=e.Snapshot();Check(!w.Time!.Charges.Any(c=>c.ActionId=="old-pending")&&w.Events.Any(x=>x.ActionId=="old-pending"&&x.Kind=="Rejected"),"Pending command retained old authority");
        }),
        ("R6b started training remains with original character and AI resumes",()=>{
            var e=new SimulationEngine(PlayerControlScenario.Create());e.Submit(Train("original-batch",count:6));e.AdvanceTo(600);var before=e.Snapshot();
            Check(e.SwitchControlledCharacter(Other,true).Accepted,"Busy original cannot hand off");var switched=e.Snapshot();
            Check(switched.MortalTrainingWork.Single().Intent.ActorId=="player"&&switched.MortalTrainingWork.Single().RemainingIterations==before.MortalTrainingWork.Single().RemainingIterations,"Work transferred/reset");
            e.AdvanceTo(3600);var w=e.Snapshot();Check(w.Time!.ActionRuntime!.Actions["original-batch"].Phase==ActionPhase.Completed&&w.Methods!.Learners["player"]["QingyunFist"]==6&&w.Methods.Learners[Other]["QingyunFist"]==0,"Original reward changed owner");
            e.AdvanceTo(4200,true);w=e.Snapshot();
            // Existing FIFO budget may first drain the fresh world's startup requests.
            for(int n=0;n<=w.Characters.Count/w.Rules.DecisionBudget+1&&!w.Time!.Charges.Any(c=>c.ActorId=="player"&&c.ActionId!="original-batch");n++){e.Step(true);w=e.Snapshot();}
            Check(w.Time!.Charges.Any(c=>c.ActorId=="player"&&c.ActionId!="original-batch"),"Old character never resumed AI activity: "+JsonSerializer.Serialize(w.Time.EventDecisions!.Traces.GetValueOrDefault("player")));
        }),
        ("R6b selecting busy target preserves accepted NPC work and blocks new commands",()=>{
            var e=new SimulationEngine(PlayerControlScenario.Create());e.Submit(Train("npc-started",Other,DecisionSource.Npc,2));e.AdvanceTo(0);Check(e.SwitchControlledCharacter(Other,true).Accepted,"Busy target cannot be selected");
            Check(!e.ExecutePlayerActivity(Train("double-work",Other)).Accepted,"Started overlapping work");e.AdvanceTo(1200);
            Check(e.Snapshot().Time!.ActionRuntime!.Actions["npc-started"].Phase==ActionPhase.Completed&&e.Snapshot().Methods!.Learners[Other]["QingyunFist"]==2,"Accepted NPC work rejected after switch");
        }),
        ("R6b accepted deferred medicine still completes for former controller",()=>{
            var w=PlayerControlScenario.Create();w.Characters=w.Characters.Select(a=>a.Id=="player"?a with {Health=50}:a).ToList();w.Ledger.Add(new(w.NextSequence++,0,"control-medicine-fixture","$genesis","player","ointment",1,"Genesis"));
            var e=new SimulationEngine(w);long before=Inventory.Balance(w,"player","ointment");var use=new ActionIntent("accepted-medicine","player","player","ointment",1,0,DecisionSource.Player,ActionKind.UseMedicine);
            e.Submit(use);e.AdvanceTo(0);Check(e.Snapshot().Time!.Deferred.Count==1,"No deferred medicine fixture");Check(e.SwitchControlledCharacter(Other,true).Accepted,"Switch rejected");e.AdvanceTo(600);w=e.Snapshot();
            Check(Inventory.Balance(w,"player","ointment")==before-1&&w.Characters.Single(a=>a.Id=="player").Health>50&&w.Time!.Deferred.Count==0&&!w.Events.Any(x=>x.ActionId==use.Id&&x.Kind=="TimedCompletionRejected"),"Accepted completion lost permission");
        }),
        ("R6b revoke is idempotent stops time and permits manual eligible replacement",()=>{
            var e=new SimulationEngine(PlayerControlScenario.Create());e.SetPlayerAutonomy(true);Check(e.RevokeControlGrant("player","fixture revoke"),"Revoke failed");string digest=WorldCodec.Digest(e.Snapshot());
            Check(!e.RevokeControlGrant("player","again")&&WorldCodec.Digest(e.Snapshot())==digest,"Repeated revoke changed audit");
            var stopped=e.AdvanceTo(3600,true);Check(stopped.Reason==AdvanceStopReason.ControlRequired&&stopped.WorldTime==0&&e.RequiresControlSelection&&!e.Snapshot().PlayerAutoSchedule,"Revoked controller advanced time");
            Check(!e.ExecutePlayerActivity(Train("revoked-action")).Accepted,"Revoked player action accepted");Check(e.SwitchControlledCharacter(Other,true).Accepted&&!e.RequiresControlSelection,"Manual replacement failed");
        }),
        ("R6b no eligible characters remains paused with retained observer identity",()=>{
            var e=new SimulationEngine(PlayerControlScenario.Create());e.RevokeControlGrant("player","none");e.RevokeControlGrant(Other,"none");e.Step(true);var w=e.Snapshot();
            Check(e.RequiresControlSelection&&w.ControlledCharacterId=="player"&&w.Clock.Tick==0&&!w.Characters.Any(a=>PlayerControl.CanSelect(w,a.Id)),"Invalid no-control state");
            Check(!e.SwitchControlledCharacter(Other,true).Accepted,"Selected revoked character");try{e.SetPlayerAutonomy(true);throw new Exception("Enabled auto without controller");}catch(InvalidOperationException){}WorldIntegrity.Validate(w);
        }),
        ("R6b zero health outside combat requests selection without inventing death",()=>{
            var w=PlayerControlScenario.Create();w.Characters=w.Characters.Select(a=>a.Id=="player"?a with {Health=0}:a).ToList();var e=new SimulationEngine(w);
            Check(e.AdvanceTo(600).Reason==AdvanceStopReason.ControlRequired&&e.SwitchControlledCharacter(Other,true).Accepted&&e.Snapshot().Characters.Any(a=>a.Id=="player"&&a.Health==0),"Incapacitation control handling failed");
        }),
        ("R6b active battle forbids switching either combatant",()=>{
            var w=PlayerControlScenario.Create();var player=w.Characters.Single(a=>a.Id=="player");w.Characters=w.Characters.Select(a=>a.Id==Other?a with {Hostile=true,DemoLocationId=player.DemoLocationId,HexPosition=player.HexPosition}:a).ToList();
            var e=new SimulationEngine(w);e.Submit(new("control-battle",Other,"player","combat",1,0,DecisionSource.Npc,ActionKind.Engage));e.AdvanceTo(0);var before=e.Snapshot();Check(before.BoardBattle?.Phase==BoardBattlePhase.Active,"No battle fixture");
            Check(!e.SwitchControlledCharacter(Other,true).Accepted&&WorldCodec.Digest(before)==WorldCodec.Digest(e.Snapshot()),"Switched active battle");
        }),
        ("R6b JSON SQLite retain grants revocation work and switch history",()=>{
            var e=new SimulationEngine(PlayerControlScenario.Create());e.Submit(Train("persisted-work",count:3));e.AdvanceTo(600);e.SwitchControlledCharacter(Other,true);e.RevokeControlGrant("player","persist revoked");var snapshot=e.Snapshot();
            foreach(string extension in new[]{"json","sqlite"}){
                string path=Path.Combine(Path.GetTempPath(),"r6b-"+Guid.NewGuid()+"."+extension);
                try{var store=WorldStores.ForPath(path);store.Save(path,snapshot);var copy=store.Load(path);Check(WorldCodec.Digest(snapshot)==WorldCodec.Digest(copy),"Grant snapshot changed");var a=new SimulationEngine(WorldCodec.Clone(snapshot));var b=new SimulationEngine(copy);a.AdvanceTo(1800);b.AdvanceTo(1800);Check(WorldCodec.Digest(a.Snapshot())==WorldCodec.Digest(b.Snapshot()),"Controlled work continuation differs");
                    if(extension=="json"){var node=JsonNode.Parse(File.ReadAllText(path))!;Check(node["SchemaVersion"]!.GetValue<int>()==10,"Missing control format guard");node["SchemaVersion"]=9;File.WriteAllText(path,node.ToJsonString());try{store.Load(path);throw new Exception("Old format hid grants");}catch(InvalidDataException){}}
                }finally{if(File.Exists(path))File.Delete(path);}
            }
        }),
        ("R6b forged controlled ID or source history is rejected",()=>{
            var w=PlayerControlScenario.Create();w.ControlledCharacterId=Other;try{WorldIntegrity.Validate(w);throw new Exception("Forged control accepted");}catch(InvalidDataException){}
            w=PlayerControlScenario.Create();var grant=w.Time!.PlayerControl!.Grants[Other];w.Time.PlayerControl.Grants[Other]=grant with {EligibilityReason="sect-member"};try{WorldIntegrity.Validate(w);throw new Exception("Relationship granted control");}catch(InvalidDataException){}
        }),
        ("R6b new game resets qualification history but legacy worlds remain legacy",()=>{
            var e=new SimulationEngine(PlayerControlScenario.Create());e.SwitchControlledCharacter(Other,true);e.RevokeControlGrant("player","reset");var fresh=NewGameFactory.CreateLike(e.Snapshot(),"新角色");
            Check(fresh.ControlledCharacterId=="player"&&fresh.Time!.PlayerControl!.Changes.Count==2&&fresh.Time.PlayerControl.Grants.Values.All(g=>g.RevokedAt is null)&&fresh.Time.Charges.Count==0,"New game copied revoked grants/work");
            var old=RegionalWorldScenario.Create();Check(old.Time!.PlayerControl is null&&NewGameFactory.CreateLike(old,"舊模式").Time!.PlayerControl is null,"Legacy auto-converted");
        })
    };
}
