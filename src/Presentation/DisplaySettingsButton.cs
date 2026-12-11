using Godot;

namespace Cultivation.Presentation;

public partial class DisplaySettingsButton : MenuButton
{
    private static readonly int[] Percentages = [75, 100, 125, 150];
    private const int Fullscreen = 0;
    private const int Sound = 1;
    private DemoSoundscape? Soundscape => GetTree().GetFirstNodeInGroup(DemoSoundscape.GroupName) as DemoSoundscape;
    private const string PreviousMode = "cultivation_windowed_mode";
    private const string PreferencesLoaded = "cultivation_display_preferences_loaded";
    private const string PreferencesPath = "user://display.cfg";

    public override void _Ready()
    {
        RestorePreferences(GetTree().Root);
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

    private static void RestorePreferences(Window window)
    {
        if (window.HasMeta(PreferencesLoaded)) return;
        window.SetMeta(PreferencesLoaded, true);
        if (!Godot.FileAccess.FileExists(PreferencesPath)) return;

        using var preferences = new ConfigFile();
        if (preferences.Load(PreferencesPath) != Error.Ok)
        {
            GD.PushWarning("無法讀取顯示設定，將沿用目前的視窗設定。");
            return;
        }

        var scale = preferences.GetValue("display", "scale", 100);
        if (scale.VariantType == Variant.Type.Int && Percentages.Contains(scale.AsInt32()))
            window.ContentScaleFactor = scale.AsInt32() / 100f;
        var fullscreen = preferences.GetValue("display", "fullscreen", false);
        if (fullscreen.VariantType == Variant.Type.Bool && fullscreen.AsBool() && !IsFullscreen(window))
        {
            window.SetMeta(PreviousMode, (int)window.Mode);
            window.Mode = Window.ModeEnum.Fullscreen;
        }
    }

    private static void SavePreferences(Window window, bool fullscreen)
    {
        using var preferences = new ConfigFile();
        preferences.SetValue("display", "scale", Mathf.RoundToInt(window.ContentScaleFactor * 100));
        preferences.SetValue("display", "fullscreen", fullscreen);
        string path = ProjectSettings.GlobalizePath(PreferencesPath);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (preferences.Save(temporary) != Error.Ok)
                throw new IOException("無法寫入暫存顯示設定。");
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"無法儲存顯示設定：{error.Message}");
            try { File.Delete(temporary); }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
            {
                GD.PushWarning($"無法移除暫存顯示設定：{cleanupError.Message}");
            }
        }
    }

    private void ApplySetting(long id)
    {
        if (id==Sound) { Soundscape?.ToggleMute(); return; }
        var window = GetTree().Root;
        bool fullscreen = IsFullscreen(window);
        if (id == Fullscreen)
        {
            if (fullscreen)
                window.Mode = (Window.ModeEnum)window.GetMeta(PreviousMode, (int)Window.ModeEnum.Windowed).AsInt32();
            else
            {
                window.SetMeta(PreviousMode, (int)window.Mode);
                window.Mode = Window.ModeEnum.Fullscreen;
            }
            fullscreen = !fullscreen;
        }
        else if (Array.IndexOf(Percentages, (int)id) >= 0)
            window.ContentScaleFactor = id / 100f;
        else return;
        SavePreferences(window, fullscreen);
    }

    internal async void VerifyDisplaySettings()
    {
        try
        {
            var root = GetTree().Root;
            var menu = GetPopup();
            var options = OS.GetCmdlineUserArgs();
            if (options.Contains("--display-prefs-write"))
            {
                menu.EmitSignal(PopupMenu.SignalName.IdPressed, 125L);
                if (!IsFullscreen(root)) menu.EmitSignal(PopupMenu.SignalName.IdPressed, (long)Fullscreen);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (!IsFullscreen(root) || !Mathf.IsEqualApprox(root.ContentScaleFactor, 1.25f) ||
                    !Godot.FileAccess.FileExists(PreferencesPath))
                    throw new InvalidOperationException("未寫入全螢幕及 125% 縮放偏好。");
                GD.Print("DISPLAY_PREFERENCES_WRITE_PASS");
                GetTree().Quit();
                return;
            }
            if (options.Contains("--display-prefs-read"))
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (!IsFullscreen(root) || !Mathf.IsEqualApprox(root.ContentScaleFactor, 1.25f) ||
                    !root.GetVisibleRect().Intersects(GetGlobalRect()))
                    throw new InvalidOperationException("啟動後未恢復全螢幕、縮放或可操作設定介面。");
                GD.Print("DISPLAY_PREFERENCES_RESTORE_PASS");
                GetTree().Quit();
                return;
            }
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
