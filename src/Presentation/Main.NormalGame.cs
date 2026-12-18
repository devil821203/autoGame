using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private static void ConfigureNormalGameWorld(WorldState world)
    {
        ExplorationIntelligence.Enable(world, GameConfiguration.Find());
        if (world.Time is { } time) time.SummarizeDecisionDetails = true;
    }

    private Label gameInventory = null!;
    private Label gameRelations = null!;

    private void StyleNormalGame()
    {
        var background = new ColorRect { Color = new Color("#152321"), MouseFilter = MouseFilterEnum.Ignore };
        AddChild(background);
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var theme = new Theme();
        theme.SetStylebox("normal", "Button", new StyleBoxFlat { BgColor = new Color("#293e38"), ContentMarginLeft = 10, ContentMarginRight = 10 });
        theme.SetStylebox("hover", "Button", new StyleBoxFlat { BgColor = new Color("#3c5449"), ContentMarginLeft = 10, ContentMarginRight = 10 });
        theme.SetStylebox("pressed", "Button", new StyleBoxFlat { BgColor = new Color("#4d5941"), ContentMarginLeft = 10, ContentMarginRight = 10 });
        theme.SetColor("font_color", "Label", new Color("#e8e6d7"));
        Theme = theme;
    }

    private static SimulationEngine CreateInitialGame()
    {
        var config = GameConfiguration.Find();
        var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)[0];
        return new SimulationEngine(PlayableDemoScenario.Create("行者", null, role, config));
    }

    private void AddGameStrategyControls(Container toolbar)
    {
        GetWindow().Title = "自主修仙世界 Demo";
        AddButton(toolbar, "自主策略", OpenAutonomousPriorities);
    }

    private void ConfirmReturnToGameMenu()
    {
        var confirmation = new ConfirmationDialog
        {
            Title = "返回主選單",
            DialogText = "世界會暫停。建立新遊戲或讀取其他存檔前，請先儲存想保留的進度。"
        };
        AddChild(confirmation);
        confirmation.Confirmed += () =>
        {
            paused = true;
            hudSettings.Hide();
            playableDemoMenu!.Show();
            resumeGameButton!.Show();
            confirmation.QueueFree();
            Render();
        };
        confirmation.Canceled += confirmation.QueueFree;
        confirmation.PopupCentered();
    }

    private void ConfigureGameTabs(TabContainer tabs)
    {
        foreach (Control legacy in tabs.GetChildren().OfType<Control>())
            tabs.SetTabHidden(tabs.GetTabIdxFromControl(legacy), legacy != hexMap && legacy != journal);

        var mapIndex = tabs.GetTabIdxFromControl(hexMap);
        tabs.SetTabTitle(mapIndex, "地圖");
        gameInventory = AddGameObservation(tabs, "背包");
        gameRelations = AddGameObservation(tabs, "關係與勢力");
        tabs.CurrentTab = mapIndex;
    }

    private static Label AddGameObservation(TabContainer tabs, string title)
    {
        var scroll = new ScrollContainer { Name = title, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        tabs.AddChild(scroll);
        var content = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        scroll.AddChild(content);
        return content;
    }

    private void RefreshGameObservations(WorldState world, CharacterState player)
    {
        if (gameInventory.IsVisibleInTree())
        {
            var items = world.Items.Select(item => (item.Name, Count: Inventory.Balance(world, player.Id, item.Id)))
                .Where(item => item.Count > 0).Select(item => $"{item.Name}　{item.Count}");
            if (world.Time?.DemoEssence is { } essence)
                items = items.Concat(essence.Food.Where(food => Inventory.Balance(world, player.Id, food.Key) > 0)
                    .Select(food => $"{world.Items.Single(item => item.Id == food.Key).Name} 每份回復 {food.Value} 精元"));
            gameInventory.Text = FormatGameList(items, "背包是空的。");
        }

        if (gameRelations.IsVisibleInTree())
        {
            var organization = world.Organizations.FirstOrDefault(item => item.Id == player.OrganizationId);
            var names = world.Characters.ToDictionary(person => person.Id, person => person.Name);
            var relationships = world.Relationships.Where(item => item.FromId == player.Id && names.ContainsKey(item.ToId))
                .Select(item => SocialRelationshipValues.Current(world, item))
                .Select(item => $"{names[item.ToId]}｜好感 {item.Affinity}｜信任 {item.Trust}");
            gameRelations.Text = (organization is null ? "目前未加入組織" : $"所屬組織：{organization.Name}") +
                "\n\n" + FormatGameList(relationships, "尚無已建立的關係。");
        }
    }

    private void QueueGameCombatStrategy(WorldState world)
    {
        var actor = world.ControlledCharacterId;
        if (!world.PlayerAutoSchedule || world.BoardBattle is not { Phase: BoardBattlePhase.Active, PlayerAutoCombat: false } battle ||
            !battle.Fighters.Any(fighter => fighter.ActorId == actor))
            return;

        string id = $"normal-auto-combat:{battle.Id}:{actor}";
        if (world.ProcessedIntentIds.Contains(id) || world.Pending.Any(item => item.Intent.Id == id)) return;
        engine.Submit(new ActionIntent(id, actor, battle.Id, "auto-combat", 1, 0,
            DecisionSource.Player, ActionKind.SetBoardAutoCombat));
    }

    internal static string GameActivity(WorldState world, string actorId, bool includeResult = true)
    {
        if (world.BoardBattle is { Phase: BoardBattlePhase.Active } battle &&
            battle.Fighters.Any(fighter => fighter.ActorId == actorId))
            return $"\n目前行動：交戰中｜第 {battle.Round} 回合";

        var actions = world.Time?.ActionRuntime?.Actions.Values;
        var action = actions?.Where(item => item.WorkerId == actorId && (includeResult || item.Phase == ActionPhase.Running))
            .MaxBy(item => (item.Phase == ActionPhase.Running, item.Transitions.LastOrDefault()?.AtSeconds ?? item.StartedAt));
        if (action is null) return "";
        var activity = action.Kind switch
        {
            ActionKind.Travel => "旅行",
            ActionKind.Rest => "休息",
            ActionKind.Gather or ActionKind.SectGather or ActionKind.GatherWildFood => "採集",
            ActionKind.CraftLifeItem or ActionKind.SectBrew => "製作",
            ActionKind.PlantDemoCrop or ActionKind.HarvestDemoCrop => "農務",
            ActionKind.TrainMortalAttribute or ActionKind.MeditateQi or ActionKind.Cultivate => "修練",
            ActionKind.ConstructBuilding => "施工",
            ActionKind.RepairEquipment => "修理",
            ActionKind.MedicalTreatment or ActionKind.TreatSevereInjury => "治療",
            _ => "生活行動"
        };
        return action.Phase switch
        {
            ActionPhase.Running => $"\n目前行動：{activity}" +
                (action.TotalSegments > 1 ? $" {action.CompletedSegments}/{action.TotalSegments}" : ""),
            ActionPhase.Completed => $"\n最近結果：{activity}已完成",
            ActionPhase.Interrupted or ActionPhase.Cancelled => $"\n最近結果：{activity}已中止",
            ActionPhase.Failed => $"\n最近結果：{activity}未完成",
            _ => ""
        };
    }

    private static string FormatGameList(IEnumerable<string> entries, string empty)
    {
        var text = string.Join("\n", entries);
        return text.Length == 0 ? empty : text;
    }
}
