using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private void VerifyDemoBoardChannels()
    {
        try
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("戰鬥屬性驗收", 73419, role);
            var wolf = world.Characters.Single(actor => actor.MonsterKind == MonsterKind.Wolf);
            var den = world.HexMap!.NodeHistory!.Single(node => node.Kind == HexWorldNodeKind.MonsterDen);
            int actorIndex = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var actor = world.Characters[actorIndex] with { HexPosition = den.Anchor, DemoLocationId = "dungeon" };
            world.Characters[actorIndex] = actor;
            var simulation = new SimulationEngine(world);
            simulation.Submit(new("ui-demo-channel", actor.Id, wolf.Id, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
            simulation.AdvanceTo(simulation.WorldTimeSeconds!.Value);
            var board = new BoardBattlePanel { ReadWorld = () => simulation.Snapshot() };
            AddChild(board);
            board.Requested += intent => simulation.Submit(intent);
            var battle = simulation.Snapshot();
            board.Refresh(battle);
            var channel = (OptionButton)board.FindChild("AttackChannel", true, false);
            var element = (OptionButton)board.FindChild("AttackElement", true, false);
            var attack = (Button)board.FindChild("BoardAttack", true, false);
            if (channel.IsVisibleInTree() || element.IsVisibleInTree())
                throw new InvalidOperationException("Mortal board presented active spirit, spell or elemental skills");
            if (!attack.IsVisibleInTree()) throw new InvalidOperationException("Ordinary attacks are hidden in the playable Demo");

            var cultivation = battle.Characters[actorIndex].MortalCultivation!;
            battle.Characters[actorIndex] = battle.Characters[actorIndex] with
            {
                MortalCultivation = cultivation with
                {
                    Stage = CultivationStage.Cultivator, Awakening = QiAwakeningStage.Awakened,
                    QiInitiationExperience = battle.MortalActionRules!.InitiationExperienceRequired,
                    DemoLife = cultivation.DemoLife! with { VitalityLimit = battle.Time!.DemoLifeRules!.FirstRealmYears, TrueQi = 16 }
                }
            };
            var rules = battle.CombatRules!.DemoChannels!;
            battle.CombatRules = battle.CombatRules with { DemoChannels = rules with { Critical = new(100, 150), Control = new(5, 1) } };
            battle.DemoAttributes = battle.DemoAttributes! with
            {
                Attributes = battle.DemoAttributes.Attributes.Select(rule => rule.Id == DemoAttribute.SpiritControl
                    ? rule with { BaseValue = 100 } : rule).ToArray()
            };
            simulation = new SimulationEngine(battle);
            board.Refresh(battle);
            if (!channel.IsVisibleInTree() || channel.Disabled || channel.ItemCount != 3)
                throw new InvalidOperationException("The attack selector is hidden or unavailable in the playable Demo");
            board.ChooseAttackTarget(wolf.Id);
            channel.Select((int)BoardAttackChannel.Spirit);
            channel.EmitSignal(OptionButton.SignalName.ItemSelected, (long)BoardAttackChannel.Spirit);
            if (!attack.IsVisibleInTree() || attack.Disabled)
                throw new InvalidOperationException("A legal selected spirit attack could not be submitted");
            board.PressAttackButton();
            simulation.Step();
            var settled = simulation.Snapshot();
            board.Refresh(settled);
            if (settled.Events.Count(item => item.ActionId == "ui-demo-channel" && item.Kind == "BoardChannelAttack" &&
                item.Detail.Contains("|Spirit|", StringComparison.Ordinal)) != 1 ||
                !board.CombatLogText.Contains("靈魂攻擊", StringComparison.Ordinal) ||
                !board.CombatLogText.Contains("會心一擊", StringComparison.Ordinal) ||
                !board.CombatLogText.Contains("受魂擾", StringComparison.Ordinal))
                throw new InvalidOperationException("Board channel did not dispatch and display the resolved skill");

            battle.CombatRules = battle.CombatRules with { DemoChannels = rules with { Hit = new(100, 0, 2) } };
            battle.DemoAttributes = battle.DemoAttributes! with
            {
                Attributes = battle.DemoAttributes.Attributes.Select(rule => rule.Id switch
                {
                    DemoAttribute.QiPrecision => rule with { BaseValue = 0 },
                    DemoAttribute.QiSense => rule with { BaseValue = 100 },
                    _ => rule
                }).ToArray()
            };
            simulation = new SimulationEngine(battle);
            board.Refresh(battle);
            board.ChooseAttackTarget(wolf.Id);
            channel.Select((int)BoardAttackChannel.Spell);
            channel.EmitSignal(OptionButton.SignalName.ItemSelected, (long)BoardAttackChannel.Spell);
            int metal = element.GetItemIndex((int)DemoCombatElement.Metal);
            if (!element.IsVisibleInTree() || element.ItemCount != 6 || metal < 0)
                throw new InvalidOperationException("The first-realm elemental choice was not visible");
            element.Select(metal);
            element.EmitSignal(OptionButton.SignalName.ItemSelected, (long)metal);
            board.PressAttackButton();
            simulation.Step();
            var missed = simulation.Snapshot();
            board.Refresh(missed);
            if (missed.Characters.Single(item => item.Id == wolf.Id).Health != wolf.Health ||
                missed.Characters[actorIndex].MortalCultivation!.DemoLife!.TrueQi != 16 - rules.TrueQiCost - rules.Elements!.ImbuementQiCost ||
                !board.CombatLogText.Contains("未命中", StringComparison.Ordinal) ||
                !board.CombatLogText.Contains("附加金屬性", StringComparison.Ordinal) ||
                missed.Events.Any(item => item.ActionId == "ui-demo-channel" && item.Kind == "BoardElementCounter"))
                throw new InvalidOperationException("Board did not display a spell miss with its casting cost");
            GD.Print("DEMO_BOARD_ELEMENTS_PASS mortal_hidden=true selection_visible=true combined_cost_paid=true neutral_wolf=true");
            GD.Print("DEMO_BOARD_ACCURACY_PASS missed=true cost_paid=true target_unchanged=true");
            GD.Print("DEMO_BOARD_CRITICAL_PASS spirit_selected=true critical_visible=true");
            GD.Print("DEMO_BOARD_CONTROL_PASS status_visible=true");
            GD.Print("DEMO_BOARD_CHANNELS_PASS mortal_hidden=true cultivator_selection=true skill_settled=true");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
