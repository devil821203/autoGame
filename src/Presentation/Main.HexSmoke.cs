using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private async void HexWorldSmokeTest()
    {
        try
        {
            CreateHexWorld();
            if (engine.Snapshot().HexMap is null) throw new InvalidOperationException("Hex scenario failed to create");
            var tabs = (TabContainer)hexMap.GetParent(); tabs.CurrentTab = tabs.GetTabIdxFromControl(hexMap);
            hexMap.Select(new(4, 2)); hexMap.Travel();
            if (!engine.Step().Single().Accepted) throw new InvalidOperationException("UI hex travel rejected");
            Render();
            string digest = WorldCodec.Digest(engine.Snapshot()); Save(); Load(); Render();
            if (WorldCodec.Digest(engine.Snapshot()) != digest) throw new InvalidOperationException("Hex travel save changed state");
            for (int n = 0; n < 20; n++) engine.Step();
            Render();
            if (!sectScene.Courtyard.PlayerPresent) throw new InvalidOperationException("Sect scene did not synchronize with hex arrival");
            await VerifySiteViewport(tabs);
            hexMap.Select(new(4, 3)); hexMap.Build();
            if (!engine.Step().Single().Accepted) throw new InvalidOperationException("UI construction rejected");
            Render(); hexMap.Cancel();
            if (!engine.Step().Single().Accepted) throw new InvalidOperationException("UI construction cancellation rejected");
            Render();
            // Permit actual canvas draw callbacks before quitting; no gameplay state advances here.
            digest = WorldCodec.Digest(engine.Snapshot());
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (WorldCodec.Digest(engine.Snapshot()) != digest) throw new InvalidOperationException("Drawing advanced simulation");
            GD.Print("HEX_WORLD_UI_SMOKE_PASS: map, tile selection, travel, internal scene, construction/refund, save/load, draw without Tick advancement");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PrintErr("HEX_WORLD_UI_SMOKE_FAIL: " + error); GetTree().Quit(1); }
    }

    private async Task VerifySiteViewport(TabContainer tabs)
    {
        hexMap.ChooseSite("organization:sect");
        hexMap.EnterSelectedSite();
        if (tabs.CurrentTab != tabs.GetTabIdxFromControl(siteScene) || siteScene.ActiveSiteId != "organization:sect")
            throw new InvalidOperationException("Map entrance did not open the independent sect site");

        var state = engine.Snapshot();
        string digest = WorldCodec.Digest(state);
        var viewport = (ScrollContainer)siteScene.FindChild("CourtyardViewport", true, false);
        var zoom = (OptionButton)siteScene.FindChild("CourtyardZoom", true, false);
        var mainBuilding = viewport.FindChildren("*", "Button", true, false).OfType<Button>()
            .Single(button => button.Text.StartsWith("宗門大殿 ", StringComparison.Ordinal));
        zoom.Select(zoom.ItemCount - 1);
        zoom.EmitSignal(OptionButton.SignalName.ItemSelected, (long)zoom.Selected);
        await SettleSceneViewport();
        RevealSceneViewport(viewport);
        viewport.GetHScrollBar().Value = 150;
        viewport.EnsureControlVisible(mainBuilding);
        await SettleSceneViewport();
        var position = mainBuilding.GetGlobalRect().GetCenter();
        if (viewport.ScrollHorizontal <= 0 || !viewport.GetGlobalRect().HasPoint(position) ||
            !GetViewport().GetVisibleRect().HasPoint(position))
            throw new InvalidOperationException("Zoomed site building was not in the panned view");
        GetViewport().PushInput(new InputEventMouseMotion { Position = position });
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = position });
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = position });
        if (!siteScene.FindChildren("*", "Label", true, false).OfType<Label>()
                .Any(label => label.Text.Contains("此主建築只控制本場景建築格", StringComparison.Ordinal)))
            throw new InvalidOperationException("The zoomed site building stopped receiving click input");

        var actorIndex = state.Characters.FindIndex(actor => actor.Id == state.ControlledCharacterId);
        state.Characters[actorIndex] = state.Characters[actorIndex] with { HexPosition = new(3, 2) };
        siteScene.Refresh(state);
        if (siteScene.ActiveSiteId is not null || viewport.IsVisibleInTree() ||
            WorldCodec.Digest(engine.Snapshot()) != digest)
            throw new InvalidOperationException("The site view remained accessible after departure or affected the world");
        tabs.CurrentTab = tabs.GetTabIdxFromControl(hexMap);
        GD.Print("SITE_CAMERA_PASS normal_map_entrance=true zoom=true pan=true rendered_hotspot=true departure_hidden=true unchanged_world=true");
    }
}
