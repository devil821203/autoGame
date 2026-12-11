using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private async void SectSceneSmokeTest()
    {
        try
        {
            CreateSectEconomy();
            string digest = WorldCodec.Digest(engine.Snapshot());
            Render(); Render();
            if (WorldCodec.Digest(engine.Snapshot()) != digest) throw new InvalidOperationException("Rendering changed state");
            if (sectScene.Courtyard.PlayerPresent || sectScene.Courtyard.VisibleActorCount != 0) throw new InvalidOperationException("Remote actors exposed");
            int queued = engine.Snapshot().Pending.Count;
            sectScene.Courtyard.Activate("town");
            if (engine.Snapshot().Pending.Count != queued) throw new InvalidOperationException("Remote hotspot submitted action");
            sectScene.Travel("sect");
            if (!engine.Step().Single().Accepted) throw new InvalidOperationException("Sect travel rejected");
            Render();
            if (sectScene.Courtyard.PlayerPresent) throw new InvalidOperationException("Arrived before scheduled completion");
            for (int n = 0; n < 3; n++) engine.Step();
            Render();
            if (!sectScene.Courtyard.PlayerPresent || sectScene.Courtyard.VisibleActorCount < 1) throw new InvalidOperationException("Arrived player missing");
            var tabs = (TabContainer)sectScene.GetParent();
            tabs.CurrentTab = tabs.GetTabIdxFromControl(sectScene);
            var viewport = (ScrollContainer)sectScene.FindChild("CourtyardViewport", true, false);
            var zoom = (OptionButton)sectScene.FindChild("CourtyardZoom", true, false);
            var reset = (Button)sectScene.FindChild("CourtyardReset", true, false);
            var exchange = sectScene.Courtyard.GetChildren().OfType<Button>().Single(button => button.Text == "宗門兌換處");
            digest = WorldCodec.Digest(engine.Snapshot());
            zoom.Select(zoom.ItemCount - 1);
            zoom.EmitSignal(OptionButton.SignalName.ItemSelected, (long)zoom.Selected);
            await SettleSceneViewport();
            RevealSceneViewport(viewport);
            viewport.EnsureControlVisible(exchange);
            await SettleSceneViewport();
            var buttonCenter = exchange.GetGlobalRect().GetCenter();
            if (sectScene.Courtyard.Scale.X <= 1 || viewport.ScrollHorizontal <= 0 ||
                !viewport.GetGlobalRect().HasPoint(buttonCenter) || !GetViewport().GetVisibleRect().HasPoint(buttonCenter) ||
                WorldCodec.Digest(engine.Snapshot()) != digest)
                throw new InvalidOperationException("Sect zoom, panning or hotspot rendering failed");
            GetViewport().PushInput(new InputEventMouseMotion { Position = buttonCenter });
            GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = buttonCenter });
            GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = buttonCenter });
            if (tabs.CurrentTab != tabs.GetTabIdxFromControl(sectFacilities))
                throw new InvalidOperationException("Zoomed and panned exchange hotspot did not respond");
            tabs.CurrentTab = tabs.GetTabIdxFromControl(sectScene);
            reset.EmitSignal(Button.SignalName.Pressed);
            await SettleSceneViewport();
            if (sectScene.Courtyard.Scale != Vector2.One || viewport.ScrollHorizontal != 0 || viewport.ScrollVertical != 0)
                throw new InvalidOperationException("Reset did not restore the courtyard viewport");
            GD.Print("SECT_CAMERA_PASS zoom=true pan=true rendered_hotspot=true reset=true unchanged_world=true");
            sectScene.Courtyard.Activate("missions");
            if (tabs.CurrentTab != tabs.GetTabIdxFromControl(missionPanel)) throw new InvalidOperationException("Mission hotspot failed");
            sectScene.Courtyard.Activate("exchange");
            if (tabs.CurrentTab != tabs.GetTabIdxFromControl(sectFacilities)) throw new InvalidOperationException("Exchange hotspot failed");
            digest = WorldCodec.Digest(engine.Snapshot()); Save(); Load(); Render();
            if (WorldCodec.Digest(engine.Snapshot()) != digest || !sectScene.Courtyard.PlayerPresent) throw new InvalidOperationException("Scene reload changed state");
            sectScene.Courtyard.Activate("grove");
            if (!engine.Step().Single().Accepted) throw new InvalidOperationException("Exit travel rejected");
            Render();
            if (sectScene.Courtyard.PlayerPresent || sectScene.Courtyard.VisibleActorCount != 0) throw new InvalidOperationException("Departed actors still visible");
            GD.Print("SECT_SCENE_UI_SMOKE_PASS: view isolation, arrival, hotspots, exit, save/load, read-only rendering");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PrintErr("SECT_SCENE_UI_SMOKE_FAIL: " + error); GetTree().Quit(1); }
    }
}
