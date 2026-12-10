using Godot;

namespace Cultivation.Presentation;

public partial class DisplaySettingsButton : MenuButton
{
    private static readonly int[] Percentages = [75, 100, 125, 150];
    private const int Fullscreen = 0;
    private const int Sound = 1;
    private DemoSoundscape? Soundscape => GetTree().GetFirstNodeInGroup(DemoSoundscape.GroupName) as DemoSoundscape;
    private const string PreviousMode = "cultivation_windowed_mode";

    public override void _Ready()
    {
        Text = "顯示設定";
        var menu = GetPopup();
        menu.AddCheckItem("全螢幕", Fullscreen);
        menu.AddSeparator();
        foreach (int percentage in Percentages)
            menu.AddRadioCheckItem($"介面縮放 {percentage}%", percentage);
        if (Soundscape is not null)
        {
            Text = "顯示與聲音設定";
            menu.AddSeparator();
            menu.AddCheckItem("遊戲聲音",Sound);
        }
        menu.AboutToPopup += RefreshChecks;
        menu.IdPressed += ApplySetting;
    }

    private void RefreshChecks()
    {
        var window = GetTree().Root;
        var menu = GetPopup();
        menu.SetItemChecked(menu.GetItemIndex(Fullscreen), IsFullscreen(window));
        if (Soundscape is {} sound) menu.SetItemChecked(menu.GetItemIndex(Sound),!sound.Muted);
        foreach (int percentage in Percentages)
            menu.SetItemChecked(menu.GetItemIndex(percentage),
                Mathf.IsEqualApprox(window.ContentScaleFactor, percentage / 100f));
    }

    private static bool IsFullscreen(Window window) =>
        window.Mode is Window.ModeEnum.Fullscreen or Window.ModeEnum.ExclusiveFullscreen;

    private void ApplySetting(long id)
    {
        if (id==Sound) { Soundscape?.ToggleMute(); return; }
        var window = GetTree().Root;
        if (id == Fullscreen)
        {
            if (IsFullscreen(window))
                window.Mode = (Window.ModeEnum)window.GetMeta(PreviousMode, (int)Window.ModeEnum.Windowed).AsInt32();
            else
            {
                window.SetMeta(PreviousMode, (int)window.Mode);
                window.Mode = Window.ModeEnum.Fullscreen;
            }
        }
        else if (Array.IndexOf(Percentages, (int)id) >= 0)
            window.ContentScaleFactor = id / 100f;
    }

    internal async void VerifyDisplaySettings()
    {
        try
        {
            var root = GetTree().Root;
            var menu = GetPopup();
            var normal = root.GetVisibleRect().Size;
            foreach (int percentage in new[] { 75, 125, 150, 100 })
            {
                menu.EmitSignal(PopupMenu.SignalName.IdPressed, (long)percentage);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                var size = root.GetVisibleRect().Size;
                if (size.DistanceTo(normal * (100f / percentage)) > 2 ||
                    !IsVisibleInTree() || !root.GetVisibleRect().Intersects(GetGlobalRect()))
                    throw new InvalidOperationException($"介面縮放 {percentage}% 超出可操作範圍：{size}");
                GD.Print($"DISPLAY_SCALE_PASS percent={percentage} logical={size}");
            }
            foreach (var expected in new[] { Window.ModeEnum.Fullscreen, Window.ModeEnum.Windowed })
            {
                menu.EmitSignal(PopupMenu.SignalName.IdPressed, 0L);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (root.Mode != expected) throw new InvalidOperationException($"視窗模式未切換至 {expected}");
            }
            GD.Print("DISPLAY_SETTINGS_PASS");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
