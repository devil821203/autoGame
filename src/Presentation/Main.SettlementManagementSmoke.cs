using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private async void SettlementManagementSmokeTest()
    {
        try
        {
            CreateSettlementWorld();OpenSettlementManagement();var p=settlementWindow.Panel;
            var w=engine.Snapshot();var s=w.Settlements.Single();
            if(!settlementWindow.Visible||!p.QueryText.Contains("下一級")||p.CanExecute(ActionKind.UpgradeSettlement)||p.CanExecute(ActionKind.SettlementBuy))
                throw new Exception("Management window, queries or eligibility preview failed");
            SeedSettlementSmokeStock();
            p.ChooseItem("spirit-stone");p.Command(ActionKind.SupportSettlement);if(!p.FeedbackText.Contains("排隊"))throw new Exception("Missing queued feedback");
            StepTicks(1);StepTicks(w.Time!.Rules.TicksPerDay);
            if(!p.QueryText.Contains("居民工資")||!p.QueryText.Contains("設施產出"))throw new Exception("Missing workforce/account queries");
            p.ChooseItem("food");p.SetQuantity(1);p.Refresh(engine.Snapshot(),engine);
            if(!p.CanExecute(ActionKind.SettlementBuy))throw new Exception("Valid trade disabled");
            ActionIntent? trade = null;
            void CaptureTrade(ActionIntent intent) => trade = intent;
            p.Requested += CaptureTrade;
            try { p.Command(ActionKind.SettlementBuy); }
            finally { p.Requested -= CaptureTrade; }
            long listedPrice = w.SettlementRules!.Prices.Single(item => item.Item == "food").Sell;
            if (trade?.LimitPrice != listedPrice || trade.ResourceId != "food")
                throw new InvalidOperationException("The shop order did not include the displayed unit price.");
            StepTicks(1);
            if(!p.FeedbackText.Contains("已完成"))throw new Exception("Missing completion feedback");
            GD.Print("DEMO_SETTLEMENT_QUOTE_PASS unit_price=true actual_settlement=true");
            p.SetQuantity(int.MaxValue);p.Command(ActionKind.SettlementBuy);Render();
            if(!p.FeedbackText.Contains("無法執行"))throw new Exception("Refresh replaced latest failure with old success");
            p.SetQuantity(1);
            p.SelectQueryTab("收支與紀錄");p.FilterRecords("商鋪成交款");
            if(!p.QueryText.Contains("商鋪成交款"))throw new Exception("Ledger search failed");
            string digest=WorldCodec.Digest(engine.Snapshot());
            foreach(string name in new[]{"總覽","建築與僱員","庫存與交易","建造與援助","收支與紀錄"})p.SelectQueryTab(name);
            p.FilterRecords("");p.SelectSettlement(s.Id);
            if(WorldCodec.Digest(engine.Snapshot())!=digest)throw new Exception("Read-only queries changed simulation");
            w=engine.Snapshot();var otherSite=w.HexMap!.Sites.Single(t=>t.Id=="settlement:qingyun");
            w.Organizations.Add(new("query-other","另一聚落資產"));w.Organizations.Add(new("query-residents","另一居民帳"));
            w.Settlements.Add(new(){Id="query-other",SiteId=otherSite.Id,OrganizationId="query-other",ResidentsAccountId="query-residents",
                Level=w.SettlementRules!.InitialLevel,Happiness=w.SettlementRules.InitialHappiness,Population=5,WorkingPopulation=5,
                PopulationCapacity=w.SettlementRules.HallCapacity,Territory=[otherSite.Anchor],
                Buildings=[new("query-hall",SettlementBuildingKind.TownHall,otherSite.Anchor,0,0){OwnerOrganizationId="query-other",Level=w.SettlementOperationRules!.InitialBuildingLevel}]});
            engine=new(w);pump=new(engine,TimeSpan.FromMilliseconds(250),autonomous:true);Render();p.SelectSettlement("query-other");
            digest=WorldCodec.Digest(engine.Snapshot());p.Refresh(engine.Snapshot(),engine);
            if(p.SelectedSettlementId!="query-other"||!p.QueryText.Contains("遠端查詢")||p.CanExecute(ActionKind.SetSettlementEmployees)||p.CanExecute(ActionKind.UpgradeSettlement))
                throw new Exception("Settlement switching or remote restrictions failed");
            p.Command(ActionKind.UpgradeSettlement);
            if(!p.FeedbackText.Contains("無法執行")||WorldCodec.Digest(engine.Snapshot())!=digest||engine.Snapshot().ControlledCharacterId!=w.ControlledCharacterId)
                throw new Exception("Read-only remote query bypassed permissions");
            Save();Load();Render();
            if(p.SelectedSettlementId!=s.Id||WorldCodec.Digest(engine.Snapshot())!=digest)throw new Exception("Reload failed to reset view or preserve world");
            var historyFixture = engine.Snapshot();
            for (int n = 0; n < 55; n++)
                historyFixture.Events.Add(new(historyFixture.NextSequence++, n, $"settlement-day:{s.Id}:{n}", "SettlementStopped", "排序驗收" + n));
            historyFixture.Ledger.Add(new(historyFixture.NextSequence++, Math.Max(55, historyFixture.Clock.Tick), "history-ui-fixture",
                s.ResidentsAccountId, s.OrganizationId, "spirit-stone", 1, "最新帳本驗收"));
            p.Refresh(historyFixture, engine);
            if (!p.QueryText.Contains("最新帳本驗收")) throw new Exception("Older stoppages displaced a newer ledger entry");
            GD.Print("SETTLEMENT_HISTORY_ORDER_PASS");
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)[0];
            var demo=PlayableDemoScenario.Create("聚落人口驗收",73419,role);
            var outside=demo.Settlements.First(t=>demo.Organizations.Single(o=>o.Id==t.OrganizationId).RegionId!="valley");
            var site=demo.HexMap!.Sites.Single(t=>t.Id==outside.SiteId);
            int player=demo.Characters.FindIndex(a=>a.Id==demo.ControlledCharacterId);
            demo.Characters[player]=demo.Characters[player] with {RegionId=RegionGeometry.At(demo.HexMap,site.Anchor)!.Id,HexPosition=site.Anchor};
            engine=new(demo);
            var month=(long)demo.SettlementDailyEconomy!.Income!.DaysPerPeriod*demo.Time!.Rules.TicksPerDay*DiscreteTime.SecondsPerStep(demo);
            if(engine.AdvanceTo(month).Reason!=AdvanceStopReason.TargetReached) throw new Exception("Month boundary not reached");
            p.Refresh(engine.Snapshot(),engine);
            p.SelectSettlement(outside.Id);
            p.Refresh(engine.Snapshot(),engine);
            if(!p.QueryText.Contains("已抵達")||!p.QueryText.Contains("居民年齡分組")||!p.QueryText.Contains("最近人口月結　第 1 期")||!p.QueryText.Contains("最近日結實付"))
                throw new Exception("Regional arrival, age groups or monthly payout missing");
            GD.Print("SETTLEMENT_DEMOGRAPHICS_UI_PASS");
            VerifyFrontierCaravanVisibility(engine.Snapshot());
            VerifyDemoSettlementBarter(demo, outside, site.Anchor);
            settlementWindow.Hide();
            GD.Print("SETTLEMENT_MANAGEMENT_UI_SMOKE_PASS: window, public/private ownership query, trade, feedback, ledger filter, multiple settlements, read-only/remote restrictions, save/load reset");
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);GetTree().Quit();
        }
        catch(Exception e){GD.PushError(e.ToString());GetTree().Quit(1);}
    }

    private void VerifyFrontierCaravanVisibility(WorldState world)
    {
        var map = world.HexMap!;
        var charter = map.Regional!.Frontier!.Commerce!.Caravans!.First();
        var town = world.Settlements.Single(settlement => settlement.Id == charter.SettlementId);
        var anchor = map.Sites.Single(site => site.Id == town.SiteId).Anchor;
        int playerIndex = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
        var original = world.Characters[playerIndex];
        world.Characters[playerIndex] = original with
        {
            HexPosition = anchor,
            RegionId = RegionGeometry.At(map, anchor)!.Id,
            DemoLocationId = RegionGeometry.LocalPlace(map, anchor)
        };
        const string section = "聚落商隊";
        var panel = new SettlementPanel { ReadWorld = () => world };
        AddChild(panel);
        try
        {
            panel.Refresh(world);
            panel.SelectSettlement(town.Id);
            panel.Refresh(world);
            if (!panel.QueryText.Contains(section, StringComparison.Ordinal))
                throw new InvalidOperationException("Recorded caravan missing from the developer settlement view.");
            panel.PlayerKnowledgeOnly = true;
            panel.Refresh(world);
            if (panel.QueryText.Contains(section, StringComparison.Ordinal))
                throw new InvalidOperationException("A player without access saw the settlement's private caravans.");
            int organization = world.Organizations.FindIndex(owner => owner.Id == town.OrganizationId);
            world.Organizations[organization] = world.Organizations[organization] with { LeaderId = original.Id };
            panel.Refresh(world);
            panel.SelectSettlement(town.Id);
            panel.Refresh(world);
            if (!panel.QueryText.Contains(section, StringComparison.Ordinal))
                throw new InvalidOperationException("The local settlement manager could not read the shipment status.");
            world.Characters[playerIndex] = original with { HexPosition = null };
            panel.Refresh(world);
            if (panel.QueryText.Contains(section, StringComparison.Ordinal))
                throw new InvalidOperationException("A settlement manager received remote shipment information.");
            GD.Print("DEMO_SETTLEMENT_CARAVAN_SCOPE_PASS");
        }
        finally { panel.QueueFree(); }
    }

    private void VerifyDemoSettlementBarter(WorldState initial, SettlementState settlement, HexCoord anchor)
    {
        var world = WorldCodec.Clone(initial);
        var map = world.HexMap!;
        var actor = world.Characters.Single(character => character.Id == world.ControlledCharacterId);
        int index = world.Characters.FindIndex(character => character.Id == actor.Id);
        world.Characters[index] = actor with
        {
            HexPosition = anchor, RegionId = RegionGeometry.At(map, anchor)!.Id, DemoLocationId = RegionGeometry.LocalPlace(map, anchor)
        };
        var shop = settlement.Buildings.First(item => item.Kind == SettlementBuildingKind.Shop);
        var owner = SettlementOperations.Owner(world, settlement, shop);
        world.Ledger.Add(new(world.NextSequence++, world.Clock.Tick, "barter-ui-wood", "$genesis", actor.Id, "wood", 2, "Genesis"));
        world.Ledger.Add(new(world.NextSequence++, world.Clock.Tick, "barter-ui-food", "$genesis", owner, "food", 2, "Genesis"));
        var simulation = new SimulationEngine(world);
        var panel = new SettlementPanel { PlayerKnowledgeOnly = true, ReadWorld = () => simulation.Snapshot() };
        AddChild(panel);
        panel.Requested += simulation.Submit;
        panel.Refresh(world, simulation);
        panel.SelectSettlement(settlement.Id);
        panel.SelectQueryTab("庫存與交易");
        panel.ChooseItem("food");
        panel.SetQuantity(2);
        var item = (OptionButton)panel.FindChild("BarterPaymentItem", true, false);
        var quantity = (SpinBox)panel.FindChild("BarterPaymentQuantity", true, false);
        string wood = world.Items.Single(definition => definition.Id == "wood").Name;
        int option = Enumerable.Range(0, item.ItemCount).Single(i => item.GetItemText(i) == wood);
        item.Select(option);
        item.EmitSignal(OptionButton.SignalName.ItemSelected, (long)option);
        panel.Command(ActionKind.SettlementBarter);
        if (panel.CanExecute(ActionKind.SettlementBarter) || !panel.FeedbackText.Contains("未達換入品", StringComparison.Ordinal) ||
            simulation.Snapshot().Pending.Count != 0)
            throw new InvalidOperationException("Player barter allowed an underpriced payment or hid its reason");
        quantity.Value = 2;
        if (!panel.CanExecute(ActionKind.SettlementBarter))
            throw new InvalidOperationException("The player UI blocked a locally funded barter");
        panel.Command(ActionKind.SettlementBarter);
        simulation.Step();
        var after = simulation.Snapshot();
        panel.Refresh(after);
        if (!panel.FeedbackText.Contains("已完成", StringComparison.Ordinal) ||
            after.Ledger.Count(row => row.Reason == "SettlementBarterGoods" && row.To == actor.Id &&
                row.From == owner && row.Quantity == 2 && row.ResourceId == "food") != 1 ||
            after.Ledger.Count(row => row.Reason == "SettlementBarterPayment" && row.From == actor.Id &&
                row.To == owner && row.Quantity == 2 && row.ResourceId == "wood") != 1)
            throw new InvalidOperationException("Player barter did not transfer two actual lots and record success");
        panel.QueueFree();
        GD.Print("DEMO_SETTLEMENT_BARTER_PASS quoted=true stock=true player_scope=true both_legs=true");
    }
}
