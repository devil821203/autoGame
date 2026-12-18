using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private TextureRect hudPortrait = null!;
    private Label hudIdentity = null!, hudLocation = null!, hudActivity = null!, hudVitals = null!;
    private ProgressBar hudHealth = null!;
    private ProgressBar hudEssence = null!;
    private Label hudEssenceLabel = null!;
    private Button hudPause = null!, hudPlay = null!;
    private FoldableContainer hudMessages = null!;
    private TabContainer hudTabs = null!;
    private Label hudEquipment = null!, hudMissions = null!, hudOrganization = null!;
    private IntelligenceCenterPanel intelligenceCenter = null!;
    private Button hudGearPolicy = null!;
    private Button hudBattle = null!;
    private Button hudGovernance = null!;
    private KnownWorldOverview hudWorld = null!;
    private Label hudScene = null!;
    private Window hudSettings = null!;
    private string? hudAppearance;

    private void ConfigureGameHud(VBoxContainer root, HFlowContainer toolbar, TabContainer tabs)
    {
        ConfigureGameTabs(tabs);
        hudTabs = tabs;
        journal.Reparent(root, false);
        tabs.Reparent(root, false);
        tabs.TabsVisible = false;
        tabs.CustomMinimumSize = new(0, 260);
        foreach (Control child in root.GetChildren().OfType<Control>())
            child.Hide();

        var top = new HBoxContainer();
        root.AddChild(top);
        var person = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        top.AddChild(person);
        var portrait = new Button { CustomMinimumSize = new(66, 66), SizeFlagsVertical = SizeFlags.ShrinkBegin, TooltipText = "人物資訊" };
        portrait.Pressed += () => characterAttributes.PopupCentered();
        person.AddChild(portrait);
        hudPortrait = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = MouseFilterEnum.Ignore };
        portrait.AddChild(hudPortrait);
        hudPortrait.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var identity = new VBoxContainer { CustomMinimumSize = new(410, 0) };
        person.AddChild(identity);
        hudIdentity = new Label();
        hudIdentity.AddThemeFontSizeOverride("font_size", 21);
        identity.AddChild(hudIdentity);
        hudLocation = AddHudText(identity);
        hudActivity = AddHudText(identity);
        hudVitals = AddHudText(identity);
        hudHealth = new ProgressBar { MinValue = 0, MaxValue = 100, ShowPercentage = false, CustomMinimumSize = new(0, 7) };
        hudHealth.AddThemeStyleboxOverride("fill", new StyleBoxFlat { BgColor = new Color("#c76c64") });
        identity.AddChild(hudHealth);
        hudEssenceLabel = AddHudText(identity);
        hudEssence = new ProgressBar { ShowPercentage = false, CustomMinimumSize = new(0, 5), TooltipText = "精元" };
        hudEssence.AddThemeStyleboxOverride("fill", new StyleBoxFlat { BgColor = new Color("#d3b66e") });
        identity.AddChild(hudEssence);

        var time = new VBoxContainer { CustomMinimumSize = new(285, 0) };
        top.AddChild(time);
        status.Reparent(time, false);
        status.Show();
        var clockButtons = new HBoxContainer();
        time.AddChild(clockButtons);
        hudPause = AddButton(clockButtons, "暫停", () => { if (!paused) TogglePause(); });
        hudPlay = AddButton(clockButtons, "播放", () => { if (paused) TogglePause(); });
        var speeds = new ButtonGroup();
        foreach (int multiplier in new[] { 1, 2, 4 })
        {
            var button = AddButton(clockButtons, $"{multiplier}×", () => SetHudSpeed(multiplier));
            button.ToggleMode = true;
            button.ButtonGroup = speeds;
            button.SetPressedNoSignal(multiplier == 1);
        }

        var view = new ScrollContainer
        {
            CustomMinimumSize = new(0, 260),
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        root.AddChild(view);
        tabs.Reparent(view, false);
        tabs.SizeFlagsHorizontal = tabs.SizeFlagsVertical = SizeFlags.ExpandFill;
        tabs.Show();
        var lower = new HBoxContainer();
        root.AddChild(lower);
        hudMessages = new FoldableContainer { Title = "遊戲訊息", CustomMinimumSize = new(490, 0) };
        lower.AddChild(hudMessages);
        journal.Reparent(hudMessages, false);
        journal.Show();
        lower.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        var views = new VBoxContainer();
        lower.AddChild(views);
        var viewButtons = new HBoxContainer();
        views.AddChild(viewButtons);
        hudWorld = new KnownWorldOverview { Name = "世界總覽" };
        tabs.AddChild(hudWorld);
        hudWorld.RegionSelected += region =>
        {
            ShowHudPage(hexMap);
            hexMap.ChooseRegion(region);
        };
        hudScene = AddGameObservation(tabs, "場景資訊");
        AddButton(viewButtons, "世界", () => ShowHudPage(hudWorld));
        AddButton(viewButtons, "區域", () => ShowHudPage(hexMap));
        AddButton(viewButtons, "場景", OpenObservedScene);
        AddButton(viewButtons, "跟隨角色", () => { ShowHudPage(hexMap); hexMap.FocusControlledActor(); });
        var legend = new FoldableContainer { Title = "地圖圖例" };
        views.AddChild(legend);
        legend.AddChild(new Label { Text = "草：平原　林：森林　山：山地　水／海：水域\n砂：沙漠　橙框：選取　綠環：角色　藍線：旅程\n勢力內框　青：宗門　紫：幫派　紅：其他" });
        legend.Fold();
        var layers = new FoldableContainer { Title = "圖層與地圖工具" };
        views.AddChild(layers);
        hexMap.AttachHudLayers(layers);
        layers.Fold();

        var navigation = new HFlowContainer();
        root.AddChild(navigation);
        AddButton(navigation, "人物", () => characterAttributes.PopupCentered());
        AddButton(navigation, "背包", () => ShowHudPage(gameInventory.GetParent<Control>()));
        hudEquipment = AddGameObservation(tabs, "裝備");
        hudMissions = AddGameObservation(tabs, "任務");
        var missionPage = hudMissions.GetParent<Control>();
        var missionSections = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        missionPage.AddChild(missionSections);
        hudMissions.Reparent(missionSections);
        intelligenceCenter = new IntelligenceCenterPanel { ReadWorld = () => engine.Snapshot() };
        missionSections.AddChild(intelligenceCenter);
        intelligenceCenter.Requested += intent => { SubmitTracked(intent); Render(); };
        intelligenceCenter.Located += cell =>
        {
            if (hexMap.Locate(cell)) ShowHudPage(hexMap);
        };
        hudOrganization = AddGameObservation(tabs, "宗門");
        AddButton(navigation, "裝備", () => ShowHudPage(hudEquipment.GetParent<Control>()));
        hudGearPolicy = AddButton(navigation, "裝備鎖定", OpenEquipmentPolicy);
        AddButton(navigation, "功法", () => ShowHudPage(mortalCultivation));
        AddButton(navigation, "仙廚", () => ShowHudPage(lifeSkills));
        AddButton(navigation, "自主策略", OpenAutonomousPriorities);
        AddButton(navigation, "任務", () => ShowHudPage(missionPage));
        AddButton(navigation, "關係", () => ShowHudPage(gameRelations.GetParent<Control>()));
        AddButton(navigation, "宗門", () => ShowHudPage(hudOrganization.GetParent<Control>()));
        hudGovernance = AddButton(navigation, "治理政策", () =>
        {
            governancePanel.BeginPolicyEdit();
            ShowHudPage(governancePanel);
        });
        hudGovernance.Hide();
        hudBattle = AddButton(navigation, "本人戰況", () => ShowHudPage(boardBattlePanel));
        hudBattle.Hide();
        AddButton(navigation, "紀事", () => { ObserveCharacter(); characterJournal.PopupCentered(); });
        hudSettings = new Window { Title = "設定與存檔", Transient = true, Visible = false };
        AddChild(hudSettings);
        hudSettings.CloseRequested += hudSettings.Hide;
        toolbar.Reparent(hudSettings, false);
        toolbar.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        toolbar.Show();
        AddButton(navigation, "設定", () => hudSettings.PopupCentered(new Vector2I(490, 95)));
        foreach (var button in toolbar.GetChildren().OfType<Button>().Where(item => item.Text is "人物" or "人物紀錄" or "自主策略" or "暫停／繼續"))
            button.Hide();
        rate.Hide();
        root.MoveChild(notice, -1);
        notice.Show();
        ShowHudPage(hexMap, refresh: false);
    }

    private static Label AddHudText(Container parent)
    {
        var text = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        parent.AddChild(text);
        return text;
    }

    private void ShowHudPage(Control page, bool refresh = true)
    {
        if (hudTabs.GetCurrentTabControl() is Control old && old != page)
            hudTabs.SetTabHidden(hudTabs.GetTabIdxFromControl(old), true);
        int index = hudTabs.GetTabIdxFromControl(page);
        hudTabs.SetTabHidden(index, false);
        hudTabs.CurrentTab = index;
        if (refresh) Render();
    }

    private void SetHudSpeed(int multiplier)
    {
        speed = multiplier;
        foreach (var button in hudPause.GetParent().GetChildren().OfType<Button>())
            if (button.ToggleMode) button.SetPressedNoSignal(button.Text == $"{multiplier}×");
        Render();
    }

    public override void _UnhandledKeyInput(InputEvent input)
    {
        if (!normalGame || playableDemoMenu?.Visible != false ||
            input is not InputEventKey { Pressed: true, Echo: false } key ||
            GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit or SpinBox) return;
        switch (key.Keycode)
        {
            case Key.Space: TogglePause(); break;
            case Key.Key1: SetHudSpeed(1); break;
            case Key.Key2: SetHudSpeed(2); break;
            case Key.Key4: SetHudSpeed(4); break;
            case Key.Escape:
                if (hudTabs.GetCurrentTabControl() != hexMap) ShowHudPage(hexMap);
                else ConfirmReturnToGameMenu();
                break;
            default: return;
        }
        GetViewport().SetInputAsHandled();
    }

    private void OpenObservedScene()
    {
        var world = engine.Snapshot();
        var player = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
        var site = world.HexMap is { } map ? SceneSites.At(world, HexNavigation.Position(map, player))
            .FirstOrDefault(item => SceneSites.ShowsDedicatedScene(world, item.Id) && SceneSites.CanEnter(world, item)) : null;
        if (site is not null && siteScene.Enter(site.Id))
            ShowHudPage(siteScene);
        else
        {
            hudScene.Text = "此地沒有可進入的場景。";
            ShowHudPage(hudScene.GetParent<Control>());
        }
    }

    private void RefreshGameHud(WorldState world, CharacterState player)
    {
        var appearance = player.DemoAppearanceParts?.BaseAppearanceId ?? player.DemoAppearanceId;
        if (appearance != hudAppearance)
        {
            hudAppearance = appearance;
            hudPortrait.Texture = appearance is null ? null : DemoAppearanceCatalog.Portrait(appearance);
        }
        var training = player.MortalCultivation;
        hudIdentity.Text = training is null ? player.Name : $"{player.Name}　{(training.Stage == CultivationStage.Mortal ? "凡人" : "第一境")}";
        hudHealth.Value = player.Health;
        var vitals = new List<string> { $"生命 {player.Health}/100", $"修為 {player.Cultivation}" };
        if (player.Stamina is { } stamina && world.StaminaRules is { } rules)
            vitals.Add($"體力 {stamina.Current}/{rules.Maximum}");
        if (training?.DemoLife?.SpiritEnergy is decimal energy) vitals.Add($"神元 {energy:0.##}");
        if (training?.DemoLife?.TrueQi is decimal qi) vitals.Add($"真元 {qi:0.##}");
        if (DemoBreakthroughActions.Life(world, player) is { } life) vitals.Add($"壽元剩餘 {life.RemainingLife} 年");
        if (player.SeverelyInjured) vitals.Add("重傷");
        hudEssence.Visible = world.Time?.DemoEssence is not null;
        hudEssenceLabel.Visible = hudEssence.Visible;
        if (world.Time?.DemoEssence is { } essence)
        {
            hudEssenceLabel.Text = $"精元 {essence.Current(player)}/{essence.Maximum}　娛樂 {player.DemoEnjoyment}/100";
            hudEssence.MaxValue = essence.Maximum;
            hudEssence.Value = essence.Current(player);
        }
        hudVitals.Text = string.Join("　", vitals);
        hudLocation.Text = world.HexMap is { } map ? HexMapPanel.DescribePlace(world, HexNavigation.Position(map, player)) : "地點未知";
        var activity = GameActivity(world, player.Id);
        hudActivity.Text = activity.Length == 0 ? player.DemoRole?.ActiveGoal ?? "" : activity.Trim();
        status.Text = status.Text.Split('｜')[0] + $"\n{(paused ? "暫停" : "運作中")}　{speed}×";
        hudPause.Disabled = paused;
        hudPlay.Disabled = !paused || engine.RequiresControlSelection;

        RefreshGameObservations(world, player);
        if (hudEquipment.IsVisibleInTree())
        {
            var held = new List<(string Slot, string? Id)> { ("主手", player.CraftedWeaponId ?? player.EquippedWeaponId), ("防具", player.EquippedArmorId) };
            if (player.AdditionalEquipment is { } gear)
                held.AddRange(gear.Select(item => (item.Key.ToString(), (string?)item.Value)));
            hudEquipment.Text = FormatGameList(held.Where(item => item.Id is not null).Select(item =>
                $"{item.Slot}　{world.Items.FirstOrDefault(definition => definition.Id == item.Id)?.Name ?? item.Id}"), "目前沒有裝備。");
        }
        hudGearPolicy.Visible = hudEquipment.IsVisibleInTree();
        hudBattle.Visible = world.BoardBattle?.Fighters.Any(fighter => fighter.ActorId == player.Id) == true;
        hudGovernance.Visible = world.Organizations.Any(organization => organization.Id == player.OrganizationId &&
            organization.RegionId == player.RegionId && organization.LeaderId == player.Id);
        if (!hudGovernance.Visible && governancePanel.IsVisibleInTree()) ShowHudPage(hexMap, refresh: false);
        if (!hudBattle.Visible && boardBattlePanel.IsVisibleInTree())
            ShowHudPage(hexMap, refresh: false);
        if (hudMissions.IsVisibleInTree())
        {
            hudMissions.Text = FormatGameList(world.Missions.Where(mission => mission.IsAcceptedBy(player.Id))
                .Select(mission => $"{world.Items.FirstOrDefault(item => item.Id == mission.ResourceId)?.Name ?? mission.ResourceId}　{mission.Delivered}/{mission.Required}"), "目前沒有已接受的任務。");
            intelligenceCenter.Refresh(world, player);
        }
        if (hudOrganization.IsVisibleInTree())
        {
            var organization = world.Organizations.FirstOrDefault(item => item.Id == player.OrganizationId);
            hudOrganization.Text = organization is null ? "目前未加入宗門或組織。" :
                $"{organization.Name}\n{(player.Id == organization.LeaderId ? "首領" : "成員")}\n" +
                FormatGameList(world.HexMap?.Sites.Where(site => site.OrganizationId == organization.Id)
                    .Select(site => $"{SiteCourtyard.KindName(site.Kind)}　{site.Name}") ?? [], "目前沒有據點。");
            if (organization is not null)
            {
                long now = world.Time?.DiscreteEvents?.WorldTime ?? 0;
                var agreements = world.SocialOffers.Where(offer => offer.Status == SocialOfferStatus.Accepted)
                    .Select(offer => offer.NonAggression).OfType<NonAggressionTerms>()
                    .Where(terms => terms.SignedAt <= now && terms.EndsAt > now &&
                        (terms.ProposerOrganizationId == organization.Id || terms.RecipientOrganizationId == organization.Id))
                    .Select(terms =>
                    {
                        string other = terms.ProposerOrganizationId == organization.Id ? terms.RecipientOrganizationId : terms.ProposerOrganizationId;
                        string name = world.Organizations.FirstOrDefault(item => item.Id == other)?.Name ?? other;
                        return $"{name}｜互不侵犯剩 {terms.EndsAt - now} 世界秒";
                    });
                int held = world.HexMap?.Tiles.Count(tile => tile.LocalOrganizationId == organization.Id) ?? 0;
                hudOrganization.Text += $"\n領地 {held} 格\n\n" + FormatGameList(agreements, "目前沒有生效的互不侵犯協議。");
            }
        }
        if (hudWorld.IsVisibleInTree()) hudWorld.Refresh(world, player);
    }

    private void OpenEquipmentPolicy()
    {
        var session = engine;
        var world = session.Snapshot();
        var player = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
        var owned = world.LifeSystem?.Equipment.Where(item => Inventory.Balance(world, player.Id, item.Id) == 1).ToArray() ?? [];
        var dialog = new ConfirmationDialog { Title = "裝備鎖定", OkButtonText = "切換鎖定" };
        AddChild(dialog);
        var choices = new OptionButton();
        foreach (var item in owned)
            choices.AddItem($"{(EquipmentProtection.IsProtected(player, item.Id) ? "已鎖定" : "未鎖定")}　{world.Items.FirstOrDefault(definition => definition.Id == item.Id)?.Name ?? item.Id}");
        dialog.AddChild(choices);
        if (owned.Length == 0) dialog.DialogText = "目前沒有可鎖定的自有裝備。";
        dialog.GetOkButton().Disabled = owned.Length == 0;
        dialog.Confirmed += () =>
        {
            if (ReferenceEquals(session, engine) && choices.Selected >= 0)
            {
                string id = owned[choices.Selected].Id;
                notice.Text = session.SetPlayerEquipmentProtection(player.Id, id, !EquipmentProtection.IsProtected(player, id))
                    ?? "已更新裝備鎖定。";
            }
            dialog.QueueFree();
            Render();
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered(new Vector2I(380, 130));
    }
}
