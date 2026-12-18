using System.Globalization;
using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private Control? playableDemoMenu;
    private Label playableDemoStatus = null!;
    private HBoxContainer playableDemoGuide = null!;
    private Label playableDemoGoal = null!;
    private Button playableDemoGuideButton = null!;
    private Button? resumeGameButton;

    private void AddPlayableDemoGuide(Container parent)
    {
        playableDemoGuide = new HBoxContainer { Visible = false };
        parent.AddChild(playableDemoGuide);
        playableDemoGoal = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        playableDemoGuide.AddChild(playableDemoGoal);
        playableDemoGuideButton = AddButton(playableDemoGuide, "前往起始指引", () =>
        {
            var world = engine.Snapshot();
            var role = world.Characters.FirstOrDefault(actor => actor.Id == world.ControlledCharacterId)?.DemoRole;
            if (role is not null) OpenPlayableDemoFirstGoal(role);
        });
    }

    private void RefreshPlayableDemoGuide(WorldState world)
    {
        var role = world.Characters.FirstOrDefault(actor => actor.Id == world.ControlledCharacterId)?.DemoRole;
        playableDemoGuide.Visible = !normalGame && role is not null;
        if (role is null) return;
        string text = $"{role.Name}｜{role.ActiveGoal}";
        if (role.Id == "physician")
        {
            var receipt = world.PaidServiceReceipts.LastOrDefault(item => item.Contract.ProviderId == world.ControlledCharacterId &&
                item.Contract.ServiceId is "medical" or "severe-injury");
            text += receipt switch
            {
                { Success: true } => $"｜最近療程已結算，收入 {receipt.Contract.Fee}",
                { Success: false } => "｜最近療程未完成，已退還費用",
                _ => "｜等候有治療需求的 NPC 委託"
            };
        }
        playableDemoGoal.Text = text;
    }

    private void OpenPlayableDemo(bool smoke)
    {
        paused = true;
        var layer = new CanvasLayer { Layer = 10 };
        AddChild(layer);
        var menu = new ColorRect { Color = new Color("#182422") };
        playableDemoMenu = menu;
        layer.AddChild(menu);
        menu.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var scroll = new ScrollContainer { FollowFocus = true };
        menu.AddChild(scroll);
        scroll.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var center = new CenterContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        scroll.AddChild(center);
        var form = new VBoxContainer { CustomMinimumSize = new Vector2(340, 0) };
        center.AddChild(form);
        var title = new Label { Text = "自主修仙世界 Demo" };
        title.AddThemeFontSizeOverride("font_size", 28);
        form.AddChild(title);
        var displaySettings = new DisplaySettingsButton();
        form.AddChild(displaySettings);
        if (OS.GetCmdlineUserArgs().Contains("--display-settings-smoke"))
            Callable.From(displaySettings.VerifyDisplaySettings).CallDeferred();
        var characterName = new LineEdit { PlaceholderText = "角色名稱", Text = "行者" };
        var seed = new LineEdit { PlaceholderText = "世界種子（自訂世界使用）" };
        form.AddChild(characterName);
        form.AddChild(seed);
        var roles = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath);
        if (OS.GetCmdlineUserArgs().Contains("--settlement-visibility-smoke"))
        {
            try
            {
                var sample=PlayableDemoScenario.Create("聚落訪客",73419,roles.Single(role=>role.Id=="wanderer"));
                var map=sample.HexMap!;
                int index=sample.Characters.FindIndex(actor=>actor.Id==sample.ControlledCharacterId);
                var player=sample.Characters[index];
                int witness=sample.Characters.FindIndex(c=>c.Id!=player.Id && c.MonsterKind==MonsterKind.None);
                var npc=sample.Characters[witness] with { RegionId=player.RegionId, HexPosition=player.HexPosition, DemoLocationId=player.DemoLocationId };
                sample.Characters[witness]=npc;
                characterAttributes.Refresh(sample,sample);
                characterAttributes.SelectActor(npc.Id);
                if (characterAttributes.SelectedActorId!=npc.Id || characterAttributes.DisplayText.Contains("財富權重"))
                    throw new InvalidOperationException("在場 NPC 觀察範圍錯誤");
                sample.Characters[witness]=npc with {RegionId="remote-visibility-fixture"};
                characterAttributes.Refresh(sample,sample);
                characterAttributes.SelectActor(npc.Id);
                if (characterAttributes.SelectedActorId!=player.Id || !characterAttributes.DisplayText.Contains("體力狀態"))
                    throw new InvalidOperationException("離開視野後角色清單未回到本人");
                var village=sample.Settlements.First(s=>!SceneSites.IsAt(map,player,map.Sites.Single(site=>site.Id==s.SiteId).Anchor));
                settlements.Refresh(sample);
                settlements.SelectSettlement(village.Id);
                if (settlements.SelectedSettlementId==village.Id) throw new InvalidOperationException("顯示了異地聚落");
                var location=map.Sites.Single(site=>site.Id==village.SiteId).Anchor;
                sample.Characters[index]=player with {HexPosition=location, RegionId=RegionGeometry.At(map,location)!.Id};
                settlements.Refresh(sample);
                if (settlements.SelectedSettlementId!=village.Id || !settlements.QueryText.Contains("已抵達") ||
                    settlements.QueryText.Contains("聚落累計收入") || settlements.DetailsText.Contains("居民現有錢財"))
                    throw new InvalidOperationException("當地訪客的聚落查詢範圍錯誤");
                sample.Characters[index]=player;
                settlements.Refresh(sample);
                if (settlements.SelectedSettlementId==village.Id) throw new InvalidOperationException("離場後仍顯示聚落即時資料");
                GD.Print("SETTLEMENT_VISIBILITY_PASS remote, visit, private accounts, departure");
                GetTree().Quit();
            }
            catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
            return;
        }
        if (OS.GetCmdlineUserArgs().Contains("--demo-performance"))
        {
            Callable.From(() => MeasureDemoPerformance(roles[0])).CallDeferred();
            return;
        }
        if (OS.GetCmdlineUserArgs().Contains("--demo-den-smoke"))
        {
            Callable.From(() => VerifyPlayableDen(roles.Single(role => role.Id == "wanderer"))).CallDeferred();
            return;
        }
        if (OS.GetCmdlineUserArgs().Contains("--demo-generation-smoke"))
        {
            try
            {
                var first = PlayableDemoScenario.Create("地圖驗收", 73419, roles[0]);
                var repeat = PlayableDemoScenario.Create("地圖驗收", 73419, roles[0]);
                var other = PlayableDemoScenario.Create("地圖驗收", 73420, roles[0]);
                var tiles = first.HexMap!.Tiles;
                var residents = first.Characters.Where(a => a.Id != first.ControlledCharacterId && a.MonsterKind == MonsterKind.None).ToArray();
                if (residents.Length is < 300 or > 500 || residents.Any(a => !first.Time!.EventDecisions!.Ready.ContainsKey(a.Id)) ||
                    first.HexMap.Regional!.Regions.Any(region => !residents.Any(actor => actor.RegionId == region.Id)))
                    throw new InvalidOperationException("Demo starting population or decision scheduling failed.");
                GD.Print($"DEMO_POPULATION_PASS residents={residents.Length}");
                if (tiles.Count != 4096 || tiles.Select(tile => tile.Coord).Distinct().Count() != 4096 ||
                    tiles.Any(tile => tile.Coord.Q is < 0 or >= 64 || tile.Coord.R is < 0 or >= 64) ||
                    WorldCodec.Digest(first) != WorldCodec.Digest(repeat) || tiles.SequenceEqual(other.HexMap!.Tiles))
                    throw new InvalidOperationException("Demo map coverage or seeded generation failed.");
                GD.Print("DEMO_GENERATION_PASS cells=4096 seeds=73419,73420");
                var simulation = new SimulationEngine(first);
                var replay = new SimulationEngine(repeat);
                long until = 12 * DiscreteTime.SecondsPerStep(first);
                simulation.AdvanceTo(until, autonomous: true);
                replay.AdvanceTo(until, autonomous: true);
                var advanced = simulation.Snapshot();
                int evaluated = advanced.Time!.EventDecisions!.Traces.Count(pair => pair.Value.Evaluated && pair.Key.StartsWith("demo-resident:", StringComparison.Ordinal));
                if (evaluated == 0 || advanced.Time.DiscreteEvents!.WorldTime != until ||
                    WorldCodec.Digest(advanced) != WorldCodec.Digest(replay.Snapshot()))
                    throw new InvalidOperationException($"Demo replay: evaluated={evaluated}, target={until}, progress={simulation.LastAdvance}, identical={WorldCodec.Digest(advanced) == WorldCodec.Digest(replay.Snapshot())}.");
                GD.Print($"DEMO_REPLAY_PASS seconds={until} evaluatedNewResidents={evaluated}");
                GetTree().Quit();
            }
            catch (Exception error)
            {
                GD.PushError(error.ToString());
                GetTree().Quit(1);
            }
            return;
        }
        if (roles.Length != 8 || roles.Select(role => role.Id).Distinct(StringComparer.Ordinal).Count() != roles.Length ||
            roles.Any(role => string.IsNullOrWhiteSpace(role.Id) || string.IsNullOrWhiteSpace(role.Name) ||
                              string.IsNullOrWhiteSpace(role.FirstGoal)))
            throw new InvalidDataException("Demo 身分設定須包含八組不同的識別碼、名稱和起始指引。");
        var rolePicker = new OptionButton();
        var goal = new Label { CustomMinimumSize = new(340, 0), AutowrapMode = TextServer.AutowrapMode.WordSmart };
        foreach (var role in roles) rolePicker.AddItem(role.Name);
        rolePicker.Select(0);
        rolePicker.ItemSelected += index => goal.Text = roles[(int)index].FirstGoal;
        goal.Text = roles[0].FirstGoal;
        form.AddChild(rolePicker);
        form.AddChild(goal);
        var appearances = DemoAppearanceCatalog.Options;
        var appearancePicker = new OptionButton { Name = "StartingAppearance", Visible = appearances.Count > 0 };
        var portrait = new TextureRect
        {
            Name = "StartingPortrait", CustomMinimumSize = new(0, 92),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
        };
        form.AddChild(new Label { Text = "外觀", Visible = appearances.Count > 0 });
        form.AddChild(appearancePicker);
        form.AddChild(portrait);
        foreach (var appearance in appearances)
            appearancePicker.AddItem(appearance.Name);
        string? SelectedAppearance() => appearances.ElementAtOrDefault(appearancePicker.Selected)?.Id;
        void UpdatePortrait()
        {
            portrait.Texture = DemoAppearanceCatalog.Portrait(SelectedAppearance());
            portrait.Visible = portrait.Texture is not null;
        }
        appearancePicker.ItemSelected += _ => UpdatePortrait();
        UpdatePortrait();
        var playerGoal = new LineEdit { PlaceholderText = "個人目標（選填）" };
        form.AddChild(playerGoal);
        DemoStartingRole SelectedRole() => roles[rolePicker.Selected] with
        {
            PlayerGoal = string.IsNullOrWhiteSpace(playerGoal.Text) ? null : playerGoal.Text.Trim()
        };
        var fixedWorld = AddButton(form, "新建固定世界", () => StartPlayableDemo(characterName.Text, null, SelectedRole(), SelectedAppearance()));
        if (normalGame)
        {
            resumeGameButton = AddButton(form, "繼續目前遊戲", () => menu.Hide());
            resumeGameButton.Hide();
        }
        var customWorld = AddButton(form, "新建自訂世界", () =>
        {
            if (ulong.TryParse(seed.Text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong value))
                StartPlayableDemo(characterName.Text, value, SelectedRole(), SelectedAppearance());
            else
                playableDemoStatus.Text = "世界種子須為有效的非負整數。";
        });
        AddButton(form, "讀取存檔…", () =>
        {
            savePicker.CurrentDir = ProjectSettings.GlobalizePath("user://saves");
            savePicker.PopupCentered(new Vector2I(800, 500));
        });
        AddButton(form, "離開", () => GetTree().Quit());
        playableDemoStatus = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        form.AddChild(playableDemoStatus);
        characterName.GrabFocus();
        if (smoke)
            Callable.From(() => PlayableDemoSmoke(characterName, seed, rolePicker, appearancePicker, portrait, playerGoal,
                roles, fixedWorld, customWorld)).CallDeferred();
        if (OS.GetCmdlineUserArgs().Contains("--normal-game-smoke"))
            Callable.From(() => VerifyNormalGame(fixedWorld, rolePicker, roles)).CallDeferred();
    }

    private void StartPlayableDemo(string characterName, ulong? seed, DemoStartingRole role, string? appearanceId = null)
    {
        if (string.IsNullOrWhiteSpace(characterName))
        {
            playableDemoStatus.Text = "請輸入角色名稱。";
            return;
        }

        try
        {
            var world = PlayableDemoScenario.Create(characterName.Trim(), seed, role, appearanceId: appearanceId);
            if (normalGame) ExplorationIntelligence.Enable(world, GameConfiguration.Find());
            var replacement = new SimulationEngine(world);
            if (normalGame)
            {
                replacement.SavePlayerStrategy(world.ControlledCharacterId, AutonomousPriority.Preset(role.PriorityFocus), null);
                replacement.SetPlayerAutonomy(true);
            }
            pump = new(replacement, TimeSpan.FromMilliseconds(250), autonomous: true);
            engine = replacement;
            hexMap.Canvas.ResetAvatarPosition();
            paused = !normalGame;
            lastSave = null;
            developer.ResetHistory();
            actors.Clear();
            foreach (var actor in world.Characters) actors.AddItem(actor.Name);
            OpenPlayableDemoFirstGoal(role);
            if (normalGame) hexMap.ResetObservation(world);
            playableDemoMenu!.Hide();
            notice.Text = normalGame ? "" : $"{role.Name}｜{role.ActiveGoal}";
            Render();
        }
        catch (Exception error)
        {
            playableDemoStatus.Text = "建立世界失敗：" + error.Message;
        }
    }

    private void VerifyPlayableDen(DemoStartingRole role)
    {
        try
        {
            StartPlayableDemo("秘境旅人",73419,role);
            var world = engine.Snapshot();
            var actor = world.Characters.Single(a=>a.Id==world.ControlledCharacterId);
            var wolf = world.Characters.Single(a=>a.MonsterKind==MonsterKind.Wolf);
            if (combatPanel.DetailsText.Contains(wolf.Name)) throw new InvalidOperationException("Remote wolf disclosed");
            foreach(var cell in HexNavigation.Path(world.HexMap!,actor.HexPosition!.Value,wolf.HexPosition!.Value)!)
            {
                hexMap.Select(cell);
                hexMap.Travel();
            }
            Render();
            if (!combatPanel.DetailsText.Contains(wolf.Name)) throw new InvalidOperationException("Local wolf missing");
            var targets = combatPanel.FindChildren("*","OptionButton",true,false).OfType<OptionButton>().Single();
            targets.Select(Enumerable.Range(0,targets.ItemCount).Single(i => targets.GetItemText(i)==wolf.Name));
            var tabs = (TabContainer)combatPanel.GetParent();
            tabs.CurrentTab = tabs.GetTabIdxFromControl(combatPanel);
            combatPanel.Command(ActionKind.Engage);
            if (tabs.CurrentTab != tabs.GetTabIdxFromControl(boardBattlePanel) ||
                engine.Snapshot().BoardBattle?.Phase != BoardBattlePhase.Active)
                throw new InvalidOperationException($"Engagement did not open live board: {notice.Text}; board={engine.Snapshot().BoardBattle?.Phase}, tab={tabs.CurrentTab}");
            SaveSqlite();
            var saved = engine.Snapshot();
            if (lastSave is null || !LoadFromPath(lastSave) || WorldCodec.Digest(saved)!=WorldCodec.Digest(engine.Snapshot()))
                throw new InvalidOperationException("Combat save did not restore");
            Render();
            var advance=boardBattlePanel.FindChildren("*","Button",true,false).OfType<Button>().Single(b=>b.Text=="觀看下一回合");
            if (!saved.BoardBattle!.PlayerAutoCombat || !advance.IsVisibleInTree() || advance.Disabled)
                throw new InvalidOperationException("戰後讀回缺少自動交戰或回合入口");
            if (boardBattlePanel.FindChildren("*","Button",true,false).OfType<Button>()
                    .Any(button=>button.IsVisibleInTree() && button.Text=="普攻") ||
                !boardBattlePanel.FindChildren("*","Label",true,false).OfType<Label>()
                    .Any(label=>label.IsVisibleInTree() && label.Text.Contains("目前可攻擊你的敵人："+wolf.Name)))
                throw new InvalidOperationException("棋盤未正確呈現當前威脅或仍顯示逐次普攻");
            advance.EmitSignal(BaseButton.SignalName.Pressed);
            var next=engine.Snapshot();
            if(next.BoardBattle!.Round!=saved.BoardBattle.Round+1 || !next.Events.Any(e=>e.Kind=="BoardAttacked" &&
                e.ActionId==saved.BoardBattle.Id && e.Detail.StartsWith(actor.Id+"->",StringComparison.Ordinal)))
                throw new InvalidOperationException("觀看回合未經自主交戰結算");
            GD.Print("DEMO_DEN_UI_PASS exploration, local target, battle board, SQLite, autonomous round");
            GetTree().Quit();
        }
        catch(Exception error){GD.PushError(error.ToString());GetTree().Quit(1);}
    }

    private void OpenPlayableDemoFirstGoal(DemoStartingRole role)
    {
        if (normalGame)
        {
            ShowHudPage(hexMap, refresh: false);
            return;
        }
        Control destination = role.Id switch
        {
            "mortal" => mortalCultivation,
            "disciple" => missionPanel,
            "sect-leader" => governancePanel,
            "merchant" => hexMap,
            "physician" or "pharmacist" or "smith" => lifeSkills,
            _ => hexMap
        };
        var tabs = (TabContainer)destination.GetParent();
        tabs.CurrentTab = tabs.GetTabIdxFromControl(destination);
    }

    private void PlayableDemoSmoke(LineEdit characterName, LineEdit seed, OptionButton rolePicker,
        OptionButton appearancePicker, TextureRect portrait, LineEdit playerGoal,
        DemoStartingRole[] roles, Button fixedWorld, Button customWorld)
    {
        try
        {
            for (int index = 0; index < roles.Length; index++)
            {
                var role = roles[index];
                rolePicker.Select(index);
                playableDemoMenu!.Show();
                seed.Text = "73419";
                customWorld.EmitSignal(BaseButton.SignalName.Pressed);
                var world = engine.Snapshot();
                var player = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
                var sect = world.Organizations.Single(org => org.Id == "sect");
                if (playableDemoMenu.Visible || world.HexMap?.Regional?.Seed != 73419 ||
                    player.DemoRole?.Id != role.Id || !playableDemoGoal.Text.Contains(role.FirstGoal) ||
                    player.Position != role.Position || player.TestProfession != role.Profession ||
                    player.Aspiration != role.Aspiration ||
                    (sect.LeaderId == player.Id) != (role.Position == OrganizationPosition.Leader) ||
                    (player.OrganizationId == sect.Id) != (role.Position != OrganizationPosition.None) ||
                    role.Stock?.Any(pair => Inventory.Balance(world, player.Id, pair.Key) < pair.Value) == true)
                    throw new InvalidOperationException($"Wrong opening state for {role.Id}.");
                GD.Print($"PLAYABLE_DEMO_ROLE_PASS {role.Id}");
                VerifyPlayableDemoFirstActivity(role, world);
            }
            rolePicker.Select(0);
            playableDemoMenu!.Show();
            seed.Text = "-1";
            customWorld.EmitSignal(BaseButton.SignalName.Pressed);
            if (!playableDemoMenu!.Visible || string.IsNullOrEmpty(playableDemoStatus.Text))
                throw new InvalidOperationException("Invalid seed closed the menu.");
            fixedWorld.EmitSignal(BaseButton.SignalName.Pressed);
            var fixedSnapshot = engine.Snapshot();
            if (playableDemoMenu.Visible ||
                fixedSnapshot.HexMap?.Regional?.Seed != RegionalWorldScenario.Create(characterName.Text).HexMap?.Regional?.Seed ||
                rolePicker.ItemCount != 8)
                throw new InvalidOperationException("Fixed world did not open.");
            playableDemoMenu.Show();
            rolePicker.Select(7);
            int appearanceIndex = DemoAppearanceCatalog.Options.ToList().FindIndex(appearance => appearance.Id == "wanderer_female");
            appearancePicker.Select(appearanceIndex);
            appearancePicker.EmitSignal(OptionButton.SignalName.ItemSelected, (long)appearanceIndex);
            const string femalePortrait = "res://assets/characters/portraits/wanderer_female_v01.png";
            if (portrait.Texture?.ResourcePath != femalePortrait)
                throw new InvalidOperationException("Appearance selection did not preview the matching portrait");
            playerGoal.Text = "修好第一件裝備";
            characterName.Text = "Demo 遊俠";
            const ulong customSeed = 73419;
            seed.Text = customSeed.ToString(CultureInfo.InvariantCulture);
            customWorld.EmitSignal(BaseButton.SignalName.Pressed);
            var created = engine.Snapshot();
            if (playableDemoMenu.Visible || created.HexMap?.Regional?.Seed != customSeed ||
                created.Characters.Single(actor => actor.Id == created.ControlledCharacterId) is not
                    { DemoRole.Id: "smith", DemoAppearanceId: "wanderer_female" } createdPlayer || createdPlayer.Name != characterName.Text ||
                createdPlayer.DemoRole.PlayerGoal != playerGoal.Text)
                throw new InvalidOperationException("Custom world lost the chosen seed or name.");
            void VerifySelectedAppearance()
            {
                var world = engine.Snapshot();
                characterAttributes.Refresh(world, engine);
                characterAttributes.SelectActor(world.ControlledCharacterId);
                var avatar = hexMap.Canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar");
                var frames = avatar.SpriteFrames;
                if (frames.GetFrameTexture("idle_down", 0) is not AtlasTexture
                    { Atlas.ResourcePath: "res://assets/characters/animations/wanderer_female_four_way_placeholder_v01.png" } ||
                    frames.GetFrameCount("walk_left") != 6 || characterAttributes.PortraitPath != femalePortrait)
                    throw new InvalidOperationException("The controlled actor's map sprite or detail portrait did not follow its saved appearance");
                var controlled = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
                var map = world.HexMap!;
                var nearby = world.Characters.First(actor => actor.Id != controlled.Id && actor.DemoAppearanceId is not null &&
                    actor.RegionId == controlled.RegionId && HexNavigation.Position(map, actor).DistanceTo(HexNavigation.Position(map, controlled)) <= 1);
                characterAttributes.SelectActor(nearby.Id);
                string? expectedPortrait = DemoAppearanceCatalog.Options.Single(option => option.Id == nearby.DemoAppearanceId).PortraitPath;
                if (characterAttributes.SelectedActorId != nearby.Id || characterAttributes.PortraitPath != expectedPortrait ||
                    engine.Snapshot().ControlledCharacterId != controlled.Id)
                    throw new InvalidOperationException("The visible NPC portrait did not follow its saved appearance and observation permissions");
                characterAttributes.SelectActor(controlled.Id);
            }
            VerifySelectedAppearance();
            Save();
            string path = lastSave ?? throw new InvalidOperationException("New save was not written.");
            playableDemoMenu.Show();
            savePicker.EmitSignal(FileDialog.SignalName.FileSelected, path);
            if (playableDemoMenu.Visible || WorldCodec.Digest(created) != WorldCodec.Digest(engine.Snapshot()))
                throw new InvalidOperationException("Continuing did not restore the JSON world.");
            VerifySelectedAppearance();
            lastSave = null;
            SaveSqlite();
            string sqlite = lastSave ?? throw new InvalidOperationException("SQLite save was not written.");
            playableDemoMenu.Show();
            savePicker.EmitSignal(FileDialog.SignalName.FileSelected, sqlite + ".missing.json");
            if (!playableDemoMenu.Visible || !playableDemoStatus.Text.StartsWith("讀檔失敗") ||
                WorldCodec.Digest(created) != WorldCodec.Digest(engine.Snapshot()))
                throw new InvalidOperationException("A failed load affected the current world or menu.");
            savePicker.EmitSignal(FileDialog.SignalName.FileSelected, sqlite);
            if (playableDemoMenu.Visible || !notice.Text.Contains(createdPlayer.DemoRole.Name) ||
                !playableDemoGuide.Visible || !playableDemoGoal.Text.Contains(playerGoal.Text) ||
                WorldCodec.Digest(created) != WorldCodec.Digest(engine.Snapshot()))
                throw new InvalidOperationException("Continuing did not restore the SQLite world.");
            VerifySelectedAppearance();
            var tabs = (TabContainer)hexMap.GetParent();
            tabs.CurrentTab = tabs.GetTabIdxFromControl(hexMap);
            playableDemoGuideButton.EmitSignal(BaseButton.SignalName.Pressed);
            if (tabs.CurrentTab != tabs.GetTabIdxFromControl(lifeSkills))
                throw new InvalidOperationException("The starting guide did not open the smith's life skills.");
            StartNewSave();
            var restarted = engine.Snapshot();
            var restartRole = restarted.Characters.Single(actor => actor.Id == restarted.ControlledCharacterId).DemoRole;
            if (lastSave == sqlite || restartRole?.Id != "smith" || restartRole.PlayerGoal != createdPlayer.DemoRole.PlayerGoal ||
                restarted.HexMap?.Regional?.Seed != customSeed || restarted.HexMap.Tiles.Count != 4096 ||
                restarted.HexMap.Ecology?.Populations.Count != 1 || restarted.Clock.Tick != 0)
                throw new InvalidOperationException("New-save command did not recreate the playable world");
            if (restarted.Characters.Single(actor => actor.Id == restarted.ControlledCharacterId).DemoAppearanceId != "wanderer_female")
                throw new InvalidOperationException("Recreating the same scenario lost the selected appearance");
            VerifySelectedAppearance();
            GD.Print("PLAYABLE_DEMO_APPEARANCE_PASS preview=true four_way=true portrait=true json=true sqlite=true restart=true");
            GD.Print("PLAYABLE_DEMO_NPC_PORTRAIT_PASS visible=true persisted=true same_controlled_actor=true");
            GD.Print("PLAYABLE_DEMO_ENTRY_SMOKE_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void VerifyPlayableDemoFirstActivity(DemoStartingRole role, WorldState opening)
    {
        if (role.Id == "mortal")
        {
            mortalCultivation.Repetitions = 1;
            mortalCultivation.Request(false);
            var before = opening.Characters.Single(actor => actor.Id == opening.ControlledCharacterId);
            var after = engine.Snapshot().Characters.Single(actor => actor.Id == opening.ControlledCharacterId);
            if (after.MortalCultivation!.Experience.Values.Sum() <= before.MortalCultivation!.Experience.Values.Sum())
                throw new InvalidOperationException($"Mortal training did not advance: {notice.Text}");
        }
        else if (role.Id is "pharmacist" or "smith")
        {
            string recipe = role.Id == "pharmacist" ? "ointment" : "iron-sword";
            lifeSkills.SelectRecipe(recipe);
            lifeSkills.Command(ActionKind.CraftLifeItem);
            var after = engine.Snapshot();
            var beforePlayer = opening.Characters.Single(actor => actor.Id == opening.ControlledCharacterId);
            var afterPlayer = after.Characters.Single(actor => actor.Id == opening.ControlledCharacterId);
            var beforeSkills = beforePlayer.LifeSkills ?? new();
            var afterSkills = afterPlayer.LifeSkills ?? new();
            bool progressed = role.Id == "pharmacist"
                ? afterSkills.PharmacyExperience > beforeSkills.PharmacyExperience &&
                  Inventory.Balance(after, afterPlayer.Id, recipe) > Inventory.Balance(opening, beforePlayer.Id, recipe)
                : afterSkills.SmithingExperience > beforeSkills.SmithingExperience &&
                  after.LifeSystem!.Equipment.Count > opening.LifeSystem!.Equipment.Count;
            if (!progressed) throw new InvalidOperationException($"{role.Id} recipe did not complete: {notice.Text}");
        }
        else if (role.Id is "wanderer" or "merchant")
        {
            var tabs = hexMap.GetParent<TabContainer>();
            tabs.CurrentTab = tabs.GetTabIdxFromControl(hexMap);
            hexMap.Refresh(opening);
            var destination = opening.HexMap!.Regional!.Regions[1];
            var arrived = opening.Characters.Single(actor => actor.Id == opening.ControlledCharacterId);
            var route = HexNavigation.Path(opening.HexMap, arrived.HexPosition!.Value, destination.Town)
                ?? throw new InvalidOperationException("Missing cross-region route");
            if (hexMap.Canvas.KnownCells?.Contains(destination.Town) != false)
                throw new InvalidOperationException("Normal map disclosed a remote town");
            var itinerary = new List<HexCoord>();
            var origin = arrived.HexPosition.Value;
            var checkedAxes = new HashSet<bool>();
            foreach (var next in route)
            {
                itinerary.Add(next);
                if (role.Id == "wanderer" && checkedAxes.Add(origin.R == next.R))
                {
                    itinerary.Add(origin);
                    itinerary.Add(next);
                }
                origin = next;
            }
            var observedFacing = new HashSet<string>();
            foreach (var cell in itinerary)
            {
                var before = engine.Snapshot();
                int ap = before.Time!.Budgets.Single(b => b.ActorId == arrived.Id).Remaining;
                var from = arrived.HexPosition!.Value;
                int staminaCost = StaminaCalculator.Cost(before, arrived, ActionKind.Travel, before.StaminaRules!) +
                    HexNavigation.CrossingStamina(before.HexMap!, from, cell);
                if (ap < HexNavigation.StepCost(before.HexMap!, from, before.HexMap!.Tiles.Single(t => t.Coord == cell)) ||
                    arrived.Stamina!.Current < staminaCost)
                    SubmitTracked(new("demo-route-rest:" + before.NextSequence, arrived.Id, arrived.Id, "stamina", 1, 0,
                        DecisionSource.Player, ActionKind.Rest));
                hexMap.Select(cell);
                hexMap.Travel();
                var midway = engine.Snapshot();
                arrived = midway.Characters.Single(actor => actor.Id == arrived.Id);
                if (arrived.HexPosition != cell)
                    throw new InvalidOperationException($"Travel to visible neighbor {cell} failed: {notice.Text}");
                Render(visiblePanelsOnly: true);
                var sprite = hexMap.Canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar");
                var previous = before.Characters.Single(actor => actor.Id == arrived.Id).HexPosition!.Value;
                string facing = cell.R == previous.R ? (cell.Q > previous.Q ? "right" : "left")
                    : (cell.R > previous.R ? "down" : "up");
                if (!sprite.Visible || sprite.Animation.ToString() != "walk_" + facing)
                    throw new InvalidOperationException($"Expected walk_{facing}, observed {sprite.Animation}.");
                hexMap.Canvas._Process(1);
                if (sprite.Animation.ToString() != "idle_" + facing ||
                    sprite.Position.DistanceTo(hexMap.Canvas.PlayerScreenPosition) > .1f)
                    throw new InvalidOperationException("Map avatar did not stop on the destination hex.");
                GD.Print($"D09_MAP_AVATAR_PASS {role.Id} {previous} -> {cell} idle_{facing}");
                observedFacing.Add(facing);
                if (cell != route[0]) continue;
                SaveSqlite();
                if (lastSave is null || !LoadFromPath(lastSave) || WorldCodec.Digest(midway) != WorldCodec.Digest(engine.Snapshot()))
                    throw new InvalidOperationException("The in-transit save lost world state.");
                Render();
                if (sprite.Animation.ToString() != "idle_down" || hexMap.Canvas.IsProcessing() ||
                    sprite.Position.DistanceTo(hexMap.Canvas.PlayerScreenPosition) > .1f)
                    throw new InvalidOperationException("Loading retained travel animation or the previous position.");
            }
            if (arrived.RegionId != destination.Id || arrived.HexPosition != destination.Town)
                throw new InvalidOperationException($"{role.Id} did not arrive in {destination.Id}: {notice.Text}");
            if (role.Id == "wanderer" && observedFacing.Count != 4)
                throw new InvalidOperationException("The route did not exercise all four map avatar directions.");
            if (role.Id == "merchant")
            {
                OpenMarketOrderWindow();
                if (marketBuy.Disabled || !marketBook.Text.StartsWith(destination.Id + "｜", StringComparison.Ordinal))
                    throw new InvalidOperationException("The merchant could not access the destination's market.");
                string crystal = MarketOrders.SpiritStoneResource(engine.Snapshot())!;
                int crystalIndex = Array.IndexOf(marketItems,crystal);
                if (crystalIndex < 0) throw new InvalidOperationException("Spirit stone missing from local market");
                marketItem.Select(crystalIndex);
                marketItem.EmitSignal(OptionButton.SignalName.ItemSelected,(long)crystalIndex);
                if (!marketBook.Text.Contains("尚無本地成交")) throw new InvalidOperationException("Untraded currency displayed a rate");
                marketItem.Select(Array.IndexOf(marketItems, "herb"));
                marketPrice.Text = "1";
                marketBuy.EmitSignal(BaseButton.SignalName.Pressed);
                if (!engine.Snapshot().Time!.MarketOrders!.Orders.Values.Any(order => order.Phase == MarketOrderPhase.Open))
                    throw new InvalidOperationException($"The merchant's buy order was not opened: {notice.Text}");
                marketOrderWindow!.Hide();
            }
        }
        else if (role.Id == "sect-leader")
        {
            missionPanel.Publish();
            if (engine.Snapshot().Missions.Count <= opening.Missions.Count)
                throw new InvalidOperationException($"The sect leader did not publish an assignment: {notice.Text}");
        }
        else if (role.Id == "disciple")
        {
            var mission = opening.Missions.Single(item => item.Id == "demo-starter-herbs");
            if (Inventory.Balance(opening, "$mission:" + mission.Id, "spirit-stone") != mission.ReservedBudget)
                throw new InvalidOperationException("The starter assignment was not funded by the sect.");
            missionPanel.Respond(ActionKind.AcceptMission);
            var accepted = engine.Snapshot();
            if (!accepted.Missions.Single(item => item.Id == mission.Id).Participants.Contains(opening.ControlledCharacterId))
                throw new InvalidOperationException($"The disciple did not accept the assignment: {notice.Text}");
            Render();
            missionPanel.Respond(ActionKind.DeliverMission);
            if (!engine.Snapshot().Deliveries.Any(delivery => delivery.MissionId == mission.Id &&
                delivery.ActorId == opening.ControlledCharacterId))
                throw new InvalidOperationException($"The disciple did not deliver the assignment: {notice.Text}");
        }
        else if (role.Id == "physician")
        {
            VerifyPlayableDemoMedicalSettlement(opening);
            for (int turn = 0; turn < 20 && !engine.Snapshot().PaidServiceReceipts.Any(receipt =>
                receipt.Success && receipt.Contract.ProviderId == opening.ControlledCharacterId &&
                receipt.Contract.ServiceId == "medical"); turn++)
                StepTicks(1);
            if (!engine.Snapshot().PaidServiceReceipts.Any(receipt => receipt.Success &&
                receipt.Contract.ProviderId == opening.ControlledCharacterId && receipt.Contract.ServiceId == "medical"))
                throw new InvalidOperationException("No autonomous medical settlement occurred during the opening.");
            GD.Print("PLAYABLE_DEMO_ROLE_ACTIVITY_PASS physician");
            return;
        }
        else return;

        Render();
        if (role.Id == "smith")
        {
            string digest = WorldCodec.Digest(engine.Snapshot());
            SaveSqlite();
            if (lastSave is null || !LoadFromPath(lastSave) || WorldCodec.Digest(engine.Snapshot()) != digest)
                throw new InvalidOperationException("The smith's activity result did not survive saving and loading.");
        }
        GD.Print($"PLAYABLE_DEMO_ROLE_ACTIVITY_PASS {role.Id}");
    }

    private void VerifyPlayableDemoMedicalSettlement(WorldState fixture)
    {
        var physician = fixture.Characters.Single(actor => actor.Id == fixture.ControlledCharacterId);
        var rules = fixture.PaidServiceRules!;
        long fee = rules.LaborFees["medical"] + rules.MaterialPrices["herb"] * fixture.LifeSkillRules!.TreatmentHerbs;
        int index = fixture.Characters.FindIndex(actor => actor.Id != physician.Id && !actor.Hostile &&
            actor.RegionId == physician.RegionId && Inventory.Balance(fixture, actor.Id, "spirit-stone") >= fee);
        if (index < 0) throw new InvalidOperationException("The medical settlement probe needs a funded patient.");
        var patient = fixture.Characters[index] with
        {
            Health = 50,
            SeverelyInjured = false,
            DemoLocationId = physician.DemoLocationId,
            HexPosition = physician.HexPosition
        };
        fixture.Characters[index] = patient;
        var probe = new SimulationEngine(fixture);
        var request = new ActionIntent("demo-probe-medical", patient.Id, physician.Id, "medical", 1, 0,
            DecisionSource.Npc, ActionKind.RequestLifeService, LimitPrice: fee, ServiceMaterials: ServiceMaterialSource.Provider);
        probe.Submit(request);
        var results = probe.Step();
        if (!results.Any(result => result.IntentId == request.Id && result.Accepted))
            throw new InvalidOperationException($"NPC medical request did not start: {string.Join(", ", results.Select(result => result.Reason))}");
        for (int tick = 0; tick < fixture.LifeSystem!.Options.TreatmentTicks; tick++)
            probe.Step();
        var settled = probe.Snapshot();
        if (settled.Characters.Single(actor => actor.Id == patient.Id).Health <= patient.Health ||
            !settled.Ledger.Any(entry => entry.ActionId == request.Id && entry.To == physician.Id &&
                entry.ResourceId == "spirit-stone" && entry.Quantity == fee && entry.Reason == "PaidServicePayment"))
            throw new InvalidOperationException("The medical service did not heal the patient and pay the physician.");
        RefreshPlayableDemoGuide(settled);
        if (!playableDemoGoal.Text.Contains($"收入 {fee}", StringComparison.Ordinal))
            throw new InvalidOperationException("The physician's guide did not display the settled fee.");
        GD.Print("PLAYABLE_DEMO_MEDICAL_FIXTURE_PASS");
    }
}
