using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private async void VerifyNormalGame(Button fixedWorld)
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
            Press(fixedWorld);
            await Layout();
            var initial = engine.Snapshot();
            if (playableDemoMenu!.Visible || paused || !initial.PlayerAutoSchedule || initial.HexMap is null ||
                initial.Characters.All(person => person.Id == initial.ControlledCharacterId) || !hexMap.IsVisibleInTree())
                throw new InvalidOperationException("正式新局沒有建立自主運作的世界。");
            var tabs = (TabContainer)hexMap.GetParent();
            CheckReachable(rate);
            CheckReachable(tabs.GetTabBar());
            CheckReachable(ControlButton("儲存進度"));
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

            tabs.CurrentTab = tabs.GetTabIdxFromControl(gameInventory.GetParent<Control>());
            await Layout();
            Render();
            if (!gameInventory.IsVisibleInTree() || string.IsNullOrWhiteSpace(gameInventory.Text))
                throw new InvalidOperationException("背包沒有呈現目前的存量。");
            tabs.CurrentTab = tabs.GetTabIdxFromControl(gameRelations.GetParent<Control>());
            await Layout();
            Render();
            if (!gameRelations.IsVisibleInTree() || string.IsNullOrWhiteSpace(gameRelations.Text))
                throw new InvalidOperationException("關係與勢力沒有呈現目前的資訊。");
            tabs.CurrentTab = tabs.GetTabIdxFromControl(hexMap);
            rate.Select(2);
            rate.EmitSignal(OptionButton.SignalName.ItemSelected, 2L);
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

            Press(ControlButton("暫停／繼續"));
            tabs.CurrentTab = tabs.GetTabIdxFromControl(journal);
            await Layout();
            if (!journal.DisplayText.Contains("新的一日開始") || !journal.DisplayText.Contains("修練完成"))
                throw new InvalidOperationException("世界事件介面沒有顯示經過的曆日與本人實際完成的修練。");
            tabs.CurrentTab = tabs.GetTabIdxFromControl(hexMap);
            Press(ControlButton("儲存進度"));
            var save = lastSave ?? throw new InvalidOperationException("正常遊戲沒有寫入存檔。");
            string saved = WorldCodec.Digest(engine.Snapshot());
            Press(ControlButton("讀取存檔…"));
            if (!savePicker.Visible) throw new InvalidOperationException("正常讀檔視窗沒有開啟。");
            savePicker.EmitSignal(FileDialog.SignalName.FileSelected, save);
            savePicker.Hide();
            if (!paused || saved != WorldCodec.Digest(engine.Snapshot()))
                throw new InvalidOperationException("讀檔後的世界狀態有差異。");
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            var picture = GetViewport().GetTexture().GetImage();
            if (picture.SavePng(ProjectSettings.GlobalizePath("user://normal-game.png")) != Error.Ok)
                throw new InvalidOperationException("正常遊戲畫面無法留存。");
            Press(ControlButton("暫停／繼續"));
            long reloaded = engine.WorldTimeSeconds ?? 0;
            for (int attempt = 0; attempt < 16 && engine.WorldTimeSeconds == reloaded; attempt++)
                await ToSignal(GetTree().CreateTimer(0.25), SceneTreeTimer.SignalName.Timeout);
            if (engine.WorldTimeSeconds <= reloaded) throw new InvalidOperationException("讀檔後時間沒有恢復運作。");
            GD.Print($"NORMAL_GAME_PASS viewport={GetViewportRect().Size} seconds={engine.WorldTimeSeconds} events={advanced.Events.Count - initial.Events.Count} ledger={advanced.Ledger.Count - initial.Ledger.Count}");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
