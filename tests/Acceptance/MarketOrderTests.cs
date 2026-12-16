using Cultivation.Domain;
using Cultivation.AI;
using Cultivation.Simulation;
using Cultivation.Persistence;
using System.Text.Json.Nodes;

internal static class MarketOrderTests
{
    private sealed class HerbSeller : IActionPlanner
    {
        public IReadOnlyList<ScoredAction> Evaluate(LocalObservation observation) =>
            [new(new("r5-auto-sell", observation.Actor.Id, "market", "herb", 1, 0, DecisionSource.Npc, ActionKind.Sell),
                10000, "Exercise the NPC order routing")];
    }
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    internal static WorldState Fresh()
    {
        var w=TestScenarioCatalog.Create("methods");DiscreteTime.EnableFresh(w);ActionLifecycle.EnableFresh(w);EventDecisions.EnableFresh(w);ContentProfile.EnableFresh(w);MarketOrders.EnableFresh(w);
        // Same-location finite fixtures; no test-market issuance.
        var player=w.Characters.Single(a=>a.Id=="player");w.Characters=w.Characters.Select(a=>a with {DemoLocationId="town",HexPosition=player.HexPosition}).ToList();
        foreach(string owner in new[]{"player","npc:03","npc:06","npc:09"}){
            w.Ledger.Add(new(w.NextSequence++,0,"r5-cash:"+owner,"$genesis",owner,"spirit-stone",1000,"Genesis"));
            w.Ledger.Add(new(w.NextSequence++,0,"r5-herbs:"+owner,"$genesis",owner,"herb",100,"Genesis"));
        }
        WorldIntegrity.Validate(w);return w;
    }
    internal static ActionIntent Post(string id,string actor,bool buy,long price,long quantity=1)=>new(id,actor,"market","herb",quantity,0,actor=="player"?DecisionSource.Player:DecisionSource.Npc,buy?ActionKind.PlaceMarketBuy:ActionKind.PlaceMarketSell,LimitPrice:price);
    private static void Start(SimulationEngine e,ActionIntent i){Check(ActionValidator.Validate(e.Snapshot(),i) is null,"Invalid fixture: "+ActionValidator.Validate(e.Snapshot(),i));e.Submit(i);e.AdvanceTo(e.WorldTimeSeconds!.Value);Check(e.Snapshot().Time!.ActionRuntime!.Actions.ContainsKey(i.Id),"Command rejected");}
    private static void Finish(SimulationEngine e)=>e.AdvanceTo(e.WorldTimeSeconds!.Value+600);
    public static IEnumerable<(string Name,Action Body)> Cases=>new (string,Action)[]{
        ("R07 legacy market buys and sells use the actual personal payer and inventory", () =>
        {
            var world = AutonomousWorld.Create();
            int index = world.Characters.FindIndex(item => item.Id == world.ControlledCharacterId);
            var player = world.Characters[index];
            foreach (string item in new[] { "herb", "spirit-stone" })
                world.Ledger.Add(new(world.NextSequence++, 0, "legacy-reserve-fixture", "$genesis", player.Id, item, 100, "Genesis"));
            world.Characters[index] = player with { InventoryGoals =
            [
                new(InventoryGoalHorizon.Short, "herb", Inventory.Balance(world, player.Id, "herb")),
                new(InventoryGoalHorizon.Long, "spirit-stone", Inventory.Balance(world, player.Id, "spirit-stone"))
            ] };
            var actors = world.Characters.ToDictionary(item => item.Id);
            var buy = new ActionIntent("legacy-cash", player.Id, "market", "herb", 1, 0, DecisionSource.Player, ActionKind.Buy,
                OrganizationId: "sect");
            var sell = buy with { Id = "legacy-stock", Kind = ActionKind.Sell };
            Check(ActionValidator.Validate(world, buy) is null && ActionValidator.Validate(world, sell) is null &&
                ActionValidator.ValidateDecision(world, buy, actors, null)?.Contains("錢財", StringComparison.Ordinal) == true &&
                ActionValidator.ValidateDecision(world, sell, actors, null)?.Contains("庫存", StringComparison.Ordinal) == true,
                "Personnel trading through the legacy market could override either reserve with an unused organization field");
        }),
        ("R07 autonomous bids preserve personal money while explicit orders may spend it", () =>
        {
            var engine = new SimulationEngine(Fresh());
            const string actor = "player";
            var bid = Post("cash-reserve-bid", actor, true, 6, quantity: 2);
            long cash = Inventory.Balance(engine.Snapshot(), actor, "spirit-stone");
            var goal = new InventoryGoal(InventoryGoalHorizon.Long, "spirit-stone", cash - 11);
            var priorities = AutonomousPriority.Preset();
            engine.SavePlayerStrategy(actor, priorities, [goal]);
            var world = engine.Snapshot();
            Check(ActionValidator.ValidateDecision(world, bid, world.Characters.ToDictionary(item => item.Id), null)?
                .Contains("錢財", StringComparison.Ordinal) == true && ActionValidator.Validate(world, bid) is null,
                "The automated bid spent past the money reserve or the manual order was rejected");
            engine.SavePlayerStrategy(actor, priorities, [goal with { Quantity = cash - 12 }]);
            world = engine.Snapshot();
            Check(ActionValidator.ValidateDecision(world, bid, world.Characters.ToDictionary(item => item.Id), null) is null,
                "A bid leaving exactly the requested money reserve was blocked");
            Start(engine, bid);
            engine.SavePlayerStrategy(actor, priorities, [goal with { Quantity = cash }]);
            Finish(engine);
            var settled = engine.Snapshot();
            Check(settled.Time!.MarketOrders!.Orders[bid.Id] is { Phase: MarketOrderPhase.Open, EscrowRemaining: 12 } &&
                Inventory.Balance(settled, actor, "spirit-stone") == cash - 12,
                "Updating the reserve after escrow changed an accepted bid");
        }),
        ("R07 manual orders can override a stock goal, while later goals do not cancel accepted orders", () =>
        {
            var engine = new SimulationEngine(Fresh());
            const string actor = "player";
            var order = Post("manual-stock-goal", actor, false, 6, quantity: 2);
            long stock = Inventory.Balance(engine.Snapshot(), actor, "herb");
            var goal = new[] { new InventoryGoal(InventoryGoalHorizon.Long, "herb", stock) };
            var priorities = AutonomousPriority.Preset();
            engine.SavePlayerStrategy(actor, priorities, goal);
            var planned = engine.Snapshot();
            Check(ActionValidator.ValidateDecision(planned, order, planned.Characters.ToDictionary(item => item.Id), null)?
                .Contains("庫存目標", StringComparison.Ordinal) == true && ActionValidator.Validate(planned, order) is null,
                "The stock goal did not distinguish player autonomy from a manual order.");
            Start(engine, order);
            engine.SavePlayerStrategy(actor, priorities, [goal[0] with { Quantity = stock + 1 }]);
            Finish(engine);
            var settled = WorldCodec.Clone(engine.Snapshot());
            Check(settled.Time!.MarketOrders!.Orders[order.Id] is { Phase: MarketOrderPhase.Open, Remaining: 2 } &&
                Inventory.Balance(settled, actor, "herb") == stock - 2,
                "Changing the goal canceled or repeated an already reserved order.");
        }),
        ("G01 only actual personal market fills grow each counterparty's familiarity", () =>
        {
            var world = Fresh();
            const string buyer = "player", seller = "npc:03", unrelated = "npc:06";
            world.SocialRules = (world.SocialRules ?? new()) with { RelationshipDetails = new(2, 1) };
            var engine = new SimulationEngine(world);
            Start(engine, Post("familiarity-ask", seller, false, 6, 2)); Finish(engine);
            Start(engine, Post("familiarity-nonmatching", unrelated, true, 4)); Finish(engine);
            Check(engine.Snapshot().Relationships.Count == 0, "An unmatched order altered personal relationships");
            Start(engine, Post("familiarity-buy", buyer, true, 7)); Finish(engine);
            var first = engine.Snapshot();
            var fill = first.Time!.MarketOrders!.Fills.Single();
            var related = first.Relationships.Where(relation => relation.FromId is buyer or seller && relation.ToId is buyer or seller).ToArray();
            Check(first.Relationships.Count == 2 && related.Select(r => r.FromId).Distinct().Count() == 2 && related.All(r =>
                r.Familiarity == 2 && r.Affinity == 0 && r.Trust == 0 && r.Awe == 0 && r.Grudge == 0 &&
                r.LastInteraction is { Kind: RelationshipInteractionKind.Trade } item && item.ActionId == fill.Id),
                "A real fill failed to update only its counterparties exactly once");
            var restored = new SimulationEngine(WorldCodec.Clone(first));
            restored.Submit(Post("familiarity-buy", buyer, true, 7));
            restored.AdvanceTo(restored.WorldTimeSeconds!.Value);
            Check(restored.Snapshot().Relationships.SequenceEqual(first.Relationships), "Resubmission duplicated familiarity");
            Start(restored, Post("familiarity-buy-again", buyer, true, 7)); Finish(restored);
            var second = restored.Snapshot();
            Check(second.Time!.MarketOrders!.Fills.Count == 2 && second.Relationships.All(r => r.Familiarity == 4 &&
                r.LastInteraction?.ActionId == second.Time.MarketOrders.Fills[^1].Id), "Separate partial fills did not keep separate interactions");
        }),
        ("D11 market escrow index matches ledger after reservation, partial fill and refund",()=>{
            var w=new WorldState();
            const string order="$order:partial",item="spirit-stone";
            w.Ledger.Add(new(1,0,"initial","$genesis","buyer",item,15,"Genesis"));
            w.Ledger.Add(new(2,0,"bid","buyer",order,item,15,"OrderReserved"));
            Inventory.BeginFrame(w);
            Check(Inventory.Balance(w,order,item)==15,"Indexed bid missing");
            w.Ledger.Add(new(3,1,"fill",order,"seller",item,6,"MarketFill"));
            Check(Inventory.Balance(w,order,item)==9,"Indexed bid missed debit");
            w.Ledger.Add(new(4,2,"cancel",order,"buyer",item,9,"OrderRefund"));
            Check(Inventory.Balance(w,order,item)==0 && Inventory.Balance(w,"buyer",item)==9 &&
                Inventory.Balance(w,"seller",item)==6 && Inventory.Balance(w,"$genesis",item)==-15,"Indexed refund or issuance mismatch");
        }),
        ("D04 purchased manual unlocks training only after study and restores mid-lesson",()=>{
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(r=>r.Id=="merchant");
            var world=PlayableDemoScenario.Create("購書",73419,role);
            var region=world.HexMap!.Regional!.Regions[0];
            string manual=MethodTraining.ManualId("LiuxiSword"),seller="npc:03",player=world.ControlledCharacterId;
            world.Characters=world.Characters.Select(a=>a.Id==player||a.Id==seller ?
                a with {RegionId=region.Id,HexPosition=region.Town,DemoLocationId="town"} : a).ToList();
            string den=world.HexMap.NodeHistory!.Single(n=>n.Kind==HexWorldNodeKind.MonsterDen).Id;
            world.Ledger.Add(new(world.NextSequence++,0,"seller-fixture",den,seller,manual,1,"FixtureTransfer"));
            var study=new ActionIntent("read-purchased-manual",player,player,"method:LiuxiSword",1,0,DecisionSource.Player,ActionKind.TrainMortalAttribute);
            Check(ActionValidator.Validate(world,study) is not null && MarketOrders.Reference(world,region.MarketOwner,manual)==0,"Unowned book or untraded quote");
            var engine=new SimulationEngine(world);
            Start(engine,Post("manual-sell",seller,false,2) with {ResourceId=manual});Finish(engine);
            Start(engine,Post("manual-buy",player,true,3) with {ResourceId=manual});Finish(engine);
            var bought=engine.Snapshot();
            Check(Inventory.Balance(bought,player,manual)==1 && Inventory.Balance(bought,seller,manual)==0 &&
                Inventory.Balance(bought,seller,"spirit-stone")==Inventory.Balance(world,seller,"spirit-stone")+2 &&
                MarketOrders.Reference(bought,region.MarketOwner,manual)==2,"Manual sale not settled");
            Start(engine,study);
            var pending=engine.Snapshot();
            Check(!pending.Methods!.Learners[player].ContainsKey("LiuxiSword"),"Study granted skill early");
            long due=pending.MortalTrainingWork.Single(t=>t.Intent.Id==study.Id).DueAtSeconds!.Value;
            string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".sqlite");
            try
            {
                var store=new SqliteWorldStore();store.Save(path,pending);
                var restored=new SimulationEngine(store.Load(path));
                restored.AdvanceTo(due);engine.AdvanceTo(due);
                var trained=restored.Snapshot();
                Check(trained.Methods!.Learners[player]["LiuxiSword"]>0 && trained.Events.Count(e=>e.Kind=="MethodLearnedFromManual" && e.ActionId==study.Id)==1 &&
                    WorldCodec.Digest(trained)==WorldCodec.Digest(engine.Snapshot()),"Saved first study duplicated or diverged");
                var lost=WorldCodec.Clone(pending);
                lost.Ledger.Add(new(lost.NextSequence++,lost.Clock.Tick,"lost-book",player,seller,manual,1,"FixtureTransfer"));
                var interrupted=new SimulationEngine(lost);interrupted.AdvanceTo(due);
                Check(!interrupted.Snapshot().Methods!.Learners[player].ContainsKey("LiuxiSword"),"Missing manual awarded first study");
            }
            finally {if(File.Exists(path)) File.Delete(path);}
        }),
        ("D03 spirit stone exchange uses actual local orders, preserves escrow and has no pre-trade rate",()=>{
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(r=>r.Id=="merchant");
            var world=PlayableDemoScenario.Create("試市",73419,role);
            string crystal=MarketOrders.SpiritStoneResource(world)!;
            var region=world.HexMap!.Regional!.Regions[0];
            string buyer=world.Characters.First(a=>a.Id!=world.ControlledCharacterId && !a.Hostile &&
                a.MonsterKind==MonsterKind.None && Inventory.Balance(world,a.Id,"spirit-stone")>=8).Id;
            world.Characters=world.Characters.Select(a=>a.Id==world.ControlledCharacterId||a.Id==buyer
                ? a with { RegionId=region.Id, HexPosition=region.Town, DemoLocationId="town" } : a).ToList();
            Check(MarketOrders.Observe(world,world.ControlledCharacterId,region.MarketOwner,crystal)?.ReferencePrice==0,"Untraded currency has a rate");
            var engine=new SimulationEngine(world);
            Start(engine,Post("crystal-ask",world.ControlledCharacterId,false,6) with { ResourceId=crystal }); Finish(engine);
            Start(engine,Post("crystal-bid",buyer,true,8) with { ResourceId=crystal }); Finish(engine);
            var result=engine.Snapshot();
            Check(Inventory.Balance(result,buyer,crystal)==Inventory.Balance(world,buyer,crystal)+1 &&
                Inventory.Balance(result,buyer,"spirit-stone")==Inventory.Balance(world,buyer,"spirit-stone")-6,"Exchange paid wrong assets");
            Check(MarketOrders.Reference(result,region.MarketOwner,crystal)==6 &&
                MarketOrders.Reference(result,world.HexMap.Regional.Regions[1].MarketOwner,crystal)==0,"Regional rate leaked");
            string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".sqlite");
            try {var store=new SqliteWorldStore();store.Save(path,result);
                Check(WorldCodec.Digest(store.Load(path))==WorldCodec.Digest(result),"Currency exchange did not survive save");
            } finally {if(File.Exists(path))File.Delete(path);}
        }),
        ("D02 personal trade intelligence survives restore and expires only for the trading parties",()=>{
            var fresh = Fresh();
            PlayerControl.EnableFresh(fresh);
            var engine = new SimulationEngine(fresh);
            Start(engine,Post("known-ask","npc:03",false,6)); Finish(engine);
            Start(engine,Post("known-bid","player",true,7)); Finish(engine);
            var original = engine.Snapshot().ControlledCharacterId;
            var other = fresh.Time!.PlayerControl!.Rules.InitialCharacters.First(id => id != original && id != "npc:03");
            Check(engine.SwitchControlledCharacter(other,true).Accepted &&
                !MarketOrders.RecentPersonalFills(engine.Snapshot(),other,"herb").Any(),"Switch disclosed another actor's fill");
            Check(engine.SwitchControlledCharacter(original,true).Accepted,"Could not return to original actor");
            var world = WorldCodec.Clone(engine.Snapshot());
            var own = MarketOrders.RecentPersonalFills(world,"player","herb").Single();
            Check(own.UnitPrice==6 && MarketOrders.RecentPersonalFills(world,"npc:03","herb").Single()==own &&
                !MarketOrders.RecentPersonalFills(world,"npc:06","herb").Any() &&
                !MarketOrders.RecentPersonalFills(world,"player","ore").Any(),"Trade receipt leaked or lost attribution");
            long expiry = own.AtSeconds + world.Rules.MemoryTicks*DiscreteTime.SecondsPerStep(world);
            world.Time!.DiscreteEvents!.WorldTime=expiry-1;
            Check(MarketOrders.RecentPersonalFills(world,"player","herb").Any(),"Knowledge expired early");
            world.Time.DiscreteEvents.WorldTime=expiry;
            Check(!MarketOrders.RecentPersonalFills(world,"player","herb").Any() && world.Time.MarketOrders!.Fills.Count==1,
                "Expiration altered transaction history or retained stale intelligence");
        }),
        ("R5 NPC candidate routes through local order submission and settles against a player bid", () =>
        {
            var world = Fresh();
            world.Time!.EventDecisions!.Ready.Clear();
            var engine = new SimulationEngine(world);
            Start(engine, Post("r5-player-bid", "player", true, 9));
            Finish(engine);
            world = engine.Snapshot();
            world.Time!.EventDecisions!.Ready.Clear();
            EventDecisions.Request(world, "npc:03", DecisionTrigger.KnownNotification);
            engine = new SimulationEngine(world, new HerbSeller());
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value, true);
            Finish(engine);
            var saved = engine.Snapshot();
            var market = saved.Time!.MarketOrders!;
            var order = market.Orders["r5-auto-sell"];
            var fill = market.Fills.Single();
            Check(order.OwnerId == "npc:03" && order.Phase == MarketOrderPhase.Filled &&
                fill.BuyOrderId == "r5-player-bid" && fill.SellOrderId == order.Id && fill.UnitPrice == 9,
                "NPC did not use the local public bid and settle through the shared order book");
            WorldIntegrity.Validate(saved);
        }),
        ("R5 posting reserves real assets before activation and retains escrow after operation",()=>{
            var w=Fresh();long cash=Inventory.Balance(w,"player","spirit-stone");var e=new SimulationEngine(w);Start(e,Post("bid","player",true,8,5));w=e.Snapshot();
            Check(w.Time!.MarketOrders!.Orders["bid"].Phase==MarketOrderPhase.Submitting&&Inventory.Balance(w,"player","spirit-stone")==cash-40,"Not reserved at start");
            Finish(e);w=e.Snapshot();Check(w.Time!.MarketOrders!.Orders["bid"].Phase==MarketOrderPhase.Open&&w.Time.ActionRuntime!.Actions["bid"].Phase==ActionPhase.Completed&&Inventory.Balance(w,"$order:bid","spirit-stone")==40,"Posting completion refunded open order");
        }),
        ("R5 price time priority resting price partial fills and immediate improvement refunds",()=>{
            var e=new SimulationEngine(Fresh());Start(e,Post("first-ask","npc:03",false,5,2));Start(e,Post("cheaper-ask","npc:06",false,4,2));Start(e,Post("same-ask","npc:09",false,5,2));Finish(e);
            long cash=Inventory.Balance(e.Snapshot(),"player","spirit-stone"),herbs=Inventory.Balance(e.Snapshot(),"player","herb");Start(e,Post("buy","player",true,8,5));Finish(e);var w=e.Snapshot();var m=w.Time!.MarketOrders!;
            Check(m.Fills.Select(f=>f.SellOrderId).SequenceEqual(new[]{"cheaper-ask","first-ask","same-ask"}),"Wrong priority");
            Check(m.Fills.Select(f=>f.UnitPrice).SequenceEqual(new long[]{4,5,5})&&m.Orders["same-ask"].Remaining==1,"Wrong resting price or partial fill");
            Check(Inventory.Balance(w,"player","spirit-stone")==cash-23&&Inventory.Balance(w,"player","herb")==herbs+5&&m.Orders["buy"].Refunded==17,"Incorrect transfer/improvement");
            Check(MarketOrders.Reference(w,"market","herb")==23m/5,"Wrong quantity-weighted reference");WorldIntegrity.Validate(w);
        }),
        ("R5 incoming sell executes against older bid and self trading is excluded",()=>{
            var e=new SimulationEngine(Fresh());Start(e,Post("self-bid","player",true,9,2));Finish(e);Start(e,Post("self-ask","player",false,4,1));Finish(e);
            Check(e.Snapshot().Time!.MarketOrders!.Fills.Count==0,"Self fill occurred");Start(e,Post("other-ask","npc:03",false,4,1));Finish(e);
            Check(e.Snapshot().Time!.MarketOrders!.Fills.Single().UnitPrice==9,"Older bid did not set price");
        }),
        ("R5 cancellation consumes time AP and refunds only remaining quantity once",()=>{
            var e=new SimulationEngine(Fresh());Start(e,Post("ask","player",false,4,5));Finish(e);Start(e,Post("buy","npc:03",true,4,2));Finish(e);
            var before=e.Snapshot();long herbs=Inventory.Balance(before,"player","herb");int ap=before.Time!.Budgets.Single(b=>b.ActorId=="player").Remaining;
            var cancel=new ActionIntent("cancel","player","ask","herb",1,0,DecisionSource.Player,ActionKind.CancelMarketOrder);Start(e,cancel);
            Check(e.Snapshot().Time!.MarketOrders!.Orders["ask"].Phase==MarketOrderPhase.Open,"Cancelled before operation elapsed");Finish(e);var w=e.Snapshot();
            Check(w.Time!.MarketOrders!.Orders["ask"].Phase==MarketOrderPhase.Cancelled&&Inventory.Balance(w,"player","herb")==herbs+3&&w.Time.Budgets.Single(b=>b.ActorId=="player").Remaining==ap-1,"Refund/AP wrong");
            e.Submit(cancel);e.AdvanceTo(e.WorldTimeSeconds!.Value);Check(Inventory.Balance(e.Snapshot(),"player","herb")==herbs+3,"Replay refunded twice");
        }),
        ("R5 expiry is scheduled and SQLite JSON partial-order continuation is identical",()=>{
            var e=new SimulationEngine(Fresh());Start(e,Post("ask","player",false,4,5));Finish(e);Start(e,Post("bid","npc:03",true,5,2));Finish(e);var snapshot=e.Snapshot();
            foreach(string extension in new[]{"json","sqlite"}){
                string path=Path.Combine(Path.GetTempPath(),"r5-"+Guid.NewGuid()+"."+extension);
                try{var store=WorldStores.ForPath(path);store.Save(path,snapshot);var copy=store.Load(path);Check(WorldCodec.Digest(copy)==WorldCodec.Digest(snapshot),"Order/escrow/queue lost");
                    var a=new SimulationEngine(WorldCodec.Clone(snapshot));var b=new SimulationEngine(copy);long due=snapshot.Time!.MarketOrders!.Orders["ask"].ExpiresAt;a.AdvanceTo(due);b.AdvanceTo(due);
                    Check(WorldCodec.Digest(a.Snapshot())==WorldCodec.Digest(b.Snapshot())&&b.Snapshot().Time!.MarketOrders!.Orders["ask"].Phase==MarketOrderPhase.Expired,"Expiry continuation mismatch");}
                finally{if(File.Exists(path))File.Delete(path);}
            }
        }),
        ("R5 invalid assets overflow location authority and forged escrow are rejected",()=>{
            var w=Fresh();Check(ActionValidator.Validate(w,Post("huge","player",true,long.MaxValue,2)) is not null,"Overflow accepted");
            Check(ActionValidator.Validate(w,Post("poor","player",true,10000,10)) is not null,"Unfunded bid accepted");
            Check(ActionValidator.Validate(w,Post("org","npc:03",false,4) with {OrganizationId="sect"}) is not null,"Organization theft allowed");
            w.Characters=w.Characters.Select(a=>a.Id=="player"?a with {DemoLocationId="grove"}:a).ToList();Check(ActionValidator.Validate(w,Post("far","player",false,4)) is not null,"Wrong location accepted");
            var e=new SimulationEngine(Fresh());Start(e,Post("real","player",true,4,2));w=e.Snapshot();w.Time!.MarketOrders!.Orders["real"].Reserved++;
            try{WorldIntegrity.Validate(w);throw new Exception("Forged escrow accepted");}catch(InvalidDataException){}
        }),
        ("R5 order knowledge does not reveal remote live prices or private cash",()=>{
            var w=Fresh();w.Characters=w.Characters.Select(a=>a.Id=="player"?a with {DemoLocationId="grove",HexPosition=HexNavigation.Resolve(w.HexMap!,"grove")}:a).ToList();
            Check(MarketOrders.Observe(w,"player","market","herb") is null,"Remote book leaked");
            w.Characters=w.Characters.Select(a=>a.Id=="player"?a with {DemoLocationId="town",HexPosition=HexNavigation.Resolve(w.HexMap!,"town")}:a).ToList();var fact=MarketOrders.Observe(w,"player","market","herb")!;
            w.Characters=w.Characters.Select(a=>a.Id=="player"?a with {DemoLocationId="grove",HexPosition=HexNavigation.Resolve(w.HexMap!,"grove")}:a).ToList();
            var e=new SimulationEngine(w);Start(e,Post("new-ask","npc:03",false,9,2));Finish(e);w=e.Snapshot();
            var cached=MarketOrders.Observe(w,"player","market","herb");
            Check(cached is not null&&cached.ObservedAt==fact.ObservedAt&&cached.ReferencePrice==fact.ReferencePrice&&cached.Asks.SequenceEqual(fact.Asks)&&cached.Bids.SequenceEqual(fact.Bids),"Unseen live book changed cached fact");
            w.Time!.DiscreteEvents!.WorldTime=fact.ExpiresAt;Check(MarketOrders.Observe(w,"player","market","herb") is null,"Expired knowledge returned");
        }),
        ("R5 wire eight rejects hidden orders in old format and new game resets book",()=>{
            var w=Fresh();string path=Path.Combine(Path.GetTempPath(),"r5-"+Guid.NewGuid()+".json");
            try{new JsonWorldStore().Save(path,w);var node=JsonNode.Parse(File.ReadAllText(path))!;Check(node["SchemaVersion"]!.GetValue<int>()==8,"Missing wire guard");node["SchemaVersion"]=7;File.WriteAllText(path,node.ToJsonString());
                try{new JsonWorldStore().Load(path);throw new Exception("Old format hid orders");}catch(InvalidDataException){}
            }finally{if(File.Exists(path))File.Delete(path);}
            var e=new SimulationEngine(w);Start(e,Post("reset","player",true,4));Finish(e);var fresh=NewGameFactory.CreateLike(e.Snapshot(),"新交易者");Check(fresh.Time!.MarketOrders!.Orders.Count==0&&fresh.Time.Charges.Count==0,"New game copied live book");
        })
    };
}
