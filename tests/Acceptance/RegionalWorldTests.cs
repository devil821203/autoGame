using Cultivation.Domain;
using Cultivation.Simulation;
using Cultivation.Persistence;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class RegionalWorldTests
{
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    private static ActionIntent Travel(string id,string target)=>new(id,"player",target,"travel",1,0,DecisionSource.Player,ActionKind.Travel);
    private static void ConstructionDelivery()
    {
        var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(r=>r.Id=="sect-leader");
        var w=PlayableDemoScenario.Create("施工物流",73419,role);
        var map=w.HexMap!;
        var sect=map.Sites.Single(s=>s.OrganizationId=="sect");
        var shop=w.Settlements.Single(s=>s.Id=="settlement:qingyun");
        var shopAnchor=map.Sites.Single(s=>s.Id==shop.SiteId).Anchor;
        var actorIndex=w.Characters.FindIndex(c=>c.Id=="npc:07");
        var actor=w.Characters[actorIndex] with {HexPosition=shopAnchor,RegionId=RegionGeometry.At(map,shopAnchor)!.Id,
            DemoLocationId=RegionGeometry.LocalPlace(map,shopAnchor)};
        w.Characters[actorIndex]=actor;
        var shopBuilding=shop.Buildings.First(b=>b.Kind==SettlementBuildingKind.Shop);
        shop.Buildings[shop.Buildings.IndexOf(shopBuilding)]=shopBuilding with {EmployeeCount=1};
        w.Ledger.Add(new(w.NextSequence++,0,"fixture-shop-stock","$genesis",shop.OrganizationId,"wood",
            SettlementDailyEconomy.Reserved(w,shop,"wood")+2,"Genesis"));
        w.Ledger.Add(new(w.NextSequence++,0,"fixture-mineral-donor","$genesis","demo:dungeon:den","mineral",1,"Genesis"));
        var layout=map.LocalSites!.Single(s=>s.SiteId==sect.Id);
        var planner=new LocalConstruction(w,layout);
        var tile=map.Tiles.First(t=>t.LocalOrganizationId=="sect" && HexNavigation.Passable(t) && !map.Buildings.Any(b=>b.Coord==t.Coord));
        var blueprint=(from cell in layout.Walkable from entry in layout.Walkable
            select new LocalBlueprint("quarry-supply-order","sect-quarry",tile.Coord,entry,[cell])).First(b=>planner.Preview(w,b) is null);
        var engine=new SimulationEngine(w);
        Check(engine.PublishConstructionOffer(sect.Id,w.ControlledCharacterId,new(blueprint,1000)),"Quarry order failed");
        var start=engine.Snapshot();
        var mission=start.Missions.Single(m=>m.ResourceId=="wood" && m.Id.StartsWith("construction-supply:"));
        var limited=WorldCodec.Clone(start);
        var definition=map.BuildingDefinitions.Single(d=>d.Id==blueprint.DefinitionId);
        long protectedMoney=definition.Cost+(long)HexBuildingActions.QuotedWage(limited,definition);
        long extra=Inventory.Balance(limited,"sect","spirit-stone")-protectedMoney;
        limited.Ledger.Add(new(limited.NextSequence++,0,"fixture-budget-limit","sect","consumed","spirit-stone",extra,"FixtureTransfer"));
        SectDuties.Advance(limited,review:false);
        Check(Inventory.Balance(limited,"sect","spirit-stone")==protectedMoney,"Recurring missions spent the published construction budget");
        string reservedDigest=WorldCodec.Digest(start);
        SectDuties.RequestConstructionMaterials(start,"sect");
        Check(WorldCodec.Digest(start)==reservedDigest,"A repeated supply check reserved funds twice");
        long initialMoney=Inventory.Balance(start,actor.Id,"spirit-stone");
        Run(Choose(ActionKind.SettlementBuy));
        Check(Inventory.Balance(engine.Snapshot(),actor.Id,"wood")==2,"Purchase did not deliver the wood");
        var accept=Candidate(ActionKind.AcceptMission);
        Check(ActionValidator.Validate(engine.Snapshot(),accept) is not null,"Remote carrier could accept at the wrong site");
        Run(Choose(ActionKind.Travel));
        Run(Choose(ActionKind.AcceptMission));
        Run(Choose(ActionKind.DeliverMission));
        var end=engine.Snapshot();
        Check(end.Missions.Single(m=>m.Id==mission.Id).Status==MissionStatus.Completed &&
            Inventory.Balance(end,"$mission:"+mission.Id,"spirit-stone")==0 && Inventory.Balance(end,actor.Id,"wood")==0 &&
            Inventory.Balance(end,"sect","wood")==2 && Inventory.Balance(end,actor.Id,"spirit-stone")==
                initialMoney+2*(mission.UnitPrice-w.SettlementRules!.Prices.Single(p=>p.Item=="wood").Sell),
            "Transport did not conserve goods, escrow or carrier profit");
        long carrierPaid=Inventory.Balance(end,actor.Id,"spirit-stone");
        Check(!engine.WithdrawConstructionOffer(sect.Id,actor.Id,blueprint.Id) &&
            engine.WithdrawConstructionOffer(sect.Id,w.ControlledCharacterId,blueprint.Id) &&
            !engine.WithdrawConstructionOffer(sect.Id,w.ControlledCharacterId,blueprint.Id),"Invalid withdrawal authorization or replay");
        var refunded=engine.Snapshot();
        Check(Inventory.Balance(refunded,actor.Id,"spirit-stone")==carrierPaid && Inventory.Balance(refunded,"sect","wood")==2 &&
            Inventory.Balance(refunded,"sect","spirit-stone")==Inventory.Balance(w,"sect","spirit-stone")-mission.ReservedBudget &&
            refunded.Missions.Single(m=>m.Id==mission.Id).Status==MissionStatus.Completed,"Withdrawal reclaimed completed work or an already paid delivery");
        var supplied=WorldCodec.Clone(end);
        supplied.Ledger.Add(new(supplied.NextSequence++,supplied.Clock.Tick,"fixture-supplied-mineral","demo:dungeon:den","sect","mineral",1,"FixtureTransfer"));
        var builder=supplied.Characters.Single(c=>c.Id==actor.Id);
        var away=WorldCodec.Clone(supplied);
        int awayIndex=away.Characters.FindIndex(c=>c.Id==actor.Id);
        var remote=away.Characters[awayIndex] with {HexPosition=shopAnchor,DemoLocationId=RegionGeometry.LocalPlace(map,shopAnchor)};
        away.Characters[awayIndex]=remote;
        var returnTrip=LocalConstruction.ChooseScheduledWork(away,remote);
        Check(returnTrip is {Kind:ActionKind.Travel} && returnTrip.TargetId==sect.Anchor.ToString() &&
            returnTrip.Id!=blueprint.Id && planner.ValidateProposal(away,blueprint,actor.Id,DecisionSource.Npc,out _) is not null,
            "Remote member could not plan a return or could start work remotely");
        var enRoute=new SimulationEngine(away);
        enRoute.Submit(returnTrip!);
        long arrival=enRoute.WorldTimeSeconds!.Value+HexNavigation.Duration(away,remote,returnTrip!.TargetId)*DiscreteTime.SecondsPerStep(away);
        enRoute.AdvanceTo(enRoute.WorldTimeSeconds.Value);
        var withdrawnTrip=new SimulationEngine(enRoute.Snapshot());
        Check(withdrawnTrip.WithdrawConstructionOffer(sect.Id,w.ControlledCharacterId,blueprint.Id),"Cannot withdraw while a worker travels");
        withdrawnTrip.AdvanceTo(arrival);
        var arrivedAfterWithdrawal=withdrawnTrip.Snapshot();
        Check(SceneSites.IsAt(arrivedAfterWithdrawal.HexMap!,arrivedAfterWithdrawal.Characters[awayIndex],sect.Anchor) &&
            LocalConstruction.ChooseScheduledWork(arrivedAfterWithdrawal,arrivedAfterWithdrawal.Characters[awayIndex]) is null &&
            !arrivedAfterWithdrawal.HexMap!.Buildings.Any(b=>b.IntentId==blueprint.Id),
            "Arrival restarted the withdrawn construction order");
        enRoute.AdvanceTo(arrival);
        var returned=enRoute.Snapshot();
        Check(LocalConstruction.ChooseScheduledWork(returned,returned.Characters[awayIndex])?.Id==blueprint.Id,
            "Arrival consumed the work order or prevented on-site evaluation");
        Console.WriteLine($"D07_CONSTRUCTION_RETURN actor={actor.Id} arrival={arrival} withdrawn_rechecked=true");
        var construction=LocalConstruction.ChooseScheduledWork(supplied,builder);
        Check(construction?.Id==blueprint.Id,$"On-site member {builder.Position} at {builder.HexPosition}, balances {Inventory.Balance(supplied,"sect","spirit-stone")}/{Inventory.Balance(supplied,"sect","wood")}/{Inventory.Balance(supplied,"sect","mineral")}, periods {WorldPeriodEvents.Enabled(supplied)}, busy {supplied.Scheduled.Any(t=>t.Intent.ActorId==builder.Id)}: {planner.ValidateProposal(supplied,blueprint,builder.Id,DecisionSource.Npc,out _)}");
        var builderEngine=new SimulationEngine(supplied);
        builderEngine.Submit(construction!);
        builderEngine.AdvanceTo(builderEngine.WorldTimeSeconds!.Value);
        var building=builderEngine.Snapshot();
        var wage=building.Time!.ActionRuntime!.Reservations[blueprint.Id+":construction-wage"];
        var task=building.Scheduled.Single(t=>t.Intent.Id==blueprint.Id);
        long due=task.DueAtSeconds ?? task.DueTick*DiscreteTime.SecondsPerStep(building);
        Check(task.DueTick-building.Clock.Tick==map.BuildingDefinitions.Single(d=>d.Id==blueprint.DefinitionId).Ticks,
            "Construction duration diverged from the quarry definition");
        var cancelledEngine=new SimulationEngine(building);
        var cancel=new LocalConstruction(building,building.HexMap!.LocalSites!.Single(s=>s.SiteId==sect.Id))
            .RequestCancellation(building,blueprint.Id,"cancel-paid-builder",w.ControlledCharacterId,DecisionSource.Player);
        cancelledEngine.Submit(cancel);
        cancelledEngine.AdvanceTo(cancelledEngine.WorldTimeSeconds!.Value+TimeActions.Cost(building,cancel)*DiscreteTime.SecondsPerStep(building));
        var cancelled=cancelledEngine.Snapshot();
        Check(cancelled.Ledger.Count(e=>e.ActionId==blueprint.Id && e.To=="sect" && e.Reason=="ConstructionWageRefund" && e.Quantity==wage.Amount)==1 &&
            !cancelled.Ledger.Any(e=>e.ActionId==blueprint.Id && e.Reason=="ConstructionWagePaid"),"Cancelled builder received a completion wage");
        builderEngine=new SimulationEngine(WorldCodec.Clone(building));
        builderEngine.AdvanceTo(due);
        var finished=builderEngine.Snapshot();
        Check(finished.HexMap!.Buildings.Any(b=>b.IntentId==blueprint.Id && b.Status==BuildingStatus.Complete) &&
            finished.Ledger.Count(e=>e.ActionId==blueprint.Id && e.To==actor.Id && e.Reason=="ConstructionWagePaid" && e.Quantity==wage.Amount)==1 &&
            Inventory.Balance(finished,"$escrow:"+blueprint.Id,"spirit-stone")==0,"Member wage or completion lost across restore");
        Console.WriteLine($"D06_MEMBER_CONSTRUCTION worker={actor.Id} wage={wage.Amount} duration={task.DueTick-building.Clock.Tick}");
        var autonomousBuild=new SimulationEngine(supplied);
        long buildLimit=autonomousBuild.WorldTimeSeconds!.Value+supplied.Time!.Rules.TicksPerDay*DiscreteTime.SecondsPerStep(supplied);
        for(int cycle=0;cycle<128 && autonomousBuild.WorldTimeSeconds<buildLimit;cycle++)
        {
            var result=autonomousBuild.AdvanceTo(buildLimit,autonomous:true);
            if(result.Reason==AdvanceStopReason.PlayerBattle) break;
        }
        var autoBuild=autonomousBuild.Snapshot();
        var directPayment=autoBuild.Ledger.SingleOrDefault(e=>e.ActionId==blueprint.Id && e.Reason=="ConstructionWagePaid");
        Check(directPayment is not null && directPayment.To!=w.ControlledCharacterId &&
            autoBuild.HexMap!.Buildings.Any(b=>b.IntentId==blueprint.Id && b.Status==BuildingStatus.Complete),
            "Unattended sect members did not complete the supplied order");
        Console.WriteLine($"D06_UNATTENDED_BUILD worker={directPayment!.To} paid={directPayment.Quantity} tick={directPayment.Tick}");
        var integrated=WorldCodec.Clone(start);
        var secondCarrier=integrated.Characters.First(c=>c.Id!=actor.Id && c.Id!=w.ControlledCharacterId &&
            c.OrganizationId=="sect" && c.Position==OrganizationPosition.Member && c.HexPosition==sect.Anchor);
        integrated.Ledger.Add(new(integrated.NextSequence++,0,"fixture-second-carrier","demo:dungeon:den",secondCarrier.Id,"mineral",1,"FixtureTransfer"));
        var unattended=new SimulationEngine(integrated);
        long halfDay=DiscreteTime.SecondsPerStep(start)*start.Time!.Rules.TicksPerDay/2;
        long horizon=Math.Min(MissionExpiryEvents.Due(start,mission),halfDay*4);
        for(int i=0;i<128 && unattended.WorldTimeSeconds<horizon;i++)
        {
            var advance=unattended.AdvanceTo(Math.Min(horizon,unattended.WorldTimeSeconds!.Value+halfDay),autonomous:true);
            if(unattended.Snapshot().HexMap!.Buildings.Any(b=>b.IntentId==blueprint.Id && b.Status==BuildingStatus.Complete)) break;
            if(advance.Reason==AdvanceStopReason.PlayerBattle) break;
        }
        var auto=unattended.Snapshot();
        Check(auto.Deliveries.Any(d=>d.MissionId==mission.Id && d.ActorId==actor.Id && d.Quantity==2),
            $"Unattended delivery absent at {unattended.WorldTimeSeconds}/{horizon}: {string.Join(",",auto.Events.Where(e=>e.ActionId.Contains(actor.Id)).TakeLast(10).Select(e=>e.Kind+":"+e.Detail))}");
        Console.WriteLine($"D06_UNATTENDED_DELIVERY actor={actor.Id} quantity=2 paid={mission.UnitPrice*2} at={auto.Deliveries.Single(d=>d.MissionId==mission.Id && d.ActorId==actor.Id).Tick}");
        Check(auto.HexMap!.Buildings.Any(b=>b.IntentId==blueprint.Id && b.Status==BuildingStatus.Complete) &&
            auto.Ledger.Any(e=>e.ActionId==blueprint.Id && e.Reason=="ConstructionWagePaid"),"Unattended procurement and construction did not finish in the same world");
        ActionIntent Choose(ActionKind expected)
        {
            var observed=engine.Snapshot();
            AutonomousDecisions.Queue(observed,new Cultivation.AI.UtilityPlanner(),requestedActors:[actor.Id]);
            var selected=observed.Pending.LastOrDefault(p=>p.Intent.ActorId==actor.Id)?.Intent;
            Check(selected?.Kind==expected,$"Carrier selected {selected?.Kind}/{selected?.TargetId} instead of {expected}");
            return selected!;
        }
        ActionIntent Candidate(ActionKind kind)
        {
            var state=engine.Snapshot();
            var carrier=state.Characters.Single(c=>c.Id==actor.Id);
            return SectDuties.ConstructionDeliveries(state,carrier,DecisionSource.Npc)
                .SingleOrDefault(c=>c.Intent.Kind==kind && c.Intent.ResourceId=="wood")?.Intent ??
                throw new Exception($"Missing {kind}, carrier={carrier.RegionId}/{carrier.OrganizationId}, mission={mission.RegionId}/{mission.MembersOnly}, stock={Inventory.Balance(state,shop.OrganizationId,"wood")}, cash={Inventory.Balance(state,actor.Id,"spirit-stone")}");
        }
        void Run(ActionIntent intent)
        {
            var state=engine.Snapshot();
            Check(ActionValidator.Validate(state,intent) is null,$"{intent.Kind}: {ActionValidator.Validate(state,intent)}");
            engine.Submit(intent);
            long ticks=intent.Kind==ActionKind.Travel ? HexNavigation.Duration(state,state.Characters.Single(c=>c.Id==actor.Id),"sect") :
                state.Time!.Costs.GetValueOrDefault(intent.Kind,1);
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value+Math.Max(1,ticks)*DiscreteTime.SecondsPerStep(state));
        }
    }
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
                var fill = market.Fills.FirstOrDefault(f=>f.VenueId==region.MarketOwner && f.ResourceId=="ointment" &&
                    market.Orders[f.BuyOrderId].OwnerId==doctor.Id && market.Orders[f.SellOrderId].OwnerId==pharmacist.Id &&
                    f.UnitPrice==price && f.Quantity==1);
                if (fill is null) continue;
                var commercial = snapshot.HexMap!.DemoRegionalReputation!.Awards.Where(award => award.SourceId == fill.Id).ToArray();
                Check(commercial.Length == 2 && commercial.All(award => award.RegionId == region.Id &&
                        award.Kind == RegionalReputationKind.Commercial) &&
                    commercial.Select(award => award.OwnerId).ToHashSet(StringComparer.Ordinal).SetEquals([doctor.Id, pharmacist.Id]),
                    "An actual regional fill did not credit just its local trading parties");
                return;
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
            long need=w.LifeSystem!.Recipes.Where(r=>r.Skill==LifeSkillKind.Pharmacy && LifeActions.MeetsRecipeSkill(w,buyer,r))
                .Max(r=>r.Inputs.GetValueOrDefault("herb"));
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
        ("D06 carrier buys real wood, travels to the sect and receives the construction escrow payment",ConstructionDelivery),
        ("D03 households migrate to a reachable paid job and transfer their own funds once",()=>{
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)[0];
            var world=PlayableDemoScenario.Create("migration",73419,role);
            var target=world.Settlements.First(s=>s.Buildings.Sum(b=>b.EmployeeCount)==15);
            var shop=target.Buildings.Single(b=>b.Kind==SettlementBuildingKind.Shop);
            target.Buildings[target.Buildings.IndexOf(shop)]=shop with {EmployeeCount=4};
            var local=world.Settlements.First(s=>s!=target && s.Buildings.Any(b=>b.Kind==SettlementBuildingKind.Shop && b.EmployeeCount>0));
            var localShop=local.Buildings.Single(b=>b.Kind==SettlementBuildingKind.Shop);
            local.Buildings[local.Buildings.IndexOf(localShop)]=localShop with {EmployeeCount=localShop.EmployeeCount-1};
            target.WorkingPopulation-=2;
            target.ResidentsByAge![35]-=2;
            target.ResidentsByAge[70]+=2;
            foreach(var town in world.Settlements)
                world.Ledger.Add(new(world.NextSequence++,0,"household-test:"+town.Id,"$genesis",town.ResidentsAccountId,"spirit-stone",10000,"Genesis"));
            long month=(long)world.SettlementDailyEconomy!.Income!.DaysPerPeriod*world.Time!.Rules.TicksPerDay*DiscreteTime.SecondsPerStep(world);
            var engine=new SimulationEngine(world);
            engine.AdvanceTo(month);
            var result=engine.Snapshot();
            Check(result.Settlements.Single(s=>s.Id==local.Id).Buildings.Single(b=>b.Id==localShop.Id).EmployeeCount==localShop.EmployeeCount,
                "Available local worker did not take the funded vacancy");
            var move=result.SettlementMigrations!.Single(m=>m.Destination==target.Id);
            var origin=result.Settlements.Single(s=>s.Id==move.Origin);
            var destination=result.Settlements.Single(s=>s.Id==move.Destination);
            Check(move.HouseholdMoney>0 && result.Ledger.Count(e=>e.Reason=="HouseholdMigration" &&
                e.From==origin.ResidentsAccountId && e.To==destination.ResidentsAccountId && e.Quantity==move.HouseholdMoney)==1 &&
                destination.Buildings.Single(b=>b.Id==shop.Id).EmployeeCount==5,"Migrant job or household transfer missing");
            WorldIntegrity.Validate(result);
            engine.AdvanceTo(month+world.Time.Rules.TicksPerDay*DiscreteTime.SecondsPerStep(world));
            var tomorrow=engine.Snapshot();
            Check(tomorrow.SettlementDays.Any(d=>d.SettlementId==target.Id && d.BuildingId==shop.Id && d.Employees==5 &&
                d.Tick==tomorrow.Clock.Tick),"Migrant missing from next payroll");
            WorldIntegrity.Validate(tomorrow);
            string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".sqlite");
            try
            {
                var store=new SqliteWorldStore();
                store.Save(path,result);
                var restored=new SimulationEngine(store.Load(path));
                restored.AdvanceTo(month+world.Time.Rules.TicksPerDay*DiscreteTime.SecondsPerStep(world));
                Check(WorldCodec.Digest(tomorrow)==WorldCodec.Digest(restored.Snapshot()),"Migrant paid or moved twice after restore");
            }
            finally {if(File.Exists(path)) File.Delete(path);}
        }),
        ("D03 yearly age cohorts conserve births, retirements, natural deaths and assigned workers",()=>{
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)[0];
            var world=PlayableDemoScenario.Create("age-test",73419,role);
            var ages=world.SettlementDailyEconomy!.Ages!;

            foreach(var settlement in world.Settlements)
            {
                Check(settlement.ResidentsByAge!.Values.Sum()==settlement.Population &&
                    settlement.WorkingPopulation==16,"Starting age totals incorrect");
                settlement.ResidentsByAge=new() { [ages.WorkingAge-1]=2,[ages.RetirementAge-1]=16,[ages.MaximumAge-1]=2 };
            }
            long year=4L*world.Time!.Rules.DaysPerSeason*world.Time.Rules.TicksPerDay*DiscreteTime.SecondsPerStep(world);
            var engine=new SimulationEngine(world);
            engine.AdvanceTo(year-1);
            var checkpoint=engine.Snapshot();
            engine.AdvanceTo(year);
            var result=engine.Snapshot();
            foreach(var settlement in result.Settlements)
            {
                var growth=result.SettlementPopulationGrowth.Single(r=>r.SettlementId==settlement.Id && r.Tick==result.Clock.Tick);
                Check(growth.NaturalDeaths==2 && growth.PopulationAfter==growth.PopulationBefore+growth.AddedPopulation-2 &&
                    settlement.WorkingPopulation==2 && settlement.ResidentsByAge![ages.RetirementAge]==16 &&
                    settlement.Buildings.Sum(b=>b.EmployeeCount)<=2,"Annual population or employment mismatch");
            }
            WorldIntegrity.Validate(result);
            var resumed=new SimulationEngine(checkpoint);
            resumed.AdvanceTo(year);
            Check(WorldCodec.Digest(resumed.Snapshot())==WorldCodec.Digest(result),"Annual age settlement diverged");
        }),
        ("D03 monthly population income survives SQLite replay and rejects corrupted payments",()=>{
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)[0];
            var world=PlayableDemoScenario.Create("monthly",73419,role);
            var rules=world.SettlementDailyEconomy!.Income!;
            long month=(long)world.Time!.Rules.TicksPerDay*DiscreteTime.SecondsPerStep(world)*rules.DaysPerPeriod;
            var engine=new SimulationEngine(world);
            engine.AdvanceTo(month-1);
            var before=engine.Snapshot();
            Check(before.Ledger.All(e=>e.From!="$population-income"),"Early population income");
            string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".sqlite");
            try
            {
                var store=new SqliteWorldStore();
                store.Save(path,before);
                var restored=new SimulationEngine(store.Load(path));
                restored.AdvanceTo(month);
                engine.AdvanceTo(month);
                var after=engine.Snapshot();
                Check(after.Settlements.All(s=>s.PopulationIncome!.Count==1 &&
                    after.Ledger.Where(e=>e.ActionId==$"population-income:{s.Id}:1").Sum(e=>e.Quantity)==
                    (long)s.PopulationIncome[0].Population*rules.MoneyPerResident),"Incorrect monthly income");
                var money=Cultivation.Headless.DemoResourceAudit.ResourceReport(after).Single(r=>r.Item=="spirit-stone");
                long populationOutput=after.Settlements.Sum(s=>(long)s.PopulationIncome![0].Population*rules.MoneyPerResident);
                Check(money.Sources["$population-income"]==populationOutput && money.Circulating==money.Available+money.Reserved,
                    "Resource report did not reconcile monthly issuance");
                Check(WorldCodec.Digest(after)==WorldCodec.Digest(restored.Snapshot()),"Month boundary restore diverged");
                File.Delete(path);
                store.Save(path,after);
                restored=new SimulationEngine(store.Load(path));
                restored.AdvanceTo(month);
                Check(WorldCodec.Digest(after)==WorldCodec.Digest(restored.Snapshot()),"Month paid twice");
                int index=after.Ledger.FindIndex(e=>e.From=="$population-income");
                after.Ledger[index]=after.Ledger[index] with {Quantity=after.Ledger[index].Quantity+1};
                try { WorldIntegrity.Validate(after); throw new Exception("Corrupt monthly payment accepted"); }
                catch(InvalidDataException) {}
                world.SettlementDailyEconomy=world.SettlementDailyEconomy with {Income=null,Ages=null};
                world.SettlementMigrations=null;
                world.DemoVillageRecruitment=null;
                world.MemberRecruitmentRules=null;
                world.OrganizationLaborRules=null;
                world.SettlementTaxRules=null;
                foreach(var settlement in world.Settlements)
                {
                    settlement.PopulationIncome=null;
                    settlement.ResidentsByAge=null;
                }
                File.Delete(path);
                store.Save(path,world);
                var legacy=new SimulationEngine(store.Load(path));
                legacy.AdvanceTo(month);
                Check(legacy.Snapshot().Ledger.All(e=>e.From!="$population-income"),"Legacy snapshot started issuing income");
            }
            finally {if(File.Exists(path))File.Delete(path);}
        }),
        ("D03 regional settlements pay finite wages and produce from assigned labor across SQLite restore",()=>{
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)[0];
            var world=PlayableDemoScenario.Create("村務",73419,role);
            Check(world.HexMap!.Regional!.Regions.All(r=>world.Settlements.Any(s=>world.Organizations.Single(o=>o.Id==s.OrganizationId).RegionId==r.Id)),
                "Region without a functioning settlement");
            var engine=new SimulationEngine(world);
            long day=world.Time!.Rules.TicksPerDay*DiscreteTime.SecondsPerStep(world);
            engine.AdvanceTo(day);
            var result=engine.Snapshot();
            foreach(var settlement in result.Settlements)
            {
                var receipts=result.SettlementDays.Where(d=>d.SettlementId==settlement.Id).ToArray();
                long payroll=receipts.Sum(d=>d.Wages);
                var purchases=result.SettlementConsumption.Where(c=>c.SettlementId==settlement.Id).ToArray();
                long spent=purchases.Sum(c=>c.Income);
                Check(receipts.Sum(d=>d.WorkerHours)==receipts.Sum(d=>d.Employees)*world.SettlementDailyEconomy!.Ages!.HoursPerShift &&
                    receipts.Sum(d=>d.WorkerHours)<=settlement.WorkingPopulation*world.SettlementDailyEconomy.Ages.HoursPerShift &&
                    payroll>0 && receipts.All(d=>d.Employees>0 && (d.BuildingId=="shop" ? d.Output is null && d.Quantity==0 : d.Quantity>0)) &&
                    purchases.Length==2 && spent>0 && spent<=payroll &&
                    Inventory.Balance(result,settlement.ResidentsAccountId,"spirit-stone")==payroll-spent &&
                    Inventory.Balance(result,settlement.OrganizationId,"spirit-stone")==world.SettlementRules!.InitialStones-payroll+spent &&
                    result.SettlementPopulationGrowth.Any(g=>g.SettlementId==settlement.Id && g.Tick==result.Clock.Tick),
                    "Village production or funded payroll failed");
            }
            var corrupt=WorldCodec.Clone(result);
            corrupt.SettlementDays[0]=corrupt.SettlementDays[0] with {WorkerHours=corrupt.SettlementDays[0].WorkerHours+1};
            try {WorldIntegrity.Validate(corrupt);throw new Exception("Excess paid hours accepted");} catch(InvalidDataException) {}
            corrupt=WorldCodec.Clone(result);
            corrupt.SettlementPopulationGrowth[0]=corrupt.SettlementPopulationGrowth[0] with {WorkingPopulationBefore=0};
            try {WorldIntegrity.Validate(corrupt);throw new Exception("Daily payroll exceeded available workers");} catch(InvalidDataException) {}
            Check(result.Ledger.All(e=>e.From!="$settlement-residents"),"Resident consumption minted money");
            var market=result.Settlements.First(s=>result.Organizations.Single(o=>o.Id==s.OrganizationId).RegionId!="valley");
            var anchor=result.HexMap!.Sites.Single(s=>s.Id==market.SiteId).Anchor;
            var region=RegionGeometry.At(result.HexMap,anchor)!;
            int index=result.Characters.FindIndex(a=>a.Id==result.ControlledCharacterId);
            var buy=new ActionIntent("settlement-remote-buy",result.ControlledCharacterId,market.Id,"food",1,0,
                DecisionSource.Player,ActionKind.SettlementBuy);
            Check(ActionValidator.Validate(result,buy) is not null,"Buyer traded before arriving");
            result.Characters[index]=result.Characters[index] with {RegionId=region.Id,HexPosition=anchor,DemoLocationId="town"};
            var purchase=new SimulationEngine(result);
            purchase.ExecutePlayerActivity(buy);
            Check(purchase.Snapshot().Ledger.Any(e=>e.ActionId==buy.Id && e.From==market.OrganizationId &&
                e.To==result.ControlledCharacterId && e.ResourceId=="food" && e.Quantity==1),"No local shop sale outside valley");
            string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".sqlite");
            try {var store=new SqliteWorldStore();store.Save(path,result);var next=new SimulationEngine(store.Load(path));
                next.AdvanceTo(day);Check(next.Snapshot().SettlementDays.SequenceEqual(result.SettlementDays),"Day replay paid twice");
            } finally {if(File.Exists(path))File.Delete(path);}
        }),
        ("D03 playable worlds never schedule or fund the unlimited test buyer",()=>{
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)[0];
            var demo=PlayableDemoScenario.Create("經濟驗收",73419,role);
            Check(demo.TestProcurement is null && !demo.Time!.DiscreteEvents!.Pending.Any(e=>
                e.Kind is SimulationEventKind.ProcurementPurchase or SimulationEventKind.ProcurementReview),"Test buyer scheduled in Demo");
            var engine=new SimulationEngine(demo);
            engine.AdvanceTo(DiscreteTime.SecondsPerStep(demo),autonomous:true);
            Check(!engine.Snapshot().Ledger.Any(e=>e.From=="$test-procurement"),"Test funding entered playable economy");
            Check(RegionalWorldScenario.Create().TestProcurement is not null,"Historical regional fixture changed");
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
        ("D08 playable exploration uses finite den herbs and never creates replacement monsters",()=>{
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)[0];
            var initial=PlayableDemoScenario.Create("巢穴資源",73419,role);
            var den=initial.HexMap!.NodeHistory!.Single(n=>n.Kind==HexWorldNodeKind.MonsterDen);
            int player=initial.Characters.FindIndex(a=>a.Id==initial.ControlledCharacterId);
            initial.Characters[player]=initial.Characters[player] with {HexPosition=den.Anchor,DemoLocationId="dungeon"};
            ActionIntent Explore(string id)=>new(id,initial.ControlledCharacterId,"dungeon","combat",1,0,DecisionSource.Player,ActionKind.ExploreDungeon);
            void Resolve(SimulationEngine engine,ActionIntent intent)
            {
                var result=engine.ExecutePlayerActivity(intent);
                Check(result.Accepted,"Exploration rejected: "+result.Reason);
            }
            foreach(bool exhausted in new[]{false,true})
            {
                var world=WorldCodec.Clone(initial);
                world.Dungeon=world.Dungeon! with {EncounterChance=0,HerbSuccessChance=1};
                long stock=Inventory.Balance(world,den.Id,"herb");
                if(exhausted)world.Ledger.Add(new(world.NextSequence++,0,"previous-forage",den.Id,"player","herb",stock,"DungeonForaged"));
                long before=Inventory.Balance(world,"player","herb");
                var engine=new SimulationEngine(world);
                var intent=Explore("forage");
                Resolve(engine,intent);
                var after=engine.Snapshot();
                Check(after.Events.Any(e=>e.ActionId==intent.Id && e.Kind==(exhausted?"DungeonGatherFailed":"DungeonGathered")) &&
                    Inventory.Balance(after,"player","herb")==before+(exhausted?0:1) &&
                    Inventory.Balance(after,den.Id,"herb")==(exhausted?0:stock-1),"Dungeon foraging minted or lost assets");
            }
            initial.Dungeon=initial.Dungeon! with {EncounterChance=1};
            var encounter=new SimulationEngine(initial);
            Resolve(encounter,Explore("explore-occupied"));
            var battle=encounter.Snapshot();
            Check(battle.BoardBattle?.Phase==BoardBattlePhase.Active && battle.HexMap!.Ecology!.ActiveCombat.ContainsKey("explore-occupied") &&
                battle.Characters.Count==initial.Characters.Count,"Exploration spawned an unbound defender");
            var empty=WorldCodec.Clone(initial);
            var pop=empty.HexMap!.Ecology!.Populations.Single();
            empty.HexMap.Ecology=new HexEcology([pop with {Count=0}],[]).Snapshot();
            encounter=new(empty);Resolve(encounter,Explore("explore-empty"));
            var quiet=encounter.Snapshot();
            Check(quiet.Events.Any(e=>e.Kind=="DungeonQuiet" && e.ActionId=="explore-empty") &&
                quiet.BoardBattle is null && quiet.Characters.Count==empty.Characters.Count,"Exhausted population was replaced");
        }),
        ("D08 playable new game reaches its monster den and settles a saved battle against its finite population",()=>{
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(r=>r.Id=="wanderer");
            var world=PlayableDemoScenario.Create("秘境驗收",73419,role);
            var map=world.HexMap!;
            var den=map.NodeHistory!.Single(n=>n.Kind==HexWorldNodeKind.MonsterDen);
            var wolf=world.Characters.Single(a=>a.MonsterKind==MonsterKind.Wolf);
            Check(wolf.HexPosition==den.Anchor && map.EcologyCombatants![wolf.Id]==den.SourceId,"Den has no matching combat population");
            var study=new ActionIntent("study-den-manual",world.ControlledCharacterId,world.ControlledCharacterId,"method:LiuxiSword",1,0,DecisionSource.Player,ActionKind.TrainMortalAttribute);
            Check(ActionValidator.Validate(world,study) is not null,"Unknown sword skill trained without a manual");
            var engine=new SimulationEngine(world);
            var player=world.Characters.Single(a=>a.Id==world.ControlledCharacterId);
            var travel=Travel("approach-den",den.Anchor.ToString());
            long cost=HexNavigation.Duration(world,player,travel.TargetId);
            Check(ActionValidator.Validate(world,travel) is null,"Initial den inaccessible");
            engine.Submit(travel);engine.AdvanceTo(cost*DiscreteTime.SecondsPerStep(world));
            var arrived=engine.Snapshot();
            Check(arrived.Characters.Single(a=>a.Id==player.Id).HexPosition==den.Anchor,"Party did not arrive at the den");
            var engage=new ActionIntent("engage-den",player.Id,wolf.Id,"combat",1,0,DecisionSource.Player,ActionKind.Engage);
            Check(ActionValidator.Validate(arrived,engage) is null,"Cannot engage the actual new-game wolf");
            engine.Submit(engage);engine.AdvanceTo(engine.WorldTimeSeconds!.Value);
            var battle=engine.Snapshot();
            Check(battle.BoardBattle?.Phase==BoardBattlePhase.Active && battle.HexMap!.Ecology!.ActiveCombat[engage.Id].Count==1,
                "Wolf failed to reserve one local monster");
            string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".sqlite");
            try
            {
                var store=WorldStores.ForPath(path);store.Save(path,battle);var restored=store.Load(path);
                Check(WorldCodec.Digest(restored)==WorldCodec.Digest(battle),"Mid-battle save diverged");
                restored.BoardBattle!.PlayerAutoCombat=true;
                engine=new(restored);
                for(int round=0;round<restored.Time!.Rules.MaximumBattleRounds && engine.Snapshot().BoardBattle!.Phase==BoardBattlePhase.Active;round++)
                    engine.Step(true);
                var settled=engine.Snapshot();
                bool lost=settled.Characters.Single(a=>a.Id==wolf.Id).Health<=0;
                var recordedDen=settled.HexMap!.NodeHistory!.Single(n=>n.Id==den.Id);
                Check(recordedDen.CreatedAt==den.CreatedAt && recordedDen.Anchor==den.Anchor &&
                    recordedDen.ClosedAt.HasValue==lost && settled.Events.Count(e=>e.Kind=="MonsterDenClosed" && e.Detail==den.Id)==(lost?1:0),
                    "Den lifecycle lost its history or closed with a surviving wolf");
                Check(settled.BoardBattle!.Phase==BoardBattlePhase.Finished && settled.HexMap!.Ecology!.ActiveCombat.Count==0 &&
                    settled.HexMap.Ecology.Populations.Single().Count==(lost?0:1) &&
                    settled.Events.Count(e=>e.Kind=="EcologyCombatSettled" && e.ActionId==engage.Id)==1,"Monster settlement was not conserved");
                Check(lost,"Seed 73419 did not clear the den for the manual recovery test");
                {
                    var explore=new ActionIntent("recover-den-manual",player.Id,"dungeon","combat",1,0,DecisionSource.Player,ActionKind.ExploreDungeon);
                    engine.SetPlayerAutonomy(false);
                    long daySeconds=settled.Time!.Rules.TicksPerDay*DiscreteTime.SecondsPerStep(settled);
                    engine.AdvanceTo((engine.WorldTimeSeconds!.Value/daySeconds+1)*daySeconds);
                    var searchResult=engine.ExecutePlayerActivity(explore);
                    Check(searchResult.Accepted,"Cleared den could not be searched: "+searchResult.Reason);
                    var found=engine.Snapshot();
                    string manual=MethodTraining.ManualId("LiuxiSword");
                    Check(Inventory.Balance(found,den.Id,manual)==0 && Inventory.Balance(found,player.Id,manual)==1 &&
                        found.Events.Any(e=>e.ActionId==explore.Id && e.Kind=="DungeonManualRecovered"),"Finite manual did not transfer");
                    Check(engine.ExecutePlayerActivity(study).Accepted,"Study rejected despite holding manual");
                    var trained=engine.Snapshot();
                    Check(trained.Methods!.Learners[player.Id]["LiuxiSword"]>0 &&
                        trained.Events.Count(e=>e.ActionId==study.Id && e.Kind=="MethodLearnedFromManual")==1,"Study did not teach the sword skill");
                    var repeat=engine.ExecutePlayerActivity(explore with {Id="repeat-den-search"});
                    Check(repeat.Accepted && Inventory.Balance(engine.Snapshot(),player.Id,manual)==1 &&
                        engine.Snapshot().Ledger.Count(e=>e.From==den.Id && e.ResourceId==manual)==1,"Repeat search duplicated manual");
                    Console.WriteLine("D04_DEN_MANUAL_LEARNED");
                }
            }finally{if(File.Exists(path))File.Delete(path);}
        }),
        ("D02 river seams agree in either exploration direction and crossing costs survive restore",()=>{
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)[0];
            var world=PlayableDemoScenario.Create("河界驗收",73419,role);
            var map=world.HexMap!;
            // The original archived river bands continue along all frontiers.
            // New drainage courses are checked separately at their actual outlets.
            map.RiverNetwork = null;
            var configured = map.Regional!.Frontier!;
            map.Regional.Frontier = new()
            {
                Rules = configured.Rules with { Rivers = configured.Rules.Rivers! with { MountainHeadwaters = null } },
                Published = configured.Published
            };
            var restored=WorldCodec.Clone(world).HexMap!;
            int crossings=0;
            for(int r=-64;r<=64;r++)
            {
                var left=new HexCoord(-1,r);
                var right=new HexCoord(0,r-1);
                bool river=RegionGeometry.HasRiverEdge(map,left,right);
                Check(river==RegionGeometry.HasRiverEdge(restored,right,left),"Negative seam depends on direction or restore");
                if(!river)continue;
                crossings++;
                var third=new HexCoord(0,r);
                Check(RegionGeometry.HasRiverEdge(map,left,third)!=RegionGeometry.HasRiverEdge(map,right,third),
                    "River ended or split at shared vertex");
            }
            Check(crossings>0,"No sampled river crossed frontier");
            var from=map.Tiles.First(t=>HexNavigation.Passable(t) && t.Coord.Neighbors().Any(n=>
                RegionGeometry.HasRiverEdge(map,t.Coord,n) && RegionGeometry.Allows(map,t.Coord,n) &&
                map.Tiles.Any(end=>end.Coord==n && HexNavigation.Passable(end))));
            var to=map.Tiles.First(t=>HexNavigation.Passable(t) && RegionGeometry.HasRiverEdge(map,from.Coord,t.Coord) &&
                RegionGeometry.Allows(map,from.Coord,t.Coord));
            int cost=HexNavigation.StepCost(map,from.Coord,to);
            Check(cost==HexNavigation.Cost(map,to)+map.Regional!.Frontier!.Rules.Rivers!.CrossingTicks,"No crossing cost");
            int index=world.Characters.FindIndex(a=>a.Id==world.ControlledCharacterId);
            world.Characters[index]=world.Characters[index] with {HexPosition=from.Coord,DemoLocationId=RegionGeometry.LocalPlace(map,from.Coord),
                RegionId=RegionGeometry.At(map,from.Coord)!.Id};
            var engine=new SimulationEngine(world);
            engine.Submit(Travel("ford",to.Coord.ToString())); engine.AdvanceTo(0);
            var running=engine.Snapshot();
            Check(running.Scheduled.Single(t=>t.Intent.Id=="ford").DueTick==cost &&
                running.Time!.Budgets.Single(b=>b.ActorId==world.ControlledCharacterId).Remaining==world.Time!.Rules.DailyActionPoints-cost,
                "Ford schedule and AP do not match terrain plus edge cost");
            engine.AdvanceTo(cost*DiscreteTime.SecondsPerStep(world));
            Check(engine.Snapshot().Characters[index].HexPosition==to.Coord,"Ford did not complete");
        }),
        ("D02 a forest road uses its snapshot cost for travel time and prepaid AP",()=>{
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)[0];
            var world=PlayableDemoScenario.Create("道路驗收",73419,role);
            var map=world.HexMap!;
            var town=map.Regional!.Regions[0].Town;
            var destination=town.Neighbors().First(cell=>cell.R==town.R &&
                map.Tiles.Any(t=>t.Coord==cell && HexNavigation.Passable(t) && RegionGeometry.HasRoad(map,t)));
            int tileIndex=map.Tiles.FindIndex(t=>t.Coord==destination);
            var tile=map.Tiles[tileIndex] with {Forest=true};
            map.Tiles[tileIndex]=tile;
            int index=world.Characters.FindIndex(a=>a.Id==world.ControlledCharacterId);
            var actor=world.Characters[index] with {HexPosition=town,DemoLocationId="town"};
            world.Characters[index]=actor;
            var frontier=map.Regional.Frontier!;
            int cost=frontier.Rules.RoadTicks!.Value;
            Check(cost<map.Movement.ForestTicks && HexNavigation.Duration(world,actor,destination.ToString())==cost,"Road cost missing from route");
            map.Regional.Frontier=new(){Rules=frontier.Rules with {RoadTicks=null}};
            Check(HexNavigation.Cost(map,tile)==map.Movement.ForestTicks,"Snapshot without road setting changed cost");
            map.Regional.Frontier=frontier;
            var engine=new SimulationEngine(world);
            engine.Submit(Travel("road-trip",destination.ToString()));
            engine.AdvanceTo(0);
            var running=engine.Snapshot();
            Check(running.Scheduled.Single(t=>t.Intent.Id=="road-trip").DueTick==cost &&
                running.Time!.Budgets.Single(b=>b.ActorId==actor.Id).Remaining==world.Time!.Rules.DailyActionPoints-cost,
                "Road cost differed between scheduling and AP");
            engine.AdvanceTo(cost*DiscreteTime.SecondsPerStep(world));
            Check(engine.Snapshot().Characters[index].HexPosition==destination,"Road trip did not arrive on schedule");
        }),
        ("D02 player and NPC arrivals publish deterministic frontier and preserve existing cells through SQLite",()=>{
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)[0];
            var initial = PlayableDemoScenario.Create("邊界驗收",73419,role);
            var map = initial.HexMap!;
            var edge = map.Tiles.First(t => t.Coord.Q == 0 && t.Coord.R is > 1 and < 14 && HexNavigation.Passable(t) &&
                map.Tiles.Any(n => n.Coord == new HexCoord(1,t.Coord.R) && HexNavigation.Passable(n)));
            var start = new HexCoord(1,edge.Coord.R);
            var outside = new HexCoord(-1,edge.Coord.R);
            HexTile[]? published = null;
            foreach (var actorId in new[]{initial.ControlledCharacterId,"demo-resident:0"})
            {
                var world = WorldCodec.Clone(initial);
                int index = world.Characters.FindIndex(a => a.Id == actorId);
                world.Characters[index] = world.Characters[index] with { HexPosition=start, DemoLocationId=RegionGeometry.LocalPlace(map,start), RegionId="valley" };
                var engine = new SimulationEngine(world);
                var intent = new ActionIntent("arrive-frontier",actorId,edge.Coord.ToString(),"travel",1,0,
                    actorId == world.ControlledCharacterId ? DecisionSource.Player : DecisionSource.Npc, ActionKind.Travel);
                engine.Submit(intent);
                engine.AdvanceTo(HexNavigation.Cost(map,edge)*DiscreteTime.SecondsPerStep(world));
                var checkpoint = engine.Snapshot();
                var expanded = checkpoint.HexMap!;
                Check(expanded.Regional!.Frontier!.Published.Count==1 && expanded.Tiles.Count==4352 &&
                    expanded.Tiles.Take(4096).SequenceEqual(map.Tiles) && expanded.Regional.Routes.SequenceEqual(map.Regional!.Routes) &&
                    expanded.Sites.Select(s=>s.Id).SequenceEqual(map.Sites.Select(s=>s.Id)) &&
                    checkpoint.Characters.Select(a=>a.Id).SequenceEqual(world.Characters.Select(a=>a.Id)) &&
                    world.Ledger.SequenceEqual(checkpoint.Ledger.Take(world.Ledger.Count)),"Expansion changed original world");
                var added = expanded.Tiles.Skip(4096).ToArray();
                Check(published is null || published.SequenceEqual(added),"Discovery order changed terrain");
                published=added;
                string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".sqlite");
                try
                {
                    var store=WorldStores.ForPath(path);store.Save(path,checkpoint);var restored=store.Load(path);
                    Check(WorldCodec.Digest(restored)==WorldCodec.Digest(checkpoint),"Expansion lost on restore");
                    engine=new(restored);engine.Submit(intent with {Id="cross-frontier",TargetId=outside.ToString()});
                    engine.AdvanceTo(engine.WorldTimeSeconds!.Value+HexNavigation.Duration(restored,restored.Characters[index],outside.ToString())*DiscreteTime.SecondsPerStep(restored));
                    var crossed=engine.Snapshot();
                    Check(crossed.Characters[index].HexPosition==outside && crossed.HexMap!.Tiles.SequenceEqual(expanded.Tiles),"Crossing regenerated frontier or failed");
                }finally{if(File.Exists(path))File.Delete(path);}
            }
        }),
        ("D02 frontier opens all four sides and rejects incomplete or misassigned chunks",()=>{
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)[0];
            var initial = PlayableDemoScenario.Create("四向邊界",73419,role);
            var map = initial.HexMap!;
            foreach(var (dq,dr) in new[]{(-1,0),(1,0),(0,-1),(0,1)})
            {
                var edge = map.Tiles.First(tile =>
                    (dq < 0 ? tile.Coord.Q == 0 : dq > 0 ? tile.Coord.Q == 63 : dr < 0 ? tile.Coord.R == 0 : tile.Coord.R == 63) &&
                    (dq == 0 ? tile.Coord.Q : tile.Coord.R) % 16 is > 1 and < 14 &&
                    HexNavigation.Passable(tile) && map.Tiles.Any(inner =>
                        inner.Coord == new HexCoord(tile.Coord.Q-dq,tile.Coord.R-dr) && HexNavigation.Passable(inner)));
                var start = new HexCoord(edge.Coord.Q-dq,edge.Coord.R-dr);
                var world = WorldCodec.Clone(initial);
                int player = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
                world.Characters[player] = world.Characters[player] with { HexPosition=start,
                    DemoLocationId=RegionGeometry.LocalPlace(map,start),RegionId=RegionGeometry.At(map,start)!.Id };
                var engine = new SimulationEngine(world);
                engine.Submit(Travel("reach-border",edge.Coord.ToString()));
                engine.AdvanceTo(HexNavigation.Cost(map,edge) * DiscreteTime.SecondsPerStep(world));
                var result = engine.Snapshot();
                var expanded = result.HexMap!;
                var outside = new HexCoord(edge.Coord.Q+dq,edge.Coord.R+dr);
                Check(expanded.Tiles.Count == 4352 && RegionGeometry.At(expanded,outside)?.Id == world.Characters[player].RegionId &&
                    HexNavigation.Path(expanded,edge.Coord,outside)?.Count == 1,"Boundary failed to publish a traversable neighbor");
                var published = expanded.Regional!.Frontier!.Published;
                string address = published.Keys.Single();
                published[address] = "unknown-region";
                try {WorldIntegrity.Validate(result);throw new Exception("Invalid chunk assignment accepted");} catch(InvalidDataException){}
                published[address] = world.Characters[player].RegionId;
                expanded.Tiles.RemoveAt(expanded.Tiles.Count-1);
                try {WorldIntegrity.Validate(result);throw new Exception("Incomplete chunk accepted");} catch(InvalidDataException){}
            }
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
