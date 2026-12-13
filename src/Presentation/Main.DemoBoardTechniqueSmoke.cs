using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private void VerifyDemoBoardTechnique()
    {
        try
        {
            const string skill = "LiuxiSword";
            const string battleId = "ui-board-technique";
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("招式視窗驗收", 73419, role);
            string player = world.ControlledCharacterId;
            var wolf = world.Characters.Single(actor => actor.MonsterKind == MonsterKind.Wolf);
            int index = world.Characters.FindIndex(actor => actor.Id == player);
            world.Characters[index] = world.Characters[index] with
            {
                HexPosition = wolf.HexPosition, DemoLocationId = wolf.DemoLocationId, RegionId = wolf.RegionId
            };
            world.CombatRules = world.CombatRules! with
            {
                DemoChannels = world.CombatRules.DemoChannels! with { Hit = null, Critical = null }
            };
            var simulator = new SimulationEngine(world);
            var encounter = new ActionIntent(battleId, player, wolf.Id, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage);
            simulator.Submit(encounter);
            simulator.AdvanceTo(simulator.WorldTimeSeconds!.Value);
            var panel = new BoardBattlePanel { ReadWorld = () => simulator.Snapshot() };
            AddChild(panel);
            panel.Requested += order =>
            {
                simulator.Submit(order);
                simulator.Step();
            };
            var battle = simulator.Snapshot();
            panel.Refresh(battle);
            var action = (Button)panel.FindChild("UseBoardTechnique", true, false);
            if (action.Visible) throw new InvalidOperationException("An unlearned technique appeared in the battle panel");
            if (!battle.Methods!.Learners.TryGetValue(player, out var skills))
                battle.Methods.Learners.Add(player, skills = new(StringComparer.Ordinal));
            skills.Add(skill, 1);
            simulator = new SimulationEngine(battle);
            panel.Refresh(battle);
            var choices = (OptionButton)panel.FindChild("BoardTechniqueChoices", true, false);
            if (!action.Visible || action.Disabled || !choices.GetItemText(0).Contains("柳溪劍法"))
                throw new InvalidOperationException("The learned technique did not become a legal local attack");
            action.EmitSignal(Button.SignalName.Pressed);
            var result = simulator.Snapshot();
            panel.Refresh(result);
            if (result.BoardBattle!.TechniqueUses?.SingleOrDefault() is not { TechniqueId: skill, StaminaCost: > 0 } ||
                result.Characters[index].Stamina!.Current >= battle.Characters[index].Stamina!.Current ||
                !panel.CombatLogText.Contains("柳溪劍法"))
                throw new InvalidOperationException("The selected technique did not spend and report its actual stamina");

            GD.Print("DEMO_BOARD_TECHNIQUE_PASS learned_only=true real_stamina=true activity_log=true");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
