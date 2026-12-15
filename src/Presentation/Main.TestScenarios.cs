using Godot;
using Cultivation.Simulation;

namespace Cultivation.Presentation;

public partial class Main
{
    private CheckButton? autonomousPlayerToggle;
    private void CreateCurrentScenarioControls(VBoxContainer panel, bool playerView)
    {
        var settings = TestScenarioCatalog.Read();
        var row = AddButtonGroup(panel, "目前測試情境（重新建立會重設目前世界，請先存檔）");
        playerName = new LineEdit { Text = "行者", PlaceholderText = "新角色名稱", MaxLength = 24 }; row.AddChild(playerName);
        var choice = new OptionButton(); row.AddChild(choice);
        foreach (var entry in settings.Scenarios) choice.AddItem(entry.Name);
        choice.Select(Array.FindIndex(settings.Scenarios, s => s.Id == settings.DefaultId));
        var description = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        panel.AddChild(description);
        void Describe() => description.Text = settings.Scenarios[choice.Selected].Description;
        choice.ItemSelected += _ => Describe(); Describe();
        var autoPlayer = new CheckButton { Text = "主角自主排程（持續推進）" }; autonomousPlayerToggle = autoPlayer; row.AddChild(autoPlayer);
        autoPlayer.Toggled += enabled =>
        {
            try
            {
                engine.SetPlayerAutonomy(enabled);
                if (enabled) paused = false;
            }
            catch (Exception error)
            {
                autoPlayer.SetPressedNoSignal(engine.Snapshot().PlayerAutoSchedule);
                notice.Text = error.Message;
            }
        };
        var priorities = AddButton(row, "自主策略", OpenAutonomousPriorities);
        AddButton(row, "重新建立選定情境", () => RebuildCurrentScenario(settings.Scenarios[choice.Selected].Id));
        AddButton(row, "聚落管理／查詢", OpenSettlementManagement);
        AddButton(row, "R1秒制事件測試（重建）", CreateDiscreteEventWorld);
        AddButton(row,"R1工作／旅行／恢復秒事件（重建）",CreateLifeEventWorld);
        AddButton(row, "R2行動／預留測試（重建）", CreateActionLifecycleWorld);
        AddButton(row, "R3事件決策測試（重建）", CreateEventDecisionWorld);
        AddButton(row, "R4內容／SQLite測試（重建）", CreateContentWorld);
        AddButton(row, "R5訂單簿測試（重建）", CreateMarketOrderWorld);
        var market = AddButton(row, "區域訂單簿", OpenMarketOrderWindow);
        regionalSeed=new LineEdit {Text=GameConfiguration.Find().Read<Cultivation.Domain.RegionalGenerationRules>("world/regions-demo.json").Seed.ToString(System.Globalization.CultureInfo.InvariantCulture),PlaceholderText="R6a Seed"};row.AddChild(regionalSeed);
        AddButton(row,"R6a多地區測試（重建）",CreateRegionalWorld);
        AddButton(row,"R6b控制資格測試（重建）",CreatePlayerControlWorld);
        CreatePlayerControlControls(panel);
        AddButton(row,"R8裝備修理測試（重建）",CreateRepairWorld);
        CreateRepairControls(panel);
        if (playerView)
        {
            revokeControl.Hide();
            var playerControls = new HBoxContainer();
            panel.AddChild(playerControls);
            autoPlayer.Reparent(playerControls, false);
            priorities.Reparent(playerControls, false);
            market.Reparent(playerControls, false);
            row.GetParent<Control>().GetParent<Control>().Hide();
            description.Hide();
        }
    }
    private void CreateDiscreteEventWorld()
    {
        RebuildCurrentScenario("methods");
        var fresh = engine.Snapshot();
        DiscreteTime.EnableFresh(fresh);
        engine = new(fresh); pump = new(engine, TimeSpan.FromMilliseconds(250), autonomous: true);
        paused = true; Render();
        notice.Text = "R1秒制事件測試：修練直接排事件，其餘系統暫由600秒相容事件轉接；舊檔不轉換。";
    }
    private void RebuildCurrentScenario(string id)
    {
        try {
            var replacement = new SimulationEngine(TestScenarioCatalog.Create(id, playerName.Text));
            engine = replacement; pump = new(engine, TimeSpan.FromMilliseconds(250), autonomous: true); paused = true;
            developer.ResetHistory(); actors.Clear();
            foreach (var actor in engine.Snapshot().Characters) actors.AddItem(actor.Name);
            var target = id switch { "methods" => (Control)mortalCultivation, "settlement" => hexMap, _ => boardBattlePanel };
            var tabs = (TabContainer)target.GetParent(); tabs.CurrentTab = tabs.GetTabIdxFromControl(target);
            notice.Text = "已依目前config重新建立「" + TestScenarioCatalog.Read().Scenarios.Single(s => s.Id == id).Name + "」，世界暫停；舊存檔保留。";
            Render();
        } catch (Exception e) { notice.Text = "重新建立情境失敗：" + e.Message; }
    }
    private async void ScenarioCatalogSmokeTest()
    {
        try {
            if (characterAttributes.Visible || characterJournal.Visible || settlementWindow.Visible || savePicker.Visible)
                throw new InvalidOperationException("A menu opened before any user interaction.");
            foreach (var entry in TestScenarioCatalog.Read().Scenarios) {
                RebuildCurrentScenario(entry.Id); var w = engine.Snapshot();
                if (w.Clock.Tick != 0 || !paused || !notice.Text.StartsWith("已依目前config")) throw new Exception("Scenario rebuild failed: " + entry.Id);
                if (entry.Id == "methods" && w.Methods is null || entry.Id == "settlement" && w.SettlementOrganizationDemo is null || entry.Id == "battle" && w.BoardBattle is null)
                    throw new Exception("Wrong scenario: " + entry.Id);
                var clone = WorldCodec.Clone(w);
                if (WorldCodec.Digest(clone) != WorldCodec.Digest(w)) throw new Exception("Snapshot changed");
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            characterAttributes.Hide(); characterJournal.Hide();
            GD.Print("SCENARIO_CATALOG_UI_SMOKE_PASS"); GetTree().Quit();
        } catch (Exception e) { GD.PrintErr(e); GetTree().Quit(1); }
    }
}
