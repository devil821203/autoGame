using Cultivation.Persistence;
using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private void AddSavePreview(FileDialog dialog)
    {
        var preview = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        var box = dialog.GetVBox();
        var button = new Button { Text = "預覽所選世界", SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        box.AddChild(button);
        box.AddChild(preview);
        dialog.VisibilityChanged += () => preview.Text = "";
        button.Pressed += () =>
        {
            try
            {
                string path = dialog.CurrentPath;
                var world = WorldStores.ForPath(path).Load(path);
                var actor = world.Characters.Single(a => a.Id == world.ControlledCharacterId);
                var role = actor.DemoRole;
                string identity = role is null ? actor.Name : $"{actor.Name}（{role.Name}）";
                string time = world.Time?.DiscreteEvents is { } clock ? $"{clock.WorldTime} 秒" : $"{world.Clock.Tick} Tick";
                string seed = world.HexMap?.Regional is { } map ? $"｜種子 {map.Seed}" : "";
                preview.Text = $"{System.IO.Path.GetFileName(path)}｜{identity}｜世界時間 {time}{seed}\n" +
                    $"內容版本 {world.Time?.Content?.ContentVersion ?? "未標記"}";
            }
            catch (Exception error)
            {
                preview.Text = "無法預覽所選存檔：" + error.Message;
            }
        };
        if (OS.GetCmdlineUserArgs().Contains("--save-preview-smoke"))
            Callable.From(() => VerifySavePreview(dialog,button,preview)).CallDeferred();
    }

    private void VerifySavePreview(FileDialog dialog, Button button, Label preview)
    {
        try
        {
            string before = WorldCodec.Digest(engine.Snapshot());
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(r=>r.Id=="physician");
            var saved = PlayableDemoScenario.Create("預覽醫師",73421,role);
            string path = ProjectSettings.GlobalizePath("user://saves/preview-"+Guid.NewGuid().ToString("N"));
            dialog.PopupCentered(new Vector2I(800,500));
            foreach (string extension in new[]{".json",".sqlite"})
            {
                string file = path+extension;
                WorldStores.ForPath(file).Save(file,saved);
                dialog.CurrentPath = file;
                button.EmitSignal(Button.SignalName.Pressed);
                if (!preview.IsVisibleInTree() || !preview.Text.Contains(System.IO.Path.GetFileName(file)) ||
                    !preview.Text.Contains("預覽醫師") || !preview.Text.Contains("73421") ||
                    !preview.Text.Contains(saved.Time!.Content!.ContentVersion) || before != WorldCodec.Digest(engine.Snapshot()))
                    throw new InvalidOperationException(preview.Text);
            }
            dialog.CurrentPath = path+".missing.json";
            button.EmitSignal(Button.SignalName.Pressed);
            if (!preview.Text.StartsWith("無法預覽") || before != Cultivation.Simulation.WorldCodec.Digest(engine.Snapshot()))
                throw new InvalidOperationException("讀取預覽改變目前世界或未顯示錯誤");
            GD.Print("SAVE_PREVIEW_PASS JSON and SQLite role, seed, content version and missing selection preserve current world");
            GetTree().Quit();
        }
        catch(Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}