using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private void VerifyDemoBoardRetreat()
    {
        try
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("撤退視窗驗收", 73419, role);
            var wolf = world.Characters.Single(actor => actor.MonsterKind == MonsterKind.Wolf);
            int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var actor = world.Characters[index] with
            {
                HexPosition = wolf.HexPosition, DemoLocationId = wolf.DemoLocationId, RegionId = wolf.RegionId
            };
            world.Characters[index] = actor;
            var rules = world.CombatRules!.DemoChannels!;
            world.CombatRules = world.CombatRules with
            {
                DemoChannels = rules with { Retreat = rules.Retreat! with { MinimumPercent = 100, MaximumPercent = 100 } }
            };
            var simulation = new SimulationEngine(world);
            const string battleId = "ui-retreat-battle";
            simulation.Submit(new(battleId, actor.Id, wolf.Id, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
            simulation.AdvanceTo(simulation.WorldTimeSeconds!.Value);
            var panel = new BoardBattlePanel { ReadWorld = () => simulation.Snapshot() };
            AddChild(panel);
            panel.Requested += order =>
            {
                simulation.Submit(order);
                simulation.Step();
            };
            panel.Refresh(simulation.Snapshot());
            var retreat = (Button)panel.FindChild("BoardRetreat", true, false);
            if (!retreat.Visible || retreat.Disabled)
                throw new InvalidOperationException("A playable duel did not expose its retreat action");
            retreat.EmitSignal(Button.SignalName.Pressed);
            var result = simulation.Snapshot();
            panel.Refresh(result);
            if (retreat.Visible || !panel.StatusText.Contains("已撤退") ||
                result.Combats.Single(item => item.Id == battleId).Status != CombatStatus.Retreated ||
                result.Loot.Any(item => item.CombatId == battleId))
                throw new InvalidOperationException("The retreat control did not settle the duel through the shared rules");
            world.Characters[index] = actor with { Health = 30 };
            simulation = new SimulationEngine(world);
            simulation.Submit(new(battleId, actor.Id, wolf.Id, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
            simulation.AdvanceTo(simulation.WorldTimeSeconds!.Value);
            panel.Refresh(simulation.Snapshot());
            var permission = (CheckButton)panel.FindChild("AutoRetreatPermission", true, false);
            if (!permission.Visible || permission.ButtonPressed)
                throw new InvalidOperationException("The automatic retreat setting was unavailable or enabled without permission");
            permission.ButtonPressed = true;
            var authorized = simulation.Snapshot();
            if (authorized.BoardBattle is not { PlayerAutoRetreat: true, RetreatedActorId: not null })
                throw new InvalidOperationException("The actual authorization did not take effect");
            GD.Print("DEMO_BOARD_RETREAT_PASS visible_action=true actual_settlement=true no_loot=true optional_authorization=true");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
