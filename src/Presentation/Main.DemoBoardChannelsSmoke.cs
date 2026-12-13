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
            var world = PlayableDemoScenario.Create("戰鬥屬性驗收", 73419, role, appearanceId: "wanderer_female");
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
            var manual = (CheckButton)board.FindChild("BoardManualOrders", true, false);
            if (!manual.IsVisibleInTree() || manual.ButtonPressed)
                throw new InvalidOperationException("The Demo did not start with autonomous battle controls");
            manual.ButtonPressed = true;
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
            board.ShowResolvedRound(() =>
            {
                simulation.Step();
                board.Refresh(simulation.Snapshot());
            });
            var settled = simulation.Snapshot();
            board.Refresh(settled);
            if (settled.Events.Count(item => item.ActionId == "ui-demo-channel" && item.Kind == "BoardChannelAttack" &&
                item.Detail.Contains("|Spirit|", StringComparison.Ordinal)) != 1 ||
                !board.CombatLogText.Contains("靈魂攻擊", StringComparison.Ordinal) ||
                !board.CombatLogText.Contains("會心一擊", StringComparison.Ordinal) ||
                !board.CombatLogText.Contains("受魂擾", StringComparison.Ordinal))
                throw new InvalidOperationException("Board channel did not dispatch and display the resolved skill");
            var caster = settled.BoardBattle!.Fighters.Single(fighter => fighter.ActorId == actor.Id);
            var casterCell = (Button)board.FindChild($"BattleCell_{caster.Side}_{caster.Cell.Row}_{caster.Cell.Depth}", true, false);
            if (casterCell.Icon is not AtlasTexture || casterCell.Icon != board.WandererFrame("wanderer_female", WandererBattlePose.Cast))
                throw new InvalidOperationException("A real spirit attack did not use the selected female casting pose");
            GD.Print("DEMO_WANDERER_CAST_POSE_PASS actual_channel=true selected_appearance=female");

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
            board.ShowResolvedRound(() =>
            {
                simulation.Step();
                board.Refresh(simulation.Snapshot());
            });
            var missed = simulation.Snapshot();
            board.Refresh(missed);
            if (missed.Characters.Single(item => item.Id == wolf.Id).Health != wolf.Health ||
                missed.Characters[actorIndex].MortalCultivation!.DemoLife!.TrueQi != 16 - rules.TrueQiCost - rules.Elements!.ImbuementQiCost ||
                !board.CombatLogText.Contains("未命中", StringComparison.Ordinal) ||
                !board.CombatLogText.Contains("附加金屬性", StringComparison.Ordinal) ||
                missed.Events.Any(item => item.ActionId == "ui-demo-channel" && item.Kind == "BoardElementCounter"))
                throw new InvalidOperationException("Board did not display a spell miss with its casting cost");
            if (casterCell.Icon != board.WandererFrame("wanderer_female", WandererBattlePose.Cast))
                throw new InvalidOperationException("An actual paid spell that missed lost its casting pose");
            GD.Print("DEMO_BOARD_ELEMENTS_PASS mortal_hidden=true selection_visible=true combined_cost_paid=true neutral_wolf=true");
            GD.Print("DEMO_BOARD_ACCURACY_PASS missed=true cost_paid=true target_unchanged=true");
            GD.Print("DEMO_BOARD_CRITICAL_PASS spirit_selected=true critical_visible=true");
            GD.Print("DEMO_BOARD_CONTROL_PASS status_visible=true");
            GD.Print("DEMO_BOARD_CHANNELS_PASS mortal_hidden=true cultivator_selection=true skill_settled=true");
            board.Hide();
            VerifyDemoWeaknessRecognition(role);
            VerifyCombatMedicine(battle, actorIndex);
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void VerifyDemoWeaknessRecognition(DemoStartingRole role)
    {
        var world = PlayableDemoScenario.Create("弱點辨識驗收", 73419, role);
        var map = world.HexMap!;
        var habitat = map.DemoSpiritDeposits!.Deposits[0].Cell;
        var region = RegionGeometry.At(map, habitat)!;
        var origin = map.Tiles.First(tile => tile.Coord.IsAdjacentTo(habitat) && HexNavigation.Passable(tile) &&
            RegionGeometry.At(map, tile.Coord)?.Id == region.Id);
        int index = world.Characters.FindIndex(person => person.Id == world.ControlledCharacterId);
        var player = world.Characters[index] with
        {
            HexPosition = origin.Coord, RegionId = region.Id, DemoLocationId = RegionGeometry.LocalPlace(map, origin.Coord), BaseAttack = 18
        };
        world.Characters[index] = player;
        var danger = map.DemoWildlifeDanger!;
        map.DemoWildlifeDanger = danger with
        {
            Plains = 100,
            HuntEncounter = danger.HuntEncounter! with { MinimumDanger = 1, TravelMaximumChancePercent = 100, WolfHealth = 70 }
        };
        var rules = world.CombatRules!.DemoChannels!;
        world.CombatRules = world.CombatRules with { DemoChannels = rules with { Hit = null, Critical = null } };
        var travel = new ActionIntent("weakness-ui-travel", player.Id, habitat.ToString(), "travel", 1, 0,
            DecisionSource.Player, ActionKind.Travel);
        var simulation = new SimulationEngine(world);
        simulation.Submit(travel);
        simulation.AdvanceTo(HexNavigation.Duration(world, player, travel.TargetId) * DiscreteTime.SecondsPerStep(world));
        var battle = simulation.Snapshot();
        var wolf = battle.Characters.Single(character => character.DemoWolfRank > 0);
        var front = battle.BoardBattle!.Fighters.Single(fighter => fighter.ActorId == player.Id).Cell;
        int enemy = battle.BoardBattle.Fighters.FindIndex(fighter => fighter.ActorId == wolf.Id);
        battle.BoardBattle.Fighters[enemy] = battle.BoardBattle.Fighters[enemy] with { Cell = front };
        simulation = new SimulationEngine(battle);
        var board = new BoardBattlePanel { ReadWorld = () => simulation.Snapshot() };
        AddChild(board);
        board.Requested += order => simulation.Submit(order);
        board.Refresh(battle);
        var manual = (CheckButton)board.FindChild("BoardManualOrders", true, false);
        manual.ButtonPressed = true;
        var targets = (OptionButton)board.FindChild("BoardAttackTargets", true, false);
        int hits = rules.Elements!.RankedWolfWeakness!.ObservationHits;
        for (int indexHit = 1; indexHit <= hits; indexHit++)
        {
            if (!targets.IsVisibleInTree() || targets.ItemCount != 2 || targets.GetItemText(1).Contains("已識別弱點"))
                throw new InvalidOperationException("A weakness was shown before it was observed");
            board.ChooseAttackTarget(wolf.Id);
            board.PressAttackButton();
            simulation.Step();
            board.Refresh(simulation.Snapshot());
        }
        if (targets.ItemCount != 2 || !targets.GetItemText(1).Contains("已識別弱點") || !board.CombatLogText.Contains("已識別"))
            throw new InvalidOperationException("Actual attacks did not reveal the known weakness in the visible UI");
        battle.Characters[index].MortalCultivation!.BaseAttributes[MortalAttribute.Sensitivity] = 100;
        simulation = new SimulationEngine(battle);
        board.Refresh(battle);
        board.SubmitTurn();
        simulation.Step();
        var perceived = simulation.Snapshot();
        board.Refresh(perceived);
        if (targets.ItemCount != 2 || !targets.GetItemText(1).Contains("已識別弱點") ||
            perceived.BoardBattle!.WeaknessObservations?.Any(observation => observation.ObserverId == player.Id &&
                observation is { Perceived: true, SuccessfulHits: 0 }) != true)
            throw new InvalidOperationException("Effective perception did not reveal the visible weakness before attacking");
        GD.Print("DEMO_BOARD_WEAKNESS_PASS unknown_hidden=true observed_visible=true actual_hits=true perception_without_attack=true");
        board.Hide();
    }

    private void VerifyCombatMedicine(WorldState initial, int actorIndex)
    {
        var fixture = WorldCodec.Clone(initial);
        var player = fixture.Characters[actorIndex];
        fixture.Characters[actorIndex] = player with { Health = 70 };
        fixture.DemoAttributes = fixture.DemoAttributes! with
        {
            Attributes = fixture.DemoAttributes.Attributes.Select(rule => rule.Id == DemoAttribute.SpiritEfficiency
                ? rule with { BaseValue = 100 } : rule).ToArray()
        };
        fixture.Ledger.Add(new(fixture.NextSequence++, fixture.Clock.Tick, "medicine-ui-dose", "$genesis", player.Id,
            "bleeding-powder", 1, "Genesis"));
        var simulation = new SimulationEngine(fixture);
        var board = new BoardBattlePanel { ReadWorld = () => simulation.Snapshot() };
        AddChild(board);
        board.Requested += order => simulation.ExecutePlayerActivity(order);
        board.Refresh(fixture);
        var button = (Button)board.FindChild("BoardCombatMedicine", true, false);
        if (!button.IsVisibleInTree() || button.Disabled || !button.TooltipText.Contains("25 點"))
            throw new InvalidOperationException("The playable board did not offer the capped combat medicine");
        button.EmitSignal(Button.SignalName.Pressed);
        var after = simulation.Snapshot();
        if (Inventory.Balance(after, player.Id, "bleeding-powder") != 0 ||
            after.LifeSystem!.Effects.Single(effect => effect.ActorId == player.Id).BonusHealing != 25)
            throw new InvalidOperationException("Combat medicine was not consumed or did not store the announced effect");
        GD.Print("DEMO_BOARD_MEDICINE_PASS visible=true consumed=true capped_effect=true");
    }
}
