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
            var reinforcement = (Button)panel.FindChild("BoardReinforce", true, false);
            if (skill.Visible || reinforcement.Visible) throw new InvalidOperationException("A mortal could see an actionable first-realm technique");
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
            if (!reinforcement.Visible || reinforcement.Disabled) throw new InvalidOperationException("First-realm reinforcement was unavailable");
            reinforcement.EmitSignal(Button.SignalName.Pressed);
            var guarded = simulation.Snapshot();
            if (guarded.Characters[index].MortalCultivation!.DemoLife!.TrueQi != 10 ||
                guarded.BoardBattle!.DemoReserves?[actor.Id].ReinforcedThroughRound != 2 ||
                !panel.CombatLogText.Contains("施展護體"))
                throw new InvalidOperationException("Reinforcement did not apply, report and charge the real action");
            GD.Print("DEMO_REINFORCEMENT_PASS realm_guard=true real_qi=true saved_duration=true");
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
            VerifyDemoWaterGuidance(role);
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void VerifyDemoWaterGuidance(DemoStartingRole role)
    {
        var world = PlayableDemoScenario.Create("御水視窗驗收", 73419, role);
        var map = world.HexMap!;
        var river = map.RiverNetwork!.Reaches.First(reach =>
            map.Tiles.Any(tile => tile.Coord == reach.From && HexNavigation.Passable(tile)) &&
            !map.Sites.Any(site => site.Anchor == reach.From));
        var cell = river.From;
        string region = RegionGeometry.At(map, cell)!.Id;
        string place = RegionGeometry.LocalPlace(map, cell);
        world.Characters.Add(new CharacterState("water-target", "御水試煉對手")
        {
            Hostile = true, Health = 80, RegionId = region, DemoLocationId = place, HexPosition = cell,
            Stamina = new(world.StaminaRules!.Maximum), Mindset = world.MindsetRules?.Initial
        });
        int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
        var actor = world.Characters[index] with { HexPosition = cell, RegionId = region, DemoLocationId = place };
        world.Characters[index] = actor;
        world.CombatRules = world.CombatRules! with
        {
            DemoChannels = world.CombatRules.DemoChannels! with { Hit = null, Critical = null }
        };
        var simulation = new SimulationEngine(world);
        simulation.Submit(new("ui-water-battle", actor.Id, "water-target", "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
        simulation.AdvanceTo(simulation.WorldTimeSeconds!.Value);
        var panel = new BoardBattlePanel { ReadWorld = () => simulation.Snapshot() };
        AddChild(panel);
        panel.Requested += order =>
        {
            simulation.Submit(order);
            simulation.Step();
        };
        panel.Refresh(simulation.Snapshot());
        var water = (Button)panel.FindChild("BoardGuideWater", true, false);
        if (water.Visible) throw new InvalidOperationException("Mortal river combat offered water guidance");
        var state = simulation.Snapshot();
        var cultivation = actor.MortalCultivation!;
        state.Characters[index] = actor with
        {
            MortalCultivation = cultivation with
            {
                Stage = CultivationStage.Cultivator, Awakening = QiAwakeningStage.Awakened,
                QiInitiationExperience = world.MortalActionRules!.InitiationExperienceRequired,
                DemoLife = cultivation.DemoLife! with { VitalityLimit = world.Time!.DemoLifeRules!.FirstRealmYears, TrueQi = 30 }
            }
        };
        simulation = new SimulationEngine(state);
        panel.Refresh(state);
        var manual = (CheckButton)panel.FindChild("BoardManualOrders", true, false);
        manual.ButtonPressed = true;
        panel.ChooseAttackTarget("water-target");
        int cost = DemoWaterGuidance.Cost(state, state.Characters[index])!.Value;
        if (!water.IsVisibleInTree() || water.Disabled) throw new InvalidOperationException("Riverside cast unavailable in manual orders");
        water.EmitSignal(Button.SignalName.Pressed);
        var result = simulation.Snapshot();
        panel.Refresh(result);
        if (result.BoardBattle!.Fighters.Single(fighter => fighter.ActorId == "water-target").Cell != new BattleCell(0, 1) ||
            result.Characters[index].MortalCultivation!.DemoLife!.TrueQi != 30 - cost ||
            !panel.CombatLogText.Contains("御水將", StringComparison.Ordinal))
            throw new InvalidOperationException("Water guidance did not push, report or charge through the normal player button");
        GD.Print("DEMO_WATER_GUIDANCE_PASS riverside_source=true real_qi=true forced_step=true mortal_guard=true");
    }
}
