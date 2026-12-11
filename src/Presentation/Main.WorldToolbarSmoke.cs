using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private async void VerifyWorldToolbar(Container toolbar, DisplaySettingsButton settings)
    {
        try
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(role => role.Id == "wanderer");
            StartPlayableDemo("工具列驗收", 73419, role);
            if (playableDemoMenu?.Visible != false)
                throw new InvalidOperationException("正常新局未進入世界。");

            var controls = toolbar.GetChildren().OfType<Button>().ToArray();
            if (controls.Length != 11)
                throw new InvalidOperationException($"工具列按鈕數量為 {controls.Length}，預期 11。");

            foreach (int percentage in new[] { 100, 125, 150, 75, 100 })
            {
                settings.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, (long)percentage);
                // Containers sort nested controls after the viewport changes size.
                for (int frame = 0; frame < 3; frame++)
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                var bounds = GetViewport().GetVisibleRect();
                var outside = controls.Where(button => !button.IsVisibleInTree() ||
                    !bounds.Grow(1).Encloses(button.GetGlobalRect())).ToArray();
                if (outside.Length != 0)
                    throw new InvalidOperationException($"{percentage}% {bounds.Size}，主工具列裁切：{string.Join("、", outside.Select(button => button.Text))}");
                int rows = controls.Select(button => Mathf.RoundToInt(button.GlobalPosition.Y)).Distinct().Count();
                GD.Print($"WORLD_TOOLBAR_SCALE_PASS scale={percentage} size={bounds.Size} controls={controls.Length} rows={rows}");
                if (percentage == 150)
                {
                    await VerifySavePickerBounds(controls.Single(button => button.Text == "選取存檔…"), "world");
                    await VerifyObserverWindowBounds(controls);
                    await VerifyMarketOrderWindowBounds();
                }
            }

            long before = engine.WorldTimeSeconds!.Value;
            waitOneButton.EmitSignal(BaseButton.SignalName.Pressed);
            if (engine.WorldTimeSeconds <= before)
                throw new InvalidOperationException("工具列的前進一步未經既有入口推進。");

            playableDemoMenu.Show();
            var menuSettings = playableDemoMenu.FindChildren("*", "MenuButton", true, false).OfType<DisplaySettingsButton>().Single();
            menuSettings.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 150L);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var menuLoad = playableDemoMenu.FindChildren("*", "Button", true, false).OfType<Button>()
                .Single(button => button.Text == "讀取存檔…");
            await VerifySavePickerBounds(menuLoad, "startup");
            GD.Print("WORLD_TOOLBAR_LAYOUT_PASS");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    private async Task VerifySavePickerBounds(Button entry, string source)
    {
        entry.EmitSignal(BaseButton.SignalName.Pressed);
        for (int frame = 0; frame < 3; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

        var viewport = GetViewport().GetVisibleRect();
        var window = new Rect2(savePicker.Position, savePicker.Size);
        var preview = savePicker.FindChildren("*", "Button", true, false).OfType<Button>()
            .Single(button => button.Text == "預覽所選世界");
        var open = savePicker.GetOkButton();
        foreach (var button in new[] { preview, open })
        {
            var rect = button.GetGlobalRect();
            rect.Position += window.Position;
            if (!button.IsVisibleInTree() || !window.Grow(1).Encloses(rect) || !viewport.Grow(1).Encloses(rect))
                throw new InvalidOperationException($"{source}：選檔視窗的「{button.Text}」超出操作範圍。");
        }
        if (!viewport.Grow(1).Encloses(DecoratedWindowBounds(savePicker)))
            throw new InvalidOperationException($"{source}：選檔視窗超出畫面。");
        GD.Print($"SAVE_PICKER_LAYOUT_PASS source={source} viewport={viewport.Size} dialog={window}");
        savePicker.Hide();
    }

    private async Task VerifyObserverWindowBounds(Button[] controls)
    {
        var viewport = GetViewport().GetVisibleRect();
        var windows = new (string Source, Window Window, Action Open)[]
        {
            ("attributes", characterAttributes, () => Press("角色完整屬性")),
            ("journal", characterJournal, () => Press("角色紀錄視窗")),
            ("settlement", settlementWindow, OpenSettlementManagement)
        };
        var clipped = new List<string>();
        foreach (var (source, window, open) in windows)
        {
            open();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var rect = new Rect2(window.Position, window.Size);
            bool fits = window.Visible && viewport.Grow(1).Encloses(DecoratedWindowBounds(window));
            GD.Print($"WORLD_POPUP_BOUNDS source={source} viewport={viewport.Size} window={rect} fits={fits}");
            if (!fits) clipped.Add(source);
            window.EmitSignal(Window.SignalName.CloseRequested);
            if (window.Visible) throw new InvalidOperationException($"視窗 {source} 無法關閉。");
        }
        if (clipped.Count != 0)
            throw new InvalidOperationException($"視窗超出畫面：{string.Join(", ", clipped)}");
        GD.Print("WORLD_POPUP_LAYOUT_PASS");

        void Press(string text) => controls.Single(button => button.Text == text).EmitSignal(BaseButton.SignalName.Pressed);
    }

    private async Task VerifyMarketOrderWindowBounds()
    {
        OpenMarketOrderWindow();
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        var window = marketOrderWindow!;
        var viewport = GetViewport().GetVisibleRect();
        var contents = new Rect2(window.Position, window.Size);
        Control[] actions = [marketItem, marketOwner, marketQuantity, marketPrice, marketBuy, marketSell, marketOpenOrder, marketCancel];
        bool controlsVisible = actions.All(action => action.IsVisibleInTree() &&
            new Rect2(Vector2.Zero, window.Size).Grow(1).Encloses(action.GetGlobalRect()));
        GD.Print($"MARKET_DIALOG_BOUNDS viewport={viewport.Size} window={contents} controlsVisible={controlsVisible}");
        if (!window.Visible || !viewport.Grow(1).Encloses(DecoratedWindowBounds(window)) || !controlsVisible)
            throw new InvalidOperationException("區域訂單簿視窗或操作超出畫面。");
        window.EmitSignal(Window.SignalName.CloseRequested);
        if (window.Visible) throw new InvalidOperationException("區域訂單簿無法關閉。");
        GD.Print("MARKET_DIALOG_LAYOUT_PASS");
    }

    private static Rect2 DecoratedWindowBounds(Window window)
    {
        var title = new Vector2(0, window.GetThemeConstant("title_height"));
        return new Rect2((Vector2)window.Position - title, (Vector2)window.Size + title);
    }
}
