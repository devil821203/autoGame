using Cultivation.Persistence;
using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;
using System.Text.Json;

namespace Cultivation.Presentation;

public partial class Main
{
    private void AddSavePreview(FileDialog dialog)
    {
        dialog.AboutToPopup += () =>
        {
            dialog.MaxSize = (Vector2I)(GetViewport().GetVisibleRect().Size * 0.9f);
        };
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
        var args = OS.GetCmdlineUserArgs();
        if (args.Contains("--save-preview-smoke"))
            Callable.From(() => VerifySavePreview(dialog,button,preview)).CallDeferred();
        else if (args.Contains("--save-restart-write"))
            Callable.From(WriteRestartCheckpoint).CallDeferred();
        else if (args.Contains("--save-restart-read"))
            Callable.From(() => ReadRestartCheckpoint(dialog)).CallDeferred();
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

    private readonly record struct FastForwardCheckpoint(long InitialTime, long SavedTime, string Digest, string Json, string Sqlite);

    private FastForwardCheckpoint CreateFastForwardCheckpoint(DemoStartingRole role)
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
        return new(initialTime, savedTime, checkpoint, json, sqlite);
    }

    private void VerifyFastForwardSavePicker(FileDialog dialog, DemoStartingRole role, string incompatiblePath, string incompatibleContents)
    {
        var checkpoint = CreateFastForwardCheckpoint(role);
        foreach (string path in new[] { checkpoint.Json, checkpoint.Sqlite })
        {
            StartPlayableDemo("另一個驗收世界", 73422, role);
            if (engine.WorldTimeSeconds != checkpoint.InitialTime || checkpoint.Digest == WorldCodec.Digest(engine.Snapshot()))
                throw new InvalidOperationException("The alternate world did not open before loading");
            RestoreCheckpoint(dialog, path, checkpoint.SavedTime, checkpoint.Digest);
        }
        dialog.EmitSignal(FileDialog.SignalName.FileSelected, incompatiblePath);
        if (!notice.Text.StartsWith("讀檔失敗", StringComparison.Ordinal) || !notice.Text.Contains(int.MaxValue.ToString()) ||
            lastSave != checkpoint.Sqlite || !paused || WorldCodec.Digest(engine.Snapshot()) != checkpoint.Digest ||
            System.IO.File.ReadAllText(incompatiblePath) != incompatibleContents)
            throw new InvalidOperationException("Opening an incompatible file changed the active session or the original file");
        GD.Print($"SAVE_PICKER_FAST_FORWARD_PASS seed=73421 initial_seconds={checkpoint.InitialTime} checkpoint_seconds={checkpoint.SavedTime} formats=json,sqlite future_rejected=true");
    }

    private void RestoreCheckpoint(FileDialog dialog, string path, long seconds, string digest)
    {
        dialog.EmitSignal(FileDialog.SignalName.FileSelected, path);
        if (!paused || lastSave != path || engine.WorldTimeSeconds != seconds || WorldCodec.Digest(engine.Snapshot()) != digest)
            throw new InvalidOperationException($"The save picker did not restore the 4x checkpoint: {notice.Text}");
    }

    private sealed record RestartCheckpoint(long Seconds, string Digest, long ContinuedSeconds, string ContinuedDigest, string Json, string Sqlite);

    private static string RestartCheckpointPath => ProjectSettings.GlobalizePath("user://saves/restart-checkpoint.json");

    private void WriteRestartCheckpoint()
    {
        try
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(r => r.Id == "physician");
            var saved = CreateFastForwardCheckpoint(role);
            RestoreCheckpoint(savePicker, saved.Json, saved.SavedTime, saved.Digest);
            ContinueRestartCheckpoint();
            long continued = engine.WorldTimeSeconds!.Value;
            if (continued <= saved.SavedTime)
                throw new InvalidOperationException($"The checkpoint did not advance after resuming the clock: {notice.Text}");
            var checkpoint = new RestartCheckpoint(saved.SavedTime, saved.Digest, continued, WorldCodec.Digest(engine.Snapshot()), saved.Json, saved.Sqlite);
            using (var stream = new System.IO.FileStream(RestartCheckpointPath, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write))
                JsonSerializer.Serialize(stream, checkpoint);
            GD.Print($"SAVE_RESTART_WRITE_PASS seed=73421 formats=json,sqlite seconds={saved.SavedTime} digest={saved.Digest}");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    private void ReadRestartCheckpoint(FileDialog dialog)
    {
        try
        {
            var checkpoint = JsonSerializer.Deserialize<RestartCheckpoint>(System.IO.File.ReadAllText(RestartCheckpointPath))
                ?? throw new InvalidOperationException("No restart checkpoint was written");
            if (playableDemoMenu?.Visible != true || WorldCodec.Digest(engine.Snapshot()) == checkpoint.Digest)
                throw new InvalidOperationException("The process did not restart at the Demo entry menu");
            foreach (string path in new[] { checkpoint.Json, checkpoint.Sqlite })
            {
                RestoreCheckpoint(dialog, path, checkpoint.Seconds, checkpoint.Digest);
                AdvanceSimulation(86400);
                if (playableDemoMenu.Visible || WorldCodec.Digest(engine.Snapshot()) != checkpoint.Digest)
                    throw new InvalidOperationException("Loading did not leave the original saved world paused");
                ContinueRestartCheckpoint();
                if (engine.WorldTimeSeconds != checkpoint.ContinuedSeconds || WorldCodec.Digest(engine.Snapshot()) != checkpoint.ContinuedDigest)
                    throw new InvalidOperationException("Continuing after restart changed the world result");
            }
            GD.Print($"SAVE_RESTART_READ_PASS formats=json,sqlite offline_unchanged=true continued={checkpoint.ContinuedSeconds} digest={checkpoint.ContinuedDigest}");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    private void ContinueRestartCheckpoint()
    {
        rate.Select(0);
        rate.EmitSignal(OptionButton.SignalName.ItemSelected, 0L);
        TogglePause();
        AdvanceSimulation(0.25);
        if (!paused) TogglePause();
    }
}
