using Cultivation.Domain;
using Cultivation.Simulation;
using Cultivation.Persistence;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class RegionalWorldTests
{
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    private static ActionIntent Travel(string id,string target)=>new(id,"player",target,"travel",1,0,DecisionSource.Player,ActionKind.Travel);
    private static SimulationEngine Trip(out WorldRegion destination,out long cost)
    {
        var w=RegionalWorldScenario.Create();destination=w.HexMap!.Regional!.Regions[1];string target=RegionGeometry.PlaceId(w.HexMap,destination.Id,"town");
        cost=HexNavigation.Duration(w,w.Characters.Single(a=>a.Id=="player"),target);Check(cost<=w.Time!.Rules.DailyActionPoints,"Fixture route needs intermediate waypoint");
        var i=Travel("regional-trip",target);Check(ActionValidator.Validate(w,i) is null,"Travel rejected: "+ActionValidator.Validate(w,i));var e=new SimulationEngine(w);e.Submit(i);e.AdvanceTo(0);return e;
    }
    public static IEnumerable<(string Name,Action Body)> Cases=>new (string,Action)[]{
        ("D07 injured remote supplier without a treatment fee uses an owned ointment",()=>{
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(r=>r.Id=="wanderer");
            var world=PlayableDemoScenario.Create("居民自用藥物",73420,role);
            var region=world.HexMap!.Regional!.Regions[1];
            int index=world.Characters.FindIndex(a=>a.RegionId==region.Id && a.TestProfession==TestProfession.None &&
                Inventory.Balance(world,a.Id,"herb")==6);
            var patient=world.Characters[index] with {Health=55};
            world.Characters[index]=patient;
            var source=world.Characters.First(a=>a.Id!=patient.Id && Inventory.Balance(world,a.Id,"ointment")>0);
            world.Ledger.Add(new(world.NextSequence++,0,"care:personal-stock",source.Id,patient.Id,"ointment",1,"FixtureTransfer"));
            var engine=new SimulationEngine(world);
            engine.AdvanceTo(7200,autonomous:true);
            var result=engine.Snapshot();
            Check(result.Events.Any(e=>e.Kind=="MedicineUsed" && e.Detail==patient.Id+":ointment") &&
                result.Characters.Single(a=>a.Id==patient.Id).Health>55,"Remote resident never used the available medicine");
        }),
        ("D07 local physician purchases a finished ointment from the pharmacist for severe care",()=>{
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(r=>r.Id=="wanderer");
            var world=PlayableDemoScenario.Create("重傷用藥",73420,role);
            var region=world.HexMap!.Regional!.Regions[1];
            var doctor=world.Characters.Single(a=>a.RegionId==region.Id && a.TestProfession==TestProfession.Physician);
            var pharmacist=world.Characters.Single(a=>a.RegionId==region.Id && a.TestProfession==TestProfession.Pharmacist);
            long price=world.Time!.MarketOrders!.Settings.BasePrices["ointment"];
            Check(Inventory.Balance(world,doctor.Id,"spirit-stone")>=price,"Founding clinic cannot afford one treatment supply");
            Check(Inventory.Balance(world,pharmacist.Id,"ointment")==0,"Expected a pharmacist who must obtain the product through work");
            var engine=new SimulationEngine(world);
            for(int hour=1;hour<=24;hour++)
            {
                engine.AdvanceTo(hour*3600L,autonomous:true);
                var snapshot=engine.Snapshot();
                var market=snapshot.Time!.MarketOrders!;
                if(market.Fills.Any(f=>f.VenueId==region.MarketOwner && f.ResourceId=="ointment" &&
                    market.Orders[f.BuyOrderId].OwnerId==doctor.Id && market.Orders[f.SellOrderId].OwnerId==pharmacist.Id &&
                    f.UnitPrice==price && f.Quantity==1)) return;
            }
            throw new Exception("No local doctor and pharmacist settled the finished ointment order");
        }),
        ("D07 local herb supplier travels, gathers from finite regional stock and resells after running out",()=>{
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(r=>r.Id=="wanderer");
            void VerifyRegion(int regionIndex)
            {
                var w=PlayableDemoScenario.Create("補貨往返",73420,role);
                var region=w.HexMap!.Regional!.Regions[regionIndex];
                var buyer=w.Characters.Single(a=>a.Id.StartsWith("demo-resident:",StringComparison.Ordinal) && a.RegionId==region.Id && a.TestProfession==TestProfession.Pharmacist);
                var seller=w.Characters.Single(a=>a.RegionId==region.Id && a.TestProfession==TestProfession.None && Inventory.Balance(w,a.Id,"herb")==6);
                w.Ledger.Add(new(w.NextSequence++,0,"fixture:smaller-lot",seller.Id,region.ResourceOwner,"herb",3,"FixtureTransfer"));
                w.Ledger.Add(new(w.NextSequence++,0,"fixture:working-funds",region.MarketOwner,buyer.Id,"spirit-stone",30,"FixtureTransfer"));
                var engine=new SimulationEngine(w);
                for(int day=1;day<=5;day++)
                {
                    engine.AdvanceTo(day*86400L,autonomous:true);
                    var end=engine.Snapshot();
                    var market=end.Time!.MarketOrders!;
                    var fills=market.Fills.Where(f=>f.VenueId==region.MarketOwner && f.ResourceId=="herb" &&
                        market.Orders[f.SellOrderId].OwnerId==seller.Id).ToArray();
                    var gathered=end.Ledger.Where(e=>e.To==seller.Id && e.ResourceId=="herb" && e.Reason=="Gathered").ToArray();
                    if (regionIndex == 0)
                    {
                        Check(gathered.Length == 0, "Unaffiliated supplier gathered from a restricted sect grove");
                        Check(!end.Events.Any(e => e.Kind == "HexArrived" && e.Detail == seller.Id+":"+region.Resource &&
                            e.ActionId.StartsWith("herb-trip:"+seller.Id+":",StringComparison.Ordinal)),
                            "Supplier travelled to restock at a restricted sect grove");
                        if (day == 5 && fills.Any()) return;
                        continue;
                    }
                    if(fills.Sum(f=>f.Quantity)<=3 || gathered.Length==0) continue;
                    Check(gathered.All(g=>end.Ledger.Any(e=>e.ActionId==g.ActionId && e.From==region.ResourceOwner &&
                        e.ResourceId=="herb" && e.Quantity==g.Quantity)),"Restock did not reserve its actual local source");
                    Check(end.Events.Any(e=>e.Kind=="HexArrived" && e.Detail==seller.Id+":"+region.Resource) &&
                        end.Events.Any(e=>e.Kind=="HexArrived" && e.Detail==seller.Id+":"+region.Town),
                        "Seller obtained materials without travelling between resource and town");
                    foreach (var (owner, item) in new[] { (region.ResourceOwner, "herb"), (seller.Id, "herb"), (seller.Id, "spirit-stone") })
                    {
                        long balance = Inventory.Balance(end, owner, item);
                        if (balance > 0) end.Ledger.Add(new(end.NextSequence++, end.Clock.Tick, "fixture:exhausted", owner, "$sink", item, balance, "FixtureTransfer"));
                    }
                    var buyerOrder = market.Orders[fills[^1].BuyOrderId];
                    buyerOrder.Phase = MarketOrderPhase.Open;
                    buyerOrder.Remaining = 1;
                    buyerOrder.ExpiresAt = MarketOrders.Now(end) + 600;
                    var atTown = seller with { HexPosition = region.Town, DemoLocationId = "town" };
                    int sellerIndex = end.Characters.FindIndex(actor => actor.Id == seller.Id);
                    end.Characters[sellerIndex] = atTown;
                    Check(MarketOrderDecisions.RestockHerbs(end, atTown, DecisionSource.Npc) is null,
                        "A live order sent a supplier to a depleted herb field");
                    var atField = seller with { HexPosition = region.Resource, DemoLocationId = "grove" };
                    end.Characters[sellerIndex] = atField;
                    Check(MarketOrderDecisions.RestockHerbs(end, atField, DecisionSource.Npc) is { Kind: ActionKind.Travel } returnTrip &&
                        returnTrip.TargetId == region.Town.ToString(), "A supplier with an empty basket was stranded at a depleted field");
                    return;
                }
                throw new Exception($"No sale of gathered local herbs within five days in {region.Id}");
            }
            VerifyRegion(0);
            VerifyRegion(1);
        }),
        ("D11 regional connectivity validation rejects an isolated forest resource",()=>{
            var world=RegionalWorldScenario.Create();
            var map=world.HexMap!;
            var resource=map.Regional!.Regions[1].Resource;
            var neighbors=resource.Neighbors().ToHashSet();
            for(int index=0;index<map.Tiles.Count;index++)
                if(neighbors.Contains(map.Tiles[index].Coord))
                    map.Tiles[index]=map.Tiles[index] with {Mountain=true};
            Check(HexNavigation.Path(map,map.Regional.Regions[1].Town,resource) is null,"Fixture resource is reachable");
            try { RegionalWorldIntegrity.Validate(world); }
            catch(InvalidDataException) { return; }
            throw new Exception("A settlement with an unreachable supply passed world integrity");
        }),
        ("D02 D07 fixed-seed town orders and paid production replay across a SQLite checkpoint",()=>{
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(r=>r.Id=="wanderer");
            SimulationEngine NewGame()=>new(PlayableDemoScenario.Create("市鎮重播",73420,role));
            var uninterrupted=NewGame();
            var replay=NewGame();
            var isolated=replay.Snapshot();
            Check(isolated.Characters.All(a=>a.Aspiration!=Aspiration.Alchemy && a.Identity!=CharacterIdentity.Alchemist),
                "Fresh regional residents restored a retired identity or aspiration");
            var character=isolated.Characters.Single(c=>c.Id==isolated.ControlledCharacterId);
            character.DemoRole!.Stock!.Clear();
            character.MortalCultivation!.BaseAttributes.Clear();
            character.CurrentAttributeModifiers["preview"]=[];
            var preview=isolated.HexMap!;
            var originalTile=preview.Tiles[0];
            preview.Tiles[0]=originalTile with {Forest=!originalTile.Forest};
            preview.Tiles.RemoveAt(preview.Tiles.Count-1);
            Check(WorldCodec.Digest(uninterrupted.Snapshot())==WorldCodec.Digest(replay.Snapshot()),
                "Editing a map snapshot altered the original or identical new worlds disagree");
            uninterrupted.AdvanceTo(86400,autonomous:true);
            replay.AdvanceTo(3600,autonomous:true);
            var midpoint=replay.Snapshot();
            Check(midpoint.Time!.MarketOrders!.Orders.Values.Any(o=>o.Phase==MarketOrderPhase.Open ||
                o.Phase==MarketOrderPhase.Submitting),"Checkpoint must include an unsettled market order");
            string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".sqlite");
            try
            {
                var store=new SqliteWorldStore();
                var previewState=WorldCodec.Clone(midpoint);
                string originalDigest=WorldCodec.Digest(midpoint);
                var previewAction=previewState.Time!.ActionRuntime!.Actions.Values.First(a=>a.Transitions.Count>0);
                previewAction.Phase=ActionPhase.Cancelled;
                previewAction.Transitions.Clear();
                previewState.Time.ActionRuntime.Actions.Clear();
                previewState.Time.Charges.Clear();
                Check(WorldCodec.Digest(midpoint)==originalDigest,"Editing action history mutated the source snapshot");
                store.Save(path,midpoint);
                var resumed=new SimulationEngine(store.Load(path));
                resumed.AdvanceTo(86400,autonomous:true);
                var end=resumed.Snapshot();
                Check(end.Characters.Any(a=>a.RegionId!="valley" && a.Aspiration==Aspiration.Cultivation &&
                    a.Id.StartsWith("demo-resident:",StringComparison.Ordinal) && a.MortalCultivation is {} progress &&
                    (progress.Experience.Values.Any(value=>value>0) || progress.SpiritLevel>0 || progress.BodyLevel>0 ||
                        progress.QiInitiationExperience>0 || progress.QiLevel>0)),
                    "Off-screen residents with cultivation aspirations never completed personal training");
                Check(end.Time!.MarketOrders!.Fills.Count>0 && end.PaidServiceReceipts.Any(r=>r.Success) &&
                    WorldCodec.Digest(end)==WorldCodec.Digest(uninterrupted.Snapshot()),
                    "Restoring an active town changed the final orders, jobs, assets or event schedule");
            }
            finally { if(File.Exists(path)) File.Delete(path); }
        }),
        ("D07 remote town specialists and suppliers match finite local materials without player orders",()=>{
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(r=>r.Id=="wanderer");
            var w=PlayableDemoScenario.Create("遠方交易",73420,role);
            var region=w.HexMap!.Regional!.Regions[1];
            var locals=w.Characters.Where(c=>c.Id.StartsWith("demo-resident:",StringComparison.Ordinal) && c.RegionId==region.Id).Take(2).ToArray();
            var buyer=locals[0];
            var seller=locals[1];
            long price=w.Time!.MarketOrders!.Settings.BasePrices["herb"];
            long need=w.LifeSystem!.Recipes.Where(r=>r.Skill==LifeSkillKind.Pharmacy).Max(r=>r.Inputs.GetValueOrDefault("herb"));
            Check(buyer.TestProfession==TestProfession.Pharmacist && Inventory.Balance(w,buyer.Id,"herb")==0 &&
                Inventory.Balance(w,buyer.Id,"spirit-stone")>=need*price && Inventory.Balance(w,seller.Id,"herb")>=need,
                "The starting town has no funded pharmacist and local supplier");
            var engine=new SimulationEngine(w);
            for (int hour=1;hour<=12;hour++)
            {
                engine.AdvanceTo(hour*3600L,autonomous:true);
                if (engine.Snapshot().Time!.MarketOrders!.Fills.Any(fill=>fill.VenueId==region.MarketOwner)) break;
            }
            var result=engine.Snapshot();
            var market=result.Time!.MarketOrders!;
            if (!market.Fills.Any(f=>f.VenueId==region.MarketOwner))
                throw new InvalidOperationException($"Local orders={string.Join(",",market.Orders.Values.Where(o=>o.ActorId==buyer.Id||o.ActorId==seller.Id).Select(o=>$"{o.ActorId}/{o.Side}/{o.Phase}"))}; buyer={result.Time.EventDecisions!.Traces.GetValueOrDefault(buyer.Id)?.Detail}; seller={result.Time.EventDecisions.Traces.GetValueOrDefault(seller.Id)?.Detail}");
            var fill=market.Fills.Single(f=>f.VenueId==region.MarketOwner && f.ResourceId=="herb");
            Check(market.Orders[fill.BuyOrderId].ActorId==buyer.Id && market.Orders[fill.SellOrderId].ActorId==seller.Id &&
                fill.Quantity==need && fill.UnitPrice==price && Inventory.Balance(result,seller.Id,"spirit-stone")==need*price,
                "The unattended local fill did not conserve the supplier's payment");
            engine.AdvanceTo(24*3600L,autonomous:true);
            var end=engine.Snapshot();
            var life=end.LifeSystem!;
            Console.WriteLine("D07_LOCAL_RECEIPTS "+string.Join(",",end.PaidServiceReceipts.Where(r=>r.Contract.ClientId==seller.Id ||
                r.Contract.ProviderId==buyer.Id).Select(r=>$"{r.Contract.ClientId}/{r.Contract.ProviderId}/{r.Contract.ServiceId}/{r.Success}")));
            var service=end.PaidServiceReceipts.Single(r=>r.Success && r.Contract.ClientId==seller.Id &&
                r.Contract.ProviderId==buyer.Id && r.Contract.ServiceId=="ointment");
            var ownBatches=life.Receipts.Where(r=>r.ActorId==buyer.Id &&
                !end.PaidServiceReceipts.Any(s=>s.ActionId==r.ActionId)).ToArray();
            long used=ownBatches.Sum(batch=>life.Recipes.Single(r=>r.Id==batch.RecipeId).Inputs["herb"]);
            var finalMarket=end.Time!.MarketOrders!;
            long purchased=finalMarket.Fills.Where(f=>f.ResourceId=="herb" &&
                finalMarket.Orders[f.BuyOrderId].ActorId==buyer.Id).Sum(f=>f.Quantity);
            long soldOintment=finalMarket.Fills.Where(f=>f.ResourceId=="ointment" && finalMarket.Orders[f.SellOrderId].OwnerId==buyer.Id).Sum(f=>f.Quantity);
            long ownOintment=ownBatches.LongCount(b=>b.Output=="ointment");
            Check(used>0 && Inventory.Balance(end,buyer.Id,"herb")==purchased-used &&
                ownOintment>0 && Inventory.Balance(end,buyer.Id,"ointment")==ownOintment-soldOintment,
                $"Purchased materials did not balance with personal production: purchased={purchased} used={used} herb={Inventory.Balance(end,buyer.Id,"herb")} made={ownOintment} sold={soldOintment} remaining={Inventory.Balance(end,buyer.Id,"ointment")}");
            Check(service.Contract.MaterialSource==ServiceMaterialSource.Client && Inventory.Balance(end,seller.Id,"ointment")>0 &&
                end.Ledger.Any(e=>e.ActionId==service.ActionId && e.To==buyer.Id && e.Reason=="PaidServicePayment" &&
                    e.Quantity==service.Contract.Fee),"Local service did not deliver medicine and settle its fee");
        }),
        ("D02 market observation and orders require the actual local town hex",()=>{
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(r=>r.Id=="merchant");
            var w=PlayableDemoScenario.Create("在地訂單",73419,role);
            var region=w.HexMap!.Regional!.Regions[0];
            var venue=w.Time!.MarketOrders!.Settings.Rules.Venues.Single(v=>v.RegionId==region.Id);
            int index=w.Characters.FindIndex(c=>c.Id==w.ControlledCharacterId);
            var customer=w.Characters[index] with {RegionId=region.Id,DemoLocationId=venue.LocationId,HexPosition=region.Town};
            var bid=new ActionIntent("local-bid",customer.Id,venue.Id,"herb",1,0,DecisionSource.Player,ActionKind.PlaceMarketBuy,LimitPrice:1);
            w.Characters[index]=customer with {HexPosition=region.Resource};
            Check(MarketOrders.Observe(w,customer.Id,venue.Id,"herb") is null && ActionValidator.Validate(w,bid) is not null,
                "A town label exposed live offers or enabled remote orders");
            w.Characters[index]=customer;
            var remembered=MarketOrders.Observe(w,customer.Id,venue.Id,"herb");
            Check(remembered is not null && ActionValidator.Validate(w,bid) is null,"The actual market rejected a local customer");
            w.Characters[index]=customer with {HexPosition=region.Resource};
            Check(ReferenceEquals(remembered,MarketOrders.Observe(w,customer.Id,venue.Id,"herb")) &&
                ActionValidator.Validate(w,bid) is not null,"Leaving the venue refreshed quotes or allowed a live order");
            w.Time!.EventDecisions!.Ready.Remove(customer.Id);
            EventDecisions.MarketChanged(w,venue.RegionId,venue.LocationId);
            Check(!w.Time.EventDecisions.Ready.ContainsKey(customer.Id),"A remote quote change woke the absent customer");
            w.Characters[index]=customer;
            EventDecisions.MarketChanged(w,venue.RegionId,venue.LocationId);
            Check(w.Time.EventDecisions.Ready[customer.Id].Reasons.Contains(DecisionTrigger.KnownNotification),
                "Observed local market changes did not wake the present customer");
        }),
        ("D05 overlapping veins decay by hex distance and devices share actual available energy",()=>{
            SpiritVein[] veins = [new(new(0,0),4), new(new(3,-3),5)];
            for (int distance=0; distance<=4; distance++)
                Check(SpiritualEnergy.BaseLevel(new(-distance,distance),veins)==4-distance,"Grade four attenuation failed");
            Check(SpiritualEnergy.BaseLevel(new(1,-1),veins)==3,"Overlapping veins must take the maximum");
            Check(SpiritualEnergy.BaseLevel(new(3,-3),veins)==5,"Vein center lost its grade");
            Check(SpiritualEnergy.BaseLevel(new(int.MinValue,int.MaxValue),veins)==0,"Distant cell received energy");
            var batch=SpiritualEnergy.Settle(6,10,2,3,[4,4]);
            Check(batch.Remaining==3 && batch.Drawn.SequenceEqual(new long[]{4,1}),"Devices exceeded shared reserve");
            Check(SpiritualEnergy.Settle(batch.Remaining,10,long.MaxValue,3,[]).Remaining==10,"Idle recovery exceeded capacity");
            var overflow=SpiritualEnergy.Settle(10,10,long.MaxValue,3,[long.MaxValue,long.MaxValue]);
            Check(overflow.Remaining==3 && overflow.Drawn.SequenceEqual(new long[]{7,0}),"Overflow recovery funded phantom withdrawals");
        }),
        ("R6a same seed content and independent generation streams reproduce world",()=>{
            var a=RegionalWorldScenario.Create(seed:12345);var b=RegionalWorldScenario.Create(seed:12345);var c=RegionalWorldScenario.Create(seed:98765);
            Check(WorldCodec.Digest(a)==WorldCodec.Digest(b),"Same seed changed initial world");
            Check(JsonSerializer.Serialize(a.HexMap!.Tiles)!=JsonSerializer.Serialize(c.HexMap!.Tiles),"Different seed ignored");
            Check(a.HexMap.Regional!.Regions.Count==3&&a.HexMap.Tiles.Count==147,"Confirmed demo dimensions wrong");
            Console.WriteLine("R6A_INITIAL_EVIDENCE "+JsonSerializer.Serialize(new{Content=a.Time!.Content,Topology=a.HexMap.Regional,TileCount=a.HexMap.Tiles.Count,InitialLedgerCount=a.Ledger.Count,InitialRng=a.RandomState,Digest=WorldCodec.Digest(a)}));
        }),
        ("R6a generated settlements resources routes and initial assets are legal",()=>{
            foreach(ulong seed in new ulong[]{0,1,17,12345,98765}){
                var w=RegionalWorldScenario.Create(seed:seed);var map=w.HexMap!;var t=map.Regional!;
                foreach(var region in t.Regions){Check(HexNavigation.Path(map,t.Regions[0].Town,region.Town) is not null&&HexNavigation.Path(map,region.Town,region.Resource) is not null,"Disconnected supply");Check(Inventory.Balance(w,region.ResourceOwner,"herb")>0,"No initial resource supply");}
                WorldIntegrity.Validate(w);
            }
        }),
        ("R6a cross-region travel uses existing per-hex duration AP and coherent arrival",()=>{
            var e=Trip(out var destination,out long cost);var initial=e.Snapshot();int ap=initial.Time!.Budgets.Single(b=>b.ActorId=="player").Remaining;
            Check(ap==initial.Time.Rules.DailyActionPoints-cost,"Wrong upfront travel AP");e.AdvanceTo(cost*DiscreteTime.SecondsPerStep(initial));var w=e.Snapshot();var a=w.Characters.Single(c=>c.Id=="player");
            Check(a.RegionId==destination.Id&&a.DemoLocationId=="town"&&a.HexPosition==destination.Town&&w.Time!.ActionRuntime!.Actions["regional-trip"].Phase==ActionPhase.Completed,"Cross-region arrival mismatch");
            var site=w.HexMap!.Sites.Single(s=>s.Anchor==destination.Town);Check(SceneSites.CanEnter(w,site),"Generated settlement cannot be entered");
            Check(MarketOrders.Observe(w,"player",destination.MarketOwner,"herb") is not null&&MarketOrders.Observe(w,"player","market","herb") is null,"Market knowledge not regional");
            string home=RegionGeometry.PlaceId(w.HexMap,w.HexMap.Regional!.Regions[0].Id,"town");Check(ActionValidator.Validate(w,Travel("return",home)) is null,"Cannot travel back from non-valley region");
        }),
        ("R6a local resource gathering consumes that region finite stock",()=>{
            var e=Trip(out var destination,out long cost);e.AdvanceTo(cost*600);var w=e.Snapshot();
            string target=RegionGeometry.PlaceId(w.HexMap!,destination.Id,"grove");long walk=HexNavigation.Duration(w,w.Characters.Single(a=>a.Id=="player"),target);
            e.Submit(Travel("to-local-resource",target));e.AdvanceTo(e.WorldTimeSeconds!.Value+walk*600);w=e.Snapshot();
            long local=Inventory.Balance(w,destination.ResourceOwner,"herb"),home=Inventory.Balance(w,"grove","herb"),own=Inventory.Balance(w,"player","herb");
            var gather=new ActionIntent("regional-gather","player","grove","herb",1,0,DecisionSource.Player,ActionKind.Gather);
            Check(ActionValidator.Validate(w,gather) is null,"Regional gather rejected: "+ActionValidator.Validate(w,gather));e.Submit(gather);e.AdvanceTo(e.WorldTimeSeconds!.Value+w.Time!.Costs[ActionKind.Gather]*600);
            w=e.Snapshot();Check(Inventory.Balance(w,destination.ResourceOwner,"herb")==local-1&&Inventory.Balance(w,"grove","herb")==home&&Inventory.Balance(w,"player","herb")==own+1,"Gather borrowed home inventory or created stock");
        }),
        ("R6a closing a route interrupts at boundary without refunding prepaid travel AP",()=>{
            var e=Trip(out _,out long cost);var initial=e.Snapshot();var route=initial.HexMap!.Regional!.Routes[0];
            while(e.Snapshot().Characters.Single(a=>a.Id=="player").HexPosition!=route.From)e.Step();
            var w=e.Snapshot();Check(w.HexMap!.Journeys.Single(j=>j.ActorId=="player").Remaining[0]==route.To,"Wrong boundary fixture");
            w.HexMap.Regional!.Routes[0]=route with {Open=false};e=new(w);e.Step();w=e.Snapshot();var a=w.Characters.Single(a=>a.Id=="player");
            Check(a.HexPosition==route.From&&a.RegionId==route.FromRegion&&w.HexMap!.Journeys.All(j=>j.ActorId!="player")&&w.Time!.ActionRuntime!.Actions["regional-trip"].Phase==ActionPhase.Interrupted&&w.Time.Budgets.Single(b=>b.ActorId=="player").Remaining==w.Time.Rules.DailyActionPoints-cost,"Interruption location/refund wrong");
        }),
        ("R6a JSON SQLite persist region routes and partial itinerary with exact continuation",()=>{
            var e=Trip(out _,out long cost);e.Step();var checkpoint=e.Snapshot();
            foreach(string extension in new[]{"json","sqlite"}){
                string path=Path.Combine(Path.GetTempPath(),"r6a-"+Guid.NewGuid()+"."+extension);
                try{var store=WorldStores.ForPath(path);store.Save(path,checkpoint);var restored=store.Load(path);Check(WorldCodec.Digest(restored)==WorldCodec.Digest(checkpoint),"Regional checkpoint changed");
                    var a=new SimulationEngine(WorldCodec.Clone(checkpoint));var b=new SimulationEngine(restored);a.AdvanceTo(cost*600);b.AdvanceTo(cost*600);Check(WorldCodec.Digest(a.Snapshot())==WorldCodec.Digest(b.Snapshot()),"Regional continuation diverged");
                    if(extension=="json"){var node=JsonNode.Parse(File.ReadAllText(path))!;Check(node["SchemaVersion"]!.GetValue<int>()==9,"Missing format guard");node["SchemaVersion"]=8;File.WriteAllText(path,node.ToJsonString());try{store.Load(path);throw new Exception("Old format hid regions");}catch(InvalidDataException){}}
                }finally{if(File.Exists(path))File.Delete(path);}
            }
        }),
        ("R6a bad region position routes and dimensions are rejected",()=>{
            var w=RegionalWorldScenario.Create();var t=w.HexMap!.Regional!;try{RegionalWorldIntegrity.ValidateRules(t.Rules with {Width=0});throw new Exception("Accepted dimensions");}catch(InvalidDataException){}
            w.Characters=w.Characters.Select(a=>a.Id=="player"?a with {RegionId=t.Regions[1].Id}:a).ToList();try{WorldIntegrity.Validate(w);throw new Exception("Accepted wrong region");}catch(InvalidDataException){}
            w=RegionalWorldScenario.Create();t=w.HexMap!.Regional!;t.Routes[0]=t.Routes[0] with {To=t.Regions[1].Town};try{WorldIntegrity.Validate(w);throw new Exception("Accepted invalid route");}catch(InvalidDataException){}
        }),
        ("R6a regional order venues never match across region boundaries",()=>{
            var w=RegionalWorldScenario.Create();string seller="npc:03";var home=w.HexMap!.Regional!.Regions[0];
            w.Characters=w.Characters.Select(a=>a.Id==seller?a with {DemoLocationId="town",HexPosition=home.Town}:a).ToList();
            w.Ledger.Add(new(w.NextSequence++,0,"r6a-fixture-herb","$genesis",seller,"herb",1,"Genesis"));
            var e=new SimulationEngine(w);e.Submit(new("home-offer",seller,"market","herb",1,0,DecisionSource.Npc,ActionKind.PlaceMarketSell,LimitPrice:1));e.AdvanceTo(600);
            var region=w.HexMap.Regional.Regions[1];string target=RegionGeometry.PlaceId(w.HexMap,region.Id,"town");long cost=HexNavigation.Duration(e.Snapshot(),e.Snapshot().Characters.Single(a=>a.Id=="player"),target);
            e.Submit(Travel("regional-market-trip",target));e.AdvanceTo(600+cost*600);
            var bid=new ActionIntent("local-bid","player",region.MarketOwner,"herb",1,0,DecisionSource.Player,ActionKind.PlaceMarketBuy,LimitPrice:2);
            Check(ActionValidator.Validate(e.Snapshot(),bid) is null,"Regional market order rejected");e.Submit(bid);e.AdvanceTo(e.WorldTimeSeconds!.Value+600);w=e.Snapshot();
            Check(w.Time!.MarketOrders!.Fills.Count==0&&w.Time.MarketOrders.Orders["local-bid"].Phase==MarketOrderPhase.Open&&w.Time.MarketOrders.Orders["home-offer"].Phase==MarketOrderPhase.Open,"Cross-region fill leaked inventory");
        }),
        ("R6a new game preserves seed and generation mode without carrying itinerary",()=>{
            var e=Trip(out _,out _);e.Step();var w=NewGameFactory.CreateLike(e.Snapshot(),"新旅人");
            Check(w.HexMap!.Regional!.Seed==e.Snapshot().HexMap!.Regional!.Seed&&w.HexMap.Journeys.Count==0&&w.Clock.Tick==0&&w.Time!.Charges.Count==0,"New game lost seed or copied work");WorldIntegrity.Validate(w);
        })
    };
}
