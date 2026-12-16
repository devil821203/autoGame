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
            if (simulator.SetPlayerBoardTechniques(player, [skill]) is null)
                throw new InvalidOperationException("An unlearned technique accepted configuration");
            if (!world.Methods!.Learners.TryGetValue(player, out var skills))
                world.Methods.Learners.Add(player, skills = new(StringComparer.Ordinal));
            skills.Add(skill, 1);
            simulator = new SimulationEngine(world);
            var loadoutPanel = new MortalCultivationPanel { ReadWorld = () => simulator.Snapshot() };
            AddChild(loadoutPanel);
            loadoutPanel.BoardTechniquesChanged += (actorId, selected) =>
            {
                if (simulator.SetPlayerBoardTechniques(actorId, selected) is { } error)
                    throw new InvalidOperationException(error);
            };
            loadoutPanel.Refresh(simulator.Snapshot());
            var list = loadoutPanel.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>()
                .Single(box => Enumerable.Range(0, box.ItemCount).Any(n => box.GetItemText(n) == "柳溪劍法"));
            int sword = Enumerable.Range(0, list.ItemCount).Single(n => list.GetItemText(n) == "柳溪劍法");
            list.Select(sword);
            list.EmitSignal(OptionButton.SignalName.ItemSelected, sword);
            var equip = loadoutPanel.FindChildren("*", "Button", true, false).OfType<Button>().Single(b => b.Text == "配置招式");
            if (!equip.Visible || equip.Disabled) throw new InvalidOperationException("The learned skill could not be selected");
            equip.EmitSignal(Button.SignalName.Pressed);
            loadoutPanel.QueueFree();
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
            var action = (Button)panel.FindChild("UseBoardTechnique", true, false);
            var withoutLoadout = WorldCodec.Clone(battle);
            withoutLoadout.Characters[index] = withoutLoadout.Characters[index] with { ConfiguredBoardTechniques = [] };
            panel.Refresh(withoutLoadout);
            if (action.Visible || simulator.SetPlayerBoardTechniques(player, []) is null)
                throw new InvalidOperationException("Combat allowed an unequipped technique or a mid-battle loadout change");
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
            VerifyHumanOpponentReaction(world, player);

            GD.Print("DEMO_BOARD_TECHNIQUE_PASS learned_only=true real_stamina=true activity_log=true");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void VerifyHumanOpponentReaction(WorldState original, string player)
    {
        var world = WorldCodec.Clone(original);
        var attacker = world.Characters.Single(actor => actor.Id == player);
        int rivalIndex = world.Characters.FindIndex(actor => actor.Id != player &&
            actor.MonsterKind == MonsterKind.None && actor.OrganizationId is null && actor.Health == 100);
        var rival = world.Characters[rivalIndex] with
        {
            Hostile = true,
            RegionId = attacker.RegionId,
            DemoLocationId = attacker.DemoLocationId,
            HexPosition = attacker.HexPosition,
            DemoAppearanceId = "wanderer_female",
            DemoAppearanceParts = null
        };
        world.Characters[rivalIndex] = rival;
        var simulation = new SimulationEngine(world);
        if (simulation.SetPlayerBoardTechniques(player, ["LiuxiSword"]) is { } skillError)
            throw new InvalidOperationException(skillError);
        simulation.Submit(new("ui-wanderer-opponent", player, rival.Id, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
        simulation.AdvanceTo(simulation.WorldTimeSeconds!.Value);
        var board = new BoardBattlePanel { ReadWorld = simulation.Snapshot };
        AddChild(board);
        board.Requested += intent => simulation.Submit(intent);
        var initial = simulation.Snapshot();
        if (initial.BoardBattle is null) throw new InvalidOperationException("The human opponent did not join the actual battle.");
        board.Refresh(initial);
        var manual = (CheckButton)board.FindChild("BoardManualOrders", true, false);
        if (manual.Visible) manual.ButtonPressed = true;
        var technique = (Button)board.FindChild("UseBoardTechnique", true, false);
        if (!technique.Visible || technique.Disabled)
            throw new InvalidOperationException("The actual human opponent was outside the learned technique's reach.");
        WorldState? settled = null;
        string? digest = null;
        board.ShowResolvedRound(() =>
        {
            technique.EmitSignal(Button.SignalName.Pressed);
            simulation.Step();
            settled = simulation.Snapshot();
            digest = WorldCodec.Digest(settled);
            board.Refresh(settled);
        });
        if (settled?.BoardBattle is not { } battle || settled.Characters[rivalIndex].Health >= rival.Health ||
            WorldCodec.Digest(settled) != digest)
            throw new InvalidOperationException("The human opponent did not take a real hit or presentation altered the world.");
        var fighter = battle.Fighters.Single(item => item.ActorId == rival.Id);
        var cell = (Button)board.FindChild($"BattleCell_{fighter.Side}_{fighter.Cell.Row}_{fighter.Cell.Depth}", true, false);
        var hurt = board.WandererFrame("wanderer_female", WandererBattlePose.Hurt);
        var strike = board.WandererFrame("wanderer_female", WandererBattlePose.Strike);
        if (cell.Icon is not AtlasTexture || cell.Icon != hurt && cell.Icon != strike)
            throw new InvalidOperationException("The visible human opponent did not use its own real-round appearance.");
        board.QueueFree();
        GD.Print("DEMO_WANDERER_NPC_POSE_PASS actual_battle=true selected_appearance=female unchanged_world=true");
    }
}
