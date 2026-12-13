using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private void VerifyDemoEarthStep()
    {
        try
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("土遁視窗驗收", 73419, role);
            var wolf = world.Characters.Single(actor => actor.MonsterKind == MonsterKind.Wolf);
            int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var actor = world.Characters[index] with
            {
                HexPosition = wolf.HexPosition, RegionId = wolf.RegionId, DemoLocationId = wolf.DemoLocationId
            };
            world.Characters[index] = actor;
            var simulation = new SimulationEngine(world);
            simulation.Submit(new("ui-earth-step-battle", actor.Id, wolf.Id, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
            simulation.AdvanceTo(simulation.WorldTimeSeconds!.Value);
            var panel = new BoardBattlePanel { ReadWorld = () => simulation.Snapshot() };
            AddChild(panel);
            panel.Requested += order =>
            {
                simulation.Submit(order);
                simulation.Step();
            };
            var battle = simulation.Snapshot();
            panel.Refresh(battle);
            var skill = (Button)panel.FindChild("BoardEarthStep", true, false);
            if (skill.Visible) throw new InvalidOperationException("A mortal could see an actionable earth-step technique");
            var cultivation = actor.MortalCultivation!;
            battle.Characters[index] = actor with
            {
                MortalCultivation = cultivation with
                {
                    Stage = CultivationStage.Cultivator, Awakening = QiAwakeningStage.Awakened,
                    QiInitiationExperience = world.MortalActionRules!.InitiationExperienceRequired,
                    DemoLife = cultivation.DemoLife! with { VitalityLimit = world.Time!.DemoLifeRules!.FirstRealmYears, TrueQi = 16 }
                }
            };
            simulation = new SimulationEngine(battle);
            panel.Refresh(battle);
            if (!skill.Visible || skill.Disabled) throw new InvalidOperationException("First-realm earth step was unavailable");
            skill.EmitSignal(Button.SignalName.Pressed);
            var cell = (Button)panel.FindChild("BattleCell_Left_0_2", true, false);
            if (cell.Disabled) throw new InvalidOperationException("Earth step did not allow a local destination");
            cell.EmitSignal(Button.SignalName.Pressed);
            var settled = simulation.Snapshot();
            if (settled.BoardBattle!.Fighters.Single(fighter => fighter.ActorId == actor.Id).Cell != new BattleCell(0, 2) ||
                settled.Characters[index].MortalCultivation!.DemoLife!.TrueQi != 10 ||
                !panel.CombatLogText.Contains("土遁移位"))
                throw new InvalidOperationException("Earth step did not move, report and charge the real action");
            GD.Print("DEMO_EARTH_STEP_PASS realm_guard=true real_qi=true cell_selection=true");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
