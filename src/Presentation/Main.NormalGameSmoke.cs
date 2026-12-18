using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private async void VerifyNormalGame(Button fixedWorld, OptionButton roles, DemoStartingRole[] startingRoles)
    {
        try
        {
            Button ControlButton(string text) => FindChildren("*", "Button", true, false)
                .OfType<Button>().Single(button => button.Text == text && button.IsVisibleInTree());
            void Press(Button button) => button.EmitSignal(BaseButton.SignalName.Pressed);
            async Task Layout()
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            void CheckReachable(Control control)
            {
                var rectangle = control.GetGlobalRect();
                if (!control.IsVisibleInTree() || !GetViewportRect().Encloses(rectangle))
                    throw new InvalidOperationException($"畫面控制超出顯示範圍 {control.Name}: {rectangle}");
            }

            await Layout();
            CheckReachable(fixedWorld);
            bool sceneCase = OS.GetCmdlineUserArgs().Contains("--ui-v1-scene-check");
            bool discipleCase = OS.GetCmdlineUserArgs().Contains("--ui-role-disciple");
            bool naturalBattleCase = OS.GetCmdlineUserArgs().Contains("--ui-natural-battle");
            bool intelligenceCase = OS.GetCmdlineUserArgs().Contains("--ui-intelligence");
            if (sceneCase)
                roles.Select(Array.FindIndex(startingRoles, role => role.Id == "sect-leader"));
            if (discipleCase)
                roles.Select(Array.FindIndex(startingRoles, role => role.Id == "disciple"));
            if (naturalBattleCase || intelligenceCase)
                roles.Select(Array.FindIndex(startingRoles, role => role.Id == "wanderer"));
            Press(fixedWorld);
            await Layout();
            var initial = engine.Snapshot();
            if (playableDemoMenu!.Visible || paused || !initial.PlayerAutoSchedule || initial.HexMap is null ||
                initial.Time?.SummarizeDecisionDetails != true ||
                initial.Characters.All(person => person.Id == initial.ControlledCharacterId) || !hexMap.IsVisibleInTree())
                throw new InvalidOperationException("正式新局沒有建立自主運作的世界。");
            Press(ControlButton("暫停"));
            var opening = engine.Snapshot();
            var origin = HexNavigation.Position(opening.HexMap!,
                opening.Characters.Single(person => person.Id == opening.ControlledCharacterId));
            var known = hexMap.Canvas.KnownCells ?? throw new InvalidOperationException("正式新局沒有可見範圍。");
            if (!opening.HexMap!.Tiles.Any(tile => origin.DistanceTo(tile.Coord) == 3) ||
                opening.HexMap.Tiles.Any(tile => known.Contains(tile.Coord) != (origin.DistanceTo(tile.Coord) <= 3)))
                throw new InvalidOperationException("正式新局地圖須揭露三格內的地塊，並遮蔽以外的地塊。");
            var town = opening.HexMap.Sites.Where(site => (site.Kind is SiteKind.Town or SiteKind.City) && known.Contains(site.Anchor))
                .OrderBy(site => origin.DistanceTo(site.Anchor)).ThenBy(site => site.Id, StringComparer.Ordinal).First();
            var townButton = hexMap.FindChild("NearestKnownTown", owned: false) as Button ??
                throw new InvalidOperationException("正式新局未顯示最近城鎮。");
            CheckReachable(townButton);
            var beforeTown = WorldCodec.Digest(opening);
            Press(townButton);
            if (townButton.Disabled || !townButton.Text.Contains(town.Name) || hexMap.Selection != town.Anchor ||
                beforeTown != WorldCodec.Digest(engine.Snapshot()))
                throw new InvalidOperationException($"最近城鎮定位須選取最近已知城鎮並保持世界狀態。預期 {town.Name} {town.Anchor}，" +
                    $"按鈕 {townButton.Text}／停用 {townButton.Disabled}／選取 {hexMap.Selection}，摘要相同 {beforeTown == WorldCodec.Digest(engine.Snapshot())}。");
            hexMap.ResetObservation(opening);
            Press(ControlButton("播放"));
            GD.Print($"NORMAL_MAP_DISCOVERY_PASS role={opening.Characters.Single(person => person.Id == opening.ControlledCharacterId).DemoRole?.Id} visible={known.Count} town={town.Name}");
            if (intelligenceCase)
            {
                await VerifyIntelligence(ControlButton, Press);
                GetTree().Quit();
                return;
            }
            if (naturalBattleCase)
            {
                await VerifyNaturalBattle(ControlButton, Press);
                GetTree().Quit();
                return;
            }
            if (discipleCase)
            {
                await VerifyDiscipleMission(ControlButton, Press);
                GetTree().Quit();
                return;
            }
            if (OS.GetCmdlineUserArgs().Contains("--ui-essence-check"))
            {
                await VerifyEssenceCycle(ControlButton, Press);
                GetTree().Quit();
                return;
            }
            if (sceneCase)
            {
                Press(ControlButton("暫停"));
                string before = WorldCodec.Digest(engine.Snapshot());
                Press(ControlButton("宗門"));
                await Layout();
                if (!hudOrganization.IsVisibleInTree() || !hudOrganization.Text.Contains("領地") ||
                    !hudOrganization.Text.Contains("互不侵犯協議") || before != WorldCodec.Digest(engine.Snapshot()))
                    throw new InvalidOperationException("正式宗門面板未顯示領地與協議，或觀察改動了世界。");
                Press(ControlButton("場景"));
                await Layout();
                if (!siteScene.IsVisibleInTree() || siteScene.ActiveSiteId is null)
                    throw new InvalidOperationException("宗門正常開局未能進入真實場景。");
                CheckReachable(ControlButton("設定"));
                CheckReachable(ControlButton("區域"));
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                if (GetViewport().GetTexture().GetImage().SavePng(ProjectSettings.GlobalizePath("user://scene-ui.png")) != Error.Ok)
                    throw new InvalidOperationException("無法保存場景視窗。");
                Press(ControlButton("區域"));
                if (!hexMap.IsVisibleInTree() || before != WorldCodec.Digest(engine.Snapshot()))
                    throw new InvalidOperationException("場景切換改變了正式局世界。");
                string organization = opening.Characters.Single(actor => actor.Id == opening.ControlledCharacterId).OrganizationId!;
                var currentPolicy = opening.OrganizationPolicies.Single(policy => policy.OrganizationId == organization);
                Press(ControlButton("治理政策"));
                await Layout();
                var openApplications = governancePanel.FindChildren("*", "CheckBox", true, false).OfType<CheckBox>()
                    .Single(check => check.Text.StartsWith("開放主動申請", StringComparison.Ordinal));
                if (!governancePanel.IsVisibleInTree() || openApplications.ButtonPressed != currentPolicy.OpenApplications)
                    throw new InvalidOperationException("宗主治理應顯示本宗門現行招募政策。");
                openApplications.ButtonPressed = !currentPolicy.OpenApplications;
                ulong applyDeadline = Time.GetTicksMsec() + 8_000;
                while (true)
                {
                    Press(ControlButton("套用政策"));
                    if (engine.Snapshot().OrganizationPolicies.Single(policy => policy.OrganizationId == organization).OpenApplications !=
                        currentPolicy.OpenApplications) break;
                    if (Time.GetTicksMsec() >= applyDeadline)
                        throw new InvalidOperationException($"正式治理政策沒有生效：{governancePanel.RewardStatus} {notice.Text}");
                    if (paused) Press(ControlButton("播放"));
                    await ToSignal(GetTree().CreateTimer(.5), SceneTreeTimer.SignalName.Timeout);
                    if (!paused) Press(ControlButton("暫停"));
                }
                GD.Print($"NORMAL_SECT_POLICY_PASS organization={organization} open_applications={openApplications.ButtonPressed}");
                GD.Print($"UI_SCENE_PASS role=sect-leader viewport={GetViewportRect().Size}");
                GetTree().Quit();
                return;
            }
            if (OS.GetCmdlineUserArgs().Contains("--ui-v1-rates"))
            {
                Press(ControlButton("暫停"));
                var speedsMeasured = new List<double>();
                foreach (int multiplier in new[] { 1, 2, 4 })
                {
                    Press(ControlButton($"{multiplier}×"));
                    long before = engine.WorldTimeSeconds ?? 0;
                    ulong started = Time.GetTicksMsec();
                    Press(ControlButton("播放"));
                    while (Time.GetTicksMsec() - started < 4_000)
                        await ToSignal(GetTree().CreateTimer(0.2), SceneTreeTimer.SignalName.Timeout);
                    Press(ControlButton("暫停"));
                    long seconds = (engine.WorldTimeSeconds ?? 0) - before;
                    ulong elapsed = Time.GetTicksMsec() - started;
                    speedsMeasured.Add(1000d * seconds / elapsed);
                    GD.Print($"UI_RATE multiplier={multiplier} wall_ms={elapsed} game_seconds={seconds}");
                }
                if (speedsMeasured[0] <= 0 || Math.Abs(speedsMeasured[1] / speedsMeasured[0] - 2) > .5 ||
                    Math.Abs(speedsMeasured[2] / speedsMeasured[0] - 4) > 1)
                    throw new InvalidOperationException("視窗等時觀察的世界時間倍率偏離預期。");
                GD.Print("UI_RATE_PASS");
                GetTree().Quit();
                return;
            }
            foreach (string button in new[] { "人物", "背包", "裝備", "功法", "仙廚", "自主策略", "任務", "關係", "宗門", "紀事", "設定",
                "暫停", "播放", "1×", "2×", "4×", "世界", "區域", "場景", "跟隨角色" })
                CheckReachable(ControlButton(button));
            var mapRect = hexMap.Canvas.GetGlobalRect();
            if (Math.Min(mapRect.End.Y, GetViewportRect().End.Y) - Math.Max(mapRect.Position.Y, 0) < 240)
                throw new InvalidOperationException($"目前視窗沒有足夠的地圖區域：{mapRect}");
            if (GetViewportRect().Size.Y >= 1080 && mapRect.Size.Y < 500)
                throw new InvalidOperationException($"大視窗的地圖未填滿可用高度：{mapRect}");
            if (FindChildren("*", "Button", true, false).OfType<Button>().Any(button => button.IsVisibleInTree() &&
                button.Text is "玩家採藥" or "旅行至選取地塊" or "重新建立選定情境"))
                throw new InvalidOperationException("正常介面露出直接操作或測試情境。");

            Press(ControlButton("自主策略"));
            var strategy = autonomousPrioritiesWindow ?? throw new InvalidOperationException("策略沒有開啟。");
            var level = strategy.FindChildren("AutonomyLevel*", "OptionButton", true, false)
                .OfType<OptionButton>().First();
            int changed = (level.Selected + 1) % level.ItemCount;
            level.Select(changed);
            Press(strategy.FindChildren("*", "Button", true, false).OfType<Button>().Single(button => button.Text == "儲存策略"));
            var actor = engine.Snapshot().Characters.Single(person => person.Id == initial.ControlledCharacterId);
            if (actor.AutonomousPriorities is not { } priorities ||
                !priorities.Any(item => level.Name.ToString() == "AutonomyLevel" + item.Category && item.Level == changed))
                throw new InvalidOperationException("策略沒有寫入角色。");

            Press(ControlButton("暫停"));
            var fixedTime = engine.WorldTimeSeconds;
            var beforeViews = WorldCodec.Digest(engine.Snapshot());
            Press(ControlButton("4×"));
            Press(ControlButton("世界"));
            Press(ControlButton("場景"));
            if (!hudScene.IsVisibleInTree() && !siteScene.IsVisibleInTree())
                throw new InvalidOperationException("場景入口未呈現可用場景或說明。");
            Press(ControlButton("區域"));
            Press(ControlButton("背包"));
            await Layout();
            Render();
            if (!gameInventory.IsVisibleInTree() || string.IsNullOrWhiteSpace(gameInventory.Text))
                throw new InvalidOperationException("背包沒有呈現目前的存量。");
            Press(ControlButton("關係"));
            await Layout();
            Render();
            if (!gameRelations.IsVisibleInTree() || string.IsNullOrWhiteSpace(gameRelations.Text))
                throw new InvalidOperationException("關係與勢力沒有呈現目前的資訊。");
            Press(ControlButton("區域"));
            if (!paused || speed != 4 || engine.WorldTimeSeconds != fixedTime ||
                beforeViews != WorldCodec.Digest(engine.Snapshot()))
                throw new InvalidOperationException("暫停期間切換視圖或速度改變了世界。");
            Press(ControlButton("播放"));
            long firstSecond = engine.WorldTimeSeconds ?? 0;
            long target = firstSecond + initial.Time!.ActionDriven!.MinutesPerDay!.Value * 60L;
            WorldState advanced = engine.Snapshot();
            for (int attempt = 0; attempt < 220; attempt++)
            {
                await ToSignal(GetTree().CreateTimer(0.25), SceneTreeTimer.SignalName.Timeout);
                advanced = engine.Snapshot();
                if (engine.WorldTimeSeconds >= target && advanced.Events.Count > initial.Events.Count &&
                    advanced.Ledger.Count > initial.Ledger.Count &&
                    advanced.Time!.EventDecisions!.Traces.Keys.Any(id => id != initial.ControlledCharacterId))
                    break;
                if (paused) throw new InvalidOperationException("正常世界提前停住：" + notice.Text);
            }
            if (engine.WorldTimeSeconds < target || advanced.Events.Count <= initial.Events.Count ||
                advanced.Ledger.Count <= initial.Ledger.Count ||
                !advanced.Time!.EventDecisions!.Traces.Keys.Any(id => id != initial.ControlledCharacterId))
                throw new InvalidOperationException($"正常世界缺少時間、NPC 決策、資產或事件變化。時間 {engine.WorldTimeSeconds}；事件 {initial.Events.Count}→{advanced.Events.Count}；帳本 {initial.Ledger.Count}→{advanced.Ledger.Count}");

            Press(ControlButton("暫停"));
            await Layout();
            if (!journal.DisplayText.Contains("新的一日開始") || !journal.DisplayText.Contains("修練完成"))
                throw new InvalidOperationException("世界事件介面沒有顯示經過的曆日與本人實際完成的修練。");
            Press(ControlButton("設定"));
            Press(ControlButton("儲存進度"));
            var save = lastSave ?? throw new InvalidOperationException("正常遊戲沒有寫入存檔。");
            string saved = WorldCodec.Digest(engine.Snapshot());
            Press(ControlButton("讀取存檔…"));
            if (!savePicker.Visible) throw new InvalidOperationException("正常讀檔視窗沒有開啟。");
            savePicker.EmitSignal(FileDialog.SignalName.FileSelected, save);
            savePicker.Hide();
            if (!paused || saved != WorldCodec.Digest(engine.Snapshot()))
                throw new InvalidOperationException("讀檔後的世界狀態有差異。");
            hudSettings.Hide();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            var picture = GetViewport().GetTexture().GetImage();
            if (picture.SavePng(ProjectSettings.GlobalizePath("user://normal-game.png")) != Error.Ok)
                throw new InvalidOperationException("正常遊戲畫面無法留存。");
            Press(ControlButton("播放"));
            long reloaded = engine.WorldTimeSeconds ?? 0;
            for (int attempt = 0; attempt < 16 && engine.WorldTimeSeconds == reloaded; attempt++)
                await ToSignal(GetTree().CreateTimer(0.25), SceneTreeTimer.SignalName.Timeout);
            if (engine.WorldTimeSeconds <= reloaded) throw new InvalidOperationException("讀檔後時間沒有恢復運作。");
            GD.Print($"NORMAL_GAME_PASS viewport={GetViewportRect().Size} seconds={engine.WorldTimeSeconds} events={advanced.Events.Count - initial.Events.Count} ledger={advanced.Ledger.Count - initial.Ledger.Count}");
            if (OS.GetCmdlineUserArgs().Contains("--ui-v1-endurance"))
            {
                ulong elapsedFrom = Time.GetTicksMsec();
                long worldFrom = engine.WorldTimeSeconds ?? 0;
                long previous = worldFrom;
                renderSamples = [];
                renderSnapshotSamples = [];
                for (int minute = 1; minute <= 10; minute++)
                {
                    while (Time.GetTicksMsec() - elapsedFrom < (ulong)minute * 60_000)
                    {
                        await ToSignal(GetTree().CreateTimer(1), SceneTreeTimer.SignalName.Timeout);
                        if (paused || speed != 4)
                            throw new InvalidOperationException("長跑中正常遊戲停止推進：" + notice.Text);
                    }
                    long current = engine.WorldTimeSeconds ?? 0;
                    if (current <= previous) throw new InvalidOperationException("長跑整分鐘未推進世界。");
                    previous = current;
                    Press(ControlButton("世界"));
                    Press(ControlButton("區域"));
                    GD.Print(FormattableString.Invariant($"UI_ENDURANCE minute={minute} wall_ms={Time.GetTicksMsec() - elapsedFrom} world_delta={current - worldFrom} renders={renderSamples.Count} render_ms={renderSamples.Sum():F2} snapshot_ms={renderSnapshotSamples.Sum():F2}"));
                    renderSamples.Clear();
                    renderSnapshotSamples.Clear();
                }
                Press(ControlButton("暫停"));
                Press(ControlButton("設定"));
                ulong saveStarted = Time.GetTicksMsec();
                Press(ControlButton("儲存進度"));
                ulong saveMs = Time.GetTicksMsec() - saveStarted;
                var finished = engine.Snapshot();
                string endDigest = WorldCodec.Digest(finished);
                if (finished.ExplorationIntelligence is { } intelligence)
                    GD.Print($"INT_ENDURANCE observations={intelligence.Observations.Count} people={intelligence.People.Count} " +
                        $"personal_refs={intelligence.People.Values.Sum(knowledge => knowledge.Count)} " +
                        $"town_refs={intelligence.Centers.Values.Sum(archive => archive.Count)} receipts={intelligence.Receipts.Count} " +
                        $"events={finished.Events.Count} ledger={finished.Ledger.Count}");
                long savedBytes = new FileInfo(lastSave!).Length;
                Press(ControlButton("讀取存檔…"));
                ulong loadStarted = Time.GetTicksMsec();
                savePicker.EmitSignal(FileDialog.SignalName.FileSelected, lastSave!);
                savePicker.Hide();
                ulong loadMs = Time.GetTicksMsec() - loadStarted;
                if (endDigest != WorldCodec.Digest(engine.Snapshot()))
                    throw new InvalidOperationException("長跑存檔未恢復相同世界。");
                GD.Print($"UI_ENDURANCE_PASS elapsed_ms={Time.GetTicksMsec() - elapsedFrom} world_delta={previous - worldFrom} sqlite_bytes={savedBytes} save_ms={saveMs} load_ms={loadMs}");
            }
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private async Task VerifyIntelligence(Func<string, Button> button, Action<Button> press)
    {
        press(button("暫停"));
        press(button("任務"));
        var opening = engine.Snapshot();
        string player = opening.ControlledCharacterId;
        var actor = opening.Characters.Single(person => person.Id == player);
        var center = ExplorationIntelligence.LocalCenter(opening, actor) ?? throw new InvalidOperationException("開局未到任務中心。");
        var target = ExplorationIntelligence.CommissionTarget(opening, center.Id) ?? throw new InvalidOperationException("城鎮未發布探索委託。");
        if (ExplorationIntelligence.Known(opening, player, target, IntelligenceField.Food) is not null)
            throw new InvalidOperationException("探索委託曝光未取得的糧食情報。");
        if (DemoSpiritField.AtCurrentPosition(opening, actor) is { } actualSpirit)
        {
            var at = actor.HexPosition!.Value;
            if (ExplorationIntelligence.Known(opening, player, at, IntelligenceField.Spirit) is not null)
                throw new InvalidOperationException("地圖視野公開了未調查的靈氣。");
            press(button("調查本站靈氣"));
            if (ExplorationIntelligence.Known(engine.Snapshot(), player, at, IntelligenceField.Spirit)?.Amount != actualSpirit.EffectiveLevel)
                throw new InvalidOperationException("正常介面未記錄本站靈氣觀察。");
        }
        press(button("承接探索委託"));
        if (!engine.Snapshot().ExplorationIntelligence!.Commissions.ContainsKey(player))
            throw new InvalidOperationException("正式 UI 承接探索委託失敗。" + notice.Text);
        press(button("4×"));
        press(button("播放"));

        IntelligenceReceipt? receipt = null;
        for (int attempt = 0; attempt < 160 && receipt is null; attempt++)
        {
            await ToSignal(GetTree().CreateTimer(.25), SceneTreeTimer.SignalName.Timeout);
            receipt = engine.Snapshot().ExplorationIntelligence!.Receipts.FirstOrDefault(row => row.ActorId == player && row.Commission);
        }
        if (receipt is null) throw new InvalidOperationException("正式新局沒有自行探索及返回回報。");
        press(button("暫停"));
        Render();
        var result = engine.Snapshot();
        if (result.Ledger.Count(row => row.ActionId == receipt.ActionId && row.From == center.OrganizationId && row.To == player &&
                row.ResourceId == "spirit-stone" && row.Quantity == receipt.Amount) != 1 ||
            !journal.DisplayText.Contains("已收受回報", StringComparison.Ordinal))
            throw new InvalidOperationException("探索回報未呈現紀事或正式的城鎮付款。");
        var search = intelligenceCenter.GetNodeOrNull<LineEdit>("PersonalIntelligenceSearch") ??
            intelligenceCenter.FindChild("PersonalIntelligenceSearch", true, false) as LineEdit ??
            throw new InvalidOperationException("本人情報搜尋未出現。");
        var facts = intelligenceCenter.GetNode<ItemList>("PersonalIntelligenceResults");
        search.Text = "hex:2147483647:2147483647";
        search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
        if (facts.ItemCount != 1 || facts.IsItemSelectable(0))
            throw new InvalidOperationException("本人情報搜尋從未知地圖取得結果。");
        search.Text = target.ToString();
        search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
        int match = Enumerable.Range(0, facts.ItemCount).First(index => facts.GetItemText(index).StartsWith(search.Text + "｜", StringComparison.Ordinal));
        facts.Select(match);
        facts.EmitSignal(ItemList.SignalName.ItemSelected, (long)match);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        if (GetViewport().GetTexture().GetImage().SavePng(ProjectSettings.GlobalizePath("user://intelligence.png")) != Error.Ok)
            throw new InvalidOperationException("無法保存任務中心視窗。");
        press(button("在地圖查看所選情報"));
        if (hexMap.Selection != target || !hexMap.IsVisibleInTree())
            throw new InvalidOperationException("本人情報未在正常地圖定位。");
        press(button("設定"));
        press(button("儲存進度"));
        string saved = WorldCodec.Digest(engine.Snapshot());
        press(button("讀取存檔…"));
        savePicker.EmitSignal(FileDialog.SignalName.FileSelected, lastSave!);
        savePicker.Hide();
        if (saved != WorldCodec.Digest(engine.Snapshot())) throw new InvalidOperationException("回報與獎勵未正確讀回。");
        GD.Print($"NORMAL_INTELLIGENCE_PASS center={center.Id} reward={receipt.Amount} elapsed={engine.WorldTimeSeconds}");
    }

    private async Task VerifyNaturalBattle(Func<string, Button> button, Action<Button> press)
    {
        press(button("暫停"));
        press(button("自主策略"));
        var strategy = autonomousPrioritiesWindow ?? throw new InvalidOperationException("無法開啟自主策略。");
        var combat = strategy.FindChild("AutonomyLevelCombat", true, false) as OptionButton ??
            throw new InvalidOperationException("自主策略沒有戰鬥優先級。");
        combat.Select(4);
        press(strategy.FindChildren("*", "Button", true, false).OfType<Button>().Single(item => item.Text == "儲存策略"));
        press(button("播放"));

        string? battleId = null;
        long? ended = null;
        int rounds = 0;
        ulong timeout = Time.GetTicksMsec() + 45_000;
        while (Time.GetTicksMsec() < timeout)
        {
            await ToSignal(GetTree().CreateTimer(.1), SceneTreeTimer.SignalName.Timeout);
            var world = engine.Snapshot();
            if (world.BoardBattle is { } battle && battle.Fighters.Any(fighter => fighter.ActorId == world.ControlledCharacterId))
            {
                if (battleId is null)
                {
                    battleId = battle.Id;
                    Render();
                    press(button("本人戰況"));
                    if (!boardBattlePanel.IsVisibleInTree() || !boardBattlePanel.ObservationOnly)
                        throw new InvalidOperationException("正常本人戰況未顯示自然發生的戰鬥。");
                }
                if (battle.Id == battleId && battle.Phase == BoardBattlePhase.Finished)
                {
                    ended ??= engine.WorldTimeSeconds;
                    rounds = battle.Round;
                }
            }
            if (ended is { } settledAt && engine.WorldTimeSeconds >= settledAt + 3600 && rounds > 0)
            {
                GD.Print($"NORMAL_NATURAL_BATTLE_PASS id={battleId} rounds={rounds} ended={ended} continued={engine.WorldTimeSeconds}");
                return;
            }
        }
        throw new InvalidOperationException($"正常開局戰鬥未完整結算或未恢復模擬，戰鬥 {battleId}，結束 {ended}，世界時間 {engine.WorldTimeSeconds}。");
    }

    private async Task VerifyEssenceCycle(Func<string, Button> button, Action<Button> press)
    {
        press(button("4×"));
        var start = engine.Snapshot();
        string actor = start.ControlledCharacterId;
        string prefix = actor + ":";
        WorldState world = start;
        bool Eat(WorldEvent entry) => entry.Kind == "FoodEaten" && entry.Detail.StartsWith(prefix, StringComparison.Ordinal);
        bool Train(WorldEvent entry) => entry.Kind == "TrainingEssenceSpent" && entry.Detail.StartsWith(prefix, StringComparison.Ordinal);
        for (int attempt = 0; attempt < 240 && !world.Events.Any(Eat); attempt++)
        {
            await ToSignal(GetTree().CreateTimer(.5), SceneTreeTimer.SignalName.Timeout);
            world = engine.Snapshot();
        }
        long meal = world.Events.FirstOrDefault(Eat)?.Sequence ?? throw new InvalidOperationException("正常新局未取得並食用補給。");
        for (int attempt = 0; attempt < 160 && !world.Events.Any(entry => Train(entry) && entry.Sequence > meal); attempt++)
        {
            await ToSignal(GetTree().CreateTimer(.5), SceneTreeTimer.SignalName.Timeout);
            world = engine.Snapshot();
        }
        if (!world.Events.Any(entry => Train(entry) && entry.Sequence < meal) ||
            !world.Events.Any(entry => Train(entry) && entry.Sequence > meal) ||
            !world.Ledger.Any(entry => entry.From == actor && entry.Reason == "FoodEaten") ||
            !world.Events.Any(entry => entry.Kind == "LifeCrafted" && entry.Detail == prefix + "herb-soup"))
            throw new InvalidOperationException("正常新局未形成修練、料理、食用與再修練的循環。");

        press(button("暫停"));
        press(button("仙廚"));
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!lifeSkills.IsVisibleInTree() || !lifeSkills.DisplayText.Contains("精元"))
            throw new InvalidOperationException("正常仙廚面板未呈現角色的實際精元。");
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        if (GetViewport().GetTexture().GetImage().SavePng(ProjectSettings.GlobalizePath("user://essence-ui.png")) != Error.Ok)
            throw new InvalidOperationException("無法保存正常仙廚面板畫面。");

        press(button("設定"));
        press(button("儲存進度"));
        string saved = WorldCodec.Digest(engine.Snapshot());
        press(button("讀取存檔…"));
        savePicker.EmitSignal(FileDialog.SignalName.FileSelected, lastSave!);
        savePicker.Hide();
        if (saved != WorldCodec.Digest(engine.Snapshot()))
            throw new InvalidOperationException("精元、食物或料理效果未正確讀回。");
        GD.Print($"NORMAL_ESSENCE_PASS world_seconds={engine.WorldTimeSeconds} own_training={world.Events.Count(Train)} own_meals={world.Events.Count(Eat)}");
    }

    private async Task VerifyDiscipleMission(Func<string, Button> button, Action<Button> press)
    {
        press(button("4×"));
        var world = engine.Snapshot();
        string actor = world.ControlledCharacterId;
        for (int attempt = 0; attempt < 160 && !world.Deliveries.Any(delivery => delivery.ActorId == actor); attempt++)
        {
            await ToSignal(GetTree().CreateTimer(.25), SceneTreeTimer.SignalName.Timeout);
            world = engine.Snapshot();
        }
        if (!world.Deliveries.Any(delivery => delivery.ActorId == actor && delivery.Quantity > 0) ||
            !world.Ledger.Any(entry => entry.To == actor && entry.Reason == "MissionPayment"))
            throw new InvalidOperationException("弟子正式新局未自主接單、交貨及領款。");
        press(button("暫停"));
        press(button("任務"));
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!hudMissions.IsVisibleInTree() || !journal.DisplayText.Contains("任務交付"))
            throw new InvalidOperationException("正式任務面板或紀事未呈現已完成的交付。");
        GD.Print($"NORMAL_DISCIPLE_PASS world_seconds={engine.WorldTimeSeconds} own_deliveries={world.Deliveries.Count(delivery => delivery.ActorId == actor)}");
    }
}
