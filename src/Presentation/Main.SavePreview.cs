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
        int generation = 0;
        dialog.VisibilityChanged += () => { generation++; preview.Text = ""; };
        button.Pressed += async () =>
        {
            if (button.Disabled) return;
            string path = dialog.CurrentPath;
            if (!System.IO.File.Exists(path))
            {
                preview.Text = "無法預覽所選存檔：檔案不存在。";
                return;
            }
            button.Disabled = true;
            int selected = ++generation;
            preview.Text = "正在讀取存檔資訊…";
            string result;
            try
            {
                result = await Task.Run(() => DescribeSave(path));
            }
            catch (Exception error)
            {
                result = "無法預覽所選存檔：" + error.Message;
            }
            if (!GodotObject.IsInstanceValid(dialog)) return;
            button.Disabled = false;
            if (selected == generation)
                preview.Text = path == dialog.CurrentPath ? result : "";
        };
        if (OS.GetCmdlineUserArgs().Contains("--save-preview-smoke"))
            Callable.From(() => VerifySavePreview(dialog,button,preview)).CallDeferred();
    }

    private static string DescribeSave(string path)
    {
        var world = WorldStores.ForPath(path).Load(path);
        var actor = world.Characters.Single(a => a.Id == world.ControlledCharacterId);
        var role = actor.DemoRole;
        string identity = role is null ? actor.Name : $"{actor.Name}（{role.Name}）";
        string time = world.Time?.DiscreteEvents is { } clock ? $"{clock.WorldTime} 秒" : $"{world.Clock.Tick} Tick";
        string seed = world.HexMap?.Regional is { } map ? $"｜種子 {map.Seed}" : "";
        return $"{System.IO.Path.GetFileName(path)}｜{identity}｜世界時間 {time}{seed}\n" +
            $"內容版本 {world.Time?.Content?.ContentVersion ?? "未標記"}";
    }

    private async void VerifySavePreview(FileDialog dialog, Button button, Label preview)
    {
        try
        {
            async Task PressAndWait()
            {
                button.EmitSignal(Button.SignalName.Pressed);
                while(button.Disabled)
                    await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            }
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
                await PressAndWait();
                if (!preview.IsVisibleInTree() || !preview.Text.Contains(System.IO.Path.GetFileName(file)) ||
                    !preview.Text.Contains("預覽醫師") || !preview.Text.Contains("73421") ||
                    !preview.Text.Contains(saved.Time!.Content!.ContentVersion) || before != WorldCodec.Digest(engine.Snapshot()))
                    throw new InvalidOperationException(preview.Text);
            }
            string futurePath=path+".future.json";
            var future=System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(path+".json"))!.AsObject();
            future["SchemaVersion"]=int.MaxValue;
            string futureContents=future.ToJsonString();
            System.IO.File.WriteAllText(futurePath,futureContents);
            dialog.CurrentPath=futurePath;
            await PressAndWait();
            if(!preview.Text.StartsWith("無法預覽") || !preview.Text.Contains(int.MaxValue.ToString()) ||
                System.IO.File.ReadAllText(futurePath)!=futureContents || before!=WorldCodec.Digest(engine.Snapshot()))
                throw new InvalidOperationException("Incompatible save was not safely rejected: "+preview.Text);
            dialog.CurrentPath = path+".missing.json";
            await PressAndWait();
            if (!preview.Text.StartsWith("無法預覽") || before != Cultivation.Simulation.WorldCodec.Digest(engine.Snapshot()))
                throw new InvalidOperationException($"Preview error check: text={preview.Text} path={dialog.CurrentPath} preserved={before==WorldCodec.Digest(engine.Snapshot())}");
            dialog.CurrentPath = path+".sqlite";
            button.EmitSignal(Button.SignalName.Pressed);
            if (!button.Disabled) throw new InvalidOperationException("Duplicate preview not suppressed");
            dialog.Hide();
            dialog.PopupCentered(new Vector2I(800,500));
            while (button.Disabled) await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            if (preview.Text != "" || before != WorldCodec.Digest(engine.Snapshot()))
                throw new InvalidOperationException("A closed preview overwrote the reopened selection");
            VerifyFastForwardSavePicker(dialog, role, futurePath, futureContents);
            GD.Print("SAVE_PREVIEW_PASS JSON and SQLite role, seed, content version, incompatible file and missing selection preserve current world");
            GetTree().Quit();
        }
        catch(Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    private void VerifyFastForwardSavePicker(FileDialog dialog, DemoStartingRole role, string incompatiblePath, string incompatibleContents)
    {
        StartPlayableDemo("快進存讀驗收", 73421, role);
        long initialTime = engine.WorldTimeSeconds ?? throw new InvalidOperationException("Playable world did not open");
        rate.Select(2);
        rate.EmitSignal(OptionButton.SignalName.ItemSelected, 2L);
        autonomousPlayerToggle!.ButtonPressed = true;
        AdvanceSimulation(.25);
        long savedTime = engine.WorldTimeSeconds!.Value;
        if (speed != 4 || savedTime <= initialTime)
            throw new InvalidOperationException($"The 4x control did not advance the playable world: {initialTime} -> {savedTime}, speed {speed}");
        if (!paused) TogglePause();
        string checkpoint = WorldCodec.Digest(engine.Snapshot());
        Save();
        string json = lastSave ?? throw new InvalidOperationException("JSON checkpoint missing");
        SaveSqlite();
        string sqlite = lastSave ?? throw new InvalidOperationException("SQLite checkpoint missing");
        if (!json.EndsWith(".json", StringComparison.Ordinal) || !sqlite.EndsWith(".sqlite", StringComparison.Ordinal))
            throw new InvalidOperationException("The save commands did not produce both formats");

        foreach (string path in new[] { json, sqlite })
        {
            StartPlayableDemo("另一個驗收世界", 73422, role);
            if (engine.WorldTimeSeconds != initialTime || checkpoint == WorldCodec.Digest(engine.Snapshot()))
                throw new InvalidOperationException("The alternate world did not open before loading");
            dialog.EmitSignal(FileDialog.SignalName.FileSelected, path);
            if (!paused || lastSave != path || engine.WorldTimeSeconds != savedTime || WorldCodec.Digest(engine.Snapshot()) != checkpoint)
                throw new InvalidOperationException($"The save picker did not restore the 4x checkpoint: {notice.Text}");
        }
        dialog.EmitSignal(FileDialog.SignalName.FileSelected, incompatiblePath);
        if (!notice.Text.StartsWith("讀檔失敗", StringComparison.Ordinal) || !notice.Text.Contains(int.MaxValue.ToString()) ||
            lastSave != sqlite || !paused || WorldCodec.Digest(engine.Snapshot()) != checkpoint ||
            System.IO.File.ReadAllText(incompatiblePath) != incompatibleContents)
            throw new InvalidOperationException("Opening an incompatible file changed the active session or the original file");
        GD.Print($"SAVE_PICKER_FAST_FORWARD_PASS seed=73421 initial_seconds={initialTime} checkpoint_seconds={savedTime} formats=json,sqlite future_rejected=true");
    }
}
