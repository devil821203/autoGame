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
            panel.ShowResolvedRound(() =>
            {
                action.EmitSignal(Button.SignalName.Pressed);
                panel.Refresh(simulator.Snapshot());
            });
            var result = simulator.Snapshot();
            panel.Refresh(result);
            if (result.BoardBattle!.TechniqueUses?.SingleOrDefault() is not { TechniqueId: skill, StaminaCost: > 0 } ||
                result.Characters[index].Stamina!.Current >= battle.Characters[index].Stamina!.Current ||
                !panel.CombatLogText.Contains("柳溪劍法"))
                throw new InvalidOperationException("The selected technique did not spend and report its actual stamina");
            var fighter = result.BoardBattle.Fighters.Single(actor => actor.ActorId == player);
            var cell = (Button)panel.FindChild($"BattleCell_{fighter.Side}_{fighter.Cell.Row}_{fighter.Cell.Depth}", true, false);
            if (cell.Icon is not AtlasTexture || cell.Icon != panel.WandererFrame("wanderer_male", WandererBattlePose.Strike))
                throw new InvalidOperationException("The real learned strike did not select the starting male battle pose");
            var reactions = WorldCodec.Clone(result);
            var previous = reactions.Characters[index];
            if (previous.Health < 2) throw new InvalidOperationException("Insufficient health for the render test");
            reactions.Characters[index] = previous with { Health = previous.Health - 1 };
            reactions.BoardBattle!.Round++;
            string digest = WorldCodec.Digest(reactions);
            panel.ShowResolvedRound(() => panel.Refresh(reactions));
            if (cell.Icon != panel.WandererFrame("wanderer_male", WandererBattlePose.Hurt) ||
                WorldCodec.Digest(reactions) != digest)
                throw new InvalidOperationException("A reduced health snapshot did not show the hurt pose");
            reactions.Characters[index] = previous with { Health = 0 };
            reactions.BoardBattle.Round++;
            panel.ShowResolvedRound(() => panel.Refresh(reactions));
            if (cell.Icon != panel.WandererFrame("wanderer_male", WandererBattlePose.Down))
                throw new InvalidOperationException("The downed hero was not rendered with its own appearance");
            panel.Refresh(result);
            if (cell.Icon == panel.WandererFrame("wanderer_male", WandererBattlePose.Strike))
                throw new InvalidOperationException("Refreshing an earlier round replayed the attack portrait");
            GD.Print("DEMO_WANDERER_STRIKE_POSES_PASS actual_technique=true hurt=true down=true earlier_round_replay=false");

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
