using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private async Task VerifyBattleCamera(WorldState view)
    {
        var battlefield = (ScrollContainer)boardBattlePanel.FindChild("Battlefield", true, false);
        var follow = (CheckButton)boardBattlePanel.FindChild("FollowCamera", true, false);
        var zoomIn = (Button)boardBattlePanel.FindChild("CameraZoomIn", true, false);
        var zoomOut = (Button)boardBattlePanel.FindChild("CameraZoomOut", true, false);
        var fighter = view.BoardBattle!.Fighters.Single(f => f.ActorId == view.ControlledCharacterId);
        var name = view.Characters.Single(actor => actor.Id == fighter.ActorId).Name;
        var playerCell = battlefield.FindChildren("*", "Button", true, false).OfType<Button>()
            .Single(cell => cell.Text.StartsWith(name + "\nHP ", StringComparison.Ordinal));
        var initialSize = playerCell.CustomMinimumSize;
        string digest = WorldCodec.Digest(engine.Snapshot());

        int zoomSteps = 0;
        for (; zoomSteps < 10 && !zoomIn.Disabled; zoomSteps++) zoomIn.EmitSignal(Button.SignalName.Pressed);
        await SettleSceneViewport();
        if (!zoomIn.Disabled || playerCell.CustomMinimumSize.X <= initialSize.X || !follow.ButtonPressed ||
            !battlefield.GetGlobalRect().HasPoint(playerCell.GetGlobalRect().GetCenter()))
            throw new InvalidOperationException("Battle camera zoom or initial character follow failed");

        var position = battlefield.GetGlobalRect().GetCenter();
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Middle, Pressed = true, Position = position });
        GetViewport().PushInput(new InputEventMouseMotion { Position = position, Relative = new(-2000, -2000) });
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Middle, Position = position });
        int freeVertical = battlefield.ScrollVertical;
        if (follow.ButtonPressed || freeVertical <= 0)
            throw new InvalidOperationException("Battle camera did not pan independently");
        boardBattlePanel.Refresh(view);
        await SettleSceneViewport();
        if (battlefield.ScrollVertical != freeVertical)
            throw new InvalidOperationException("Battle camera refresh reset the free view");

        follow.ButtonPressed = true;
        await SettleSceneViewport();
        if (!battlefield.GetGlobalRect().HasPoint(playerCell.GetGlobalRect().GetCenter()))
            throw new InvalidOperationException("Battle camera did not return to the character");
        for (int step = 0; step < zoomSteps; step++) zoomOut.EmitSignal(Button.SignalName.Pressed);
        await SettleSceneViewport();
        if (playerCell.CustomMinimumSize != initialSize || WorldCodec.Digest(engine.Snapshot()) != digest)
            throw new InvalidOperationException("Battle camera changed cell size after restoring zoom or wrote world state");
        GD.Print("BOARD_CAMERA_PASS zoom=true follow=true free_pan=true refresh_preserved=true unchanged_world=true");
    }

    private async Task SettleSceneViewport()
    {
        for (int frame = 0; frame < 4; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private static void RevealSceneViewport(ScrollContainer battlefield)
    {
        for (var parent = battlefield.GetParent(); parent is not null; parent = parent.GetParent())
        {
            if (parent is not ScrollContainer outer) continue;
            outer.EnsureControlVisible(battlefield);
            return;
        }
    }
}
