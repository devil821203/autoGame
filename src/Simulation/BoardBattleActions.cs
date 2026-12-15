using Cultivation.Domain;
using Cultivation.AI;

namespace Cultivation.Simulation;

public static class BoardBattleScenario
{
    public static WorldState Create(string name = "行者", GameConfiguration? configuration = null)
    {
        var config = configuration ?? GameConfiguration.Find();
        var w = DemoWorld.Create(configuration: config);
        w.Characters = config.Read<List<CharacterState>>("characters/board-battle.json");
        int player = w.Characters.FindIndex(c => c.Id == "player");
        if (player < 0 || string.IsNullOrWhiteSpace(name) || name.Length > 24 || name.Any(char.IsControl)) throw new ArgumentException("Invalid player name");
        w.Characters[player] = w.Characters[player] with { Name = name.Trim() };
        w.BoardRules = config.Read<BoardBattleRules>("combat/board.json");
        w.BoardBattle = new() { Fighters = config.Read<BoardScenarioSettings>("combat/formation.json").Fighters };
        WorldIntegrity.Validate(w); return w;
    }
}

internal static class BoardBattleActions
{
    internal static bool Participant(WorldState w, string id) => w.BoardBattle is { Phase: BoardBattlePhase.Active } b && b.Fighters.Any(f => f.ActorId == id);
    internal static string? Validate(WorldState w, ActionIntent i)
    {
        if (w.BoardBattle is not { Phase: BoardBattlePhase.Active } b || i.BoardTurn is not { } order ||
            i.TargetId != b.Id || order.BattleId != b.Id || order.Round != b.Round + 1 || i.ResourceId != "board-turn" ||
            i.Quantity != 1 || i.DurationTicks != 0 || i.Plan is not null || i.MissionId is not null) return "Invalid board order or round";
        var actor = b.Fighters.SingleOrDefault(f => f.ActorId == i.ActorId);
        if (actor is null || b.Orders.Any(o => o.ActorId == i.ActorId)) return "Not a combatant or turn already submitted";
        if (order.GuideWater &&
            DemoWaterGuidance.Validate(w, w.Characters.Single(character => character.Id == i.ActorId), order) is { } waterError)
            return waterError;
        if (order.Reinforce)
            return UsedCombatItem(w, b, i.ActorId, order.Round)
                ? "本輪已使用道具，無法護體。" : DemoBoardChannels.ReinforcementError(w,
                    w.Characters.Single(character => character.Id == i.ActorId), order);
        if (order.EarthStep)
            return UsedCombatItem(w, b, i.ActorId, order.Round)
                ? "本輪已使用道具，無法土遁。" : DemoEarthStep.Validate(w, b, actor, order);
        if (order.Retreat)
            return w.CombatRules?.DemoChannels?.Retreat is not null && b.Fighters.Count == 2 &&
                order is { MoveTo: null, AttackTargetId: null, TechniqueId: null, Element: null, Channel: BoardAttackChannel.Physical } &&
                !UsedCombatItem(w, b, i.ActorId, order.Round)
                ? null : "目前只能在單人對戰中提交獨立撤退指令。";
        if (order.TechniqueId is { } technique &&
            (order is not { Channel: BoardAttackChannel.Physical, AttackTargetId: not null } ||
             BoardTechniques.Technique(w, b, w.Characters.Single(character => character.Id == i.ActorId), technique, order.Round) is null))
            return "需先習得招式，並確認目標、體力及冷卻。";
        if (order.Channel != BoardAttackChannel.Physical)
        {
            if (order.AttackTargetId is null) return "靈魂或術法攻擊需要指定敵方目標。";
            if (DemoBoardChannels.SkillError(w, w.Characters.Single(character => character.Id == i.ActorId), order.Channel) is { } skillError)
                return skillError;
        }
        if (order.Element is not null &&
            DemoBoardElements.Validate(w, w.Characters.Single(character => character.Id == i.ActorId), order) is { } elementError)
            return elementError;
        if (order.MoveTo is { } cell && !BoardBattleGeometry.CanMove(actor, cell, b.Fighters)) return "Illegal move or occupied cell";
        if (order.AttackTargetId is { } target && (BoardBattleGeometry.Concealed(b, target, order.Round) ||
            !b.Fighters.Any(f => f.ActorId == target && f.Side != actor.Side && w.Characters.Single(c => c.Id == target).Health > 0)))
            return "Invalid enemy target";
        return null;
    }
    internal static string? ValidateAutoSetting(WorldState w, ActionIntent i)
    {
        bool retreat = i.Kind == ActionKind.SetBoardAutoRetreat;
        if (w.BoardBattle is not { Phase: BoardBattlePhase.Active } b || i.Source != DecisionSource.Player ||
            i.ActorId != w.ControlledCharacterId || !b.Fighters.Any(f => f.ActorId == i.ActorId) || i.TargetId != b.Id ||
            i.ResourceId != (retreat ? "auto-retreat" : "auto-combat") || i.Quantity is < 0 or > 1 ||
            i.DurationTicks != 0 || i.Plan is not null || i.MissionId is not null || i.BoardTurn is not null ||
            retreat && (b.Fighters.Count != 2 || w.CombatRules?.DemoChannels?.Retreat?.AutomaticHealthThreshold is null))
            return "Invalid battle automation setting";
        return null;
    }
    internal static void QueuePlayerAuto(WorldState w)
    {
        if (w.BoardBattle is not { Phase: BoardBattlePhase.Active } b || !b.PlayerAutoCombat && !b.PlayerAutoRetreat ||
            b.Orders.Any(o => o.ActorId == w.ControlledCharacterId) ||
            !b.Fighters.Any(f => f.ActorId == w.ControlledCharacterId) || w.Characters.Single(c => c.Id == w.ControlledCharacterId).Health == 0) return;
        string id = $"board-player-auto:{b.Id}:{w.ControlledCharacterId}:{b.Round + 1}";
        var player = w.Characters.Single(actor => actor.Id == w.ControlledCharacterId);
        bool retreat = b.PlayerAutoRetreat && NeedsRetreat(w, b, player);
        if (!retreat && !b.PlayerAutoCombat) return;
        var order = retreat ? new BoardTurn(b.Id, b.Round + 1) { Retreat = true } : AutomaticOrder(w, b, player.Id);
        var intent = new ActionIntent(id, w.ControlledCharacterId, b.Id, "board-turn", 1, 0, DecisionSource.Player,
            ActionKind.BoardTurn, BoardTurn: order);
        if (w.ProcessedIntentIds.Contains(id) || ActionValidator.Validate(w, intent) is not null) return;
        w.ProcessedIntentIds.Add(id); ActionExecutor.Execute(w, intent);
        ActionExecutor.Emit(w, id, "Decision", retreat ? "玩家已授權在生命不足時自動撤退"
            : order.Channel == BoardAttackChannel.Physical
            ? "玩家授權自動戰鬥：依可見站位選擇移動與普攻，手動當輪指令優先"
            : "玩家授權自動戰鬥：依傷害與可用資源選擇施放本輪技能，手動當輪指令優先");
    }    internal static void QueueNpc(WorldState w)
    {
        if (w.BoardBattle is not { Phase: BoardBattlePhase.Active } b) return;
        foreach (var f in b.Fighters.Where(f => f.ActorId != w.ControlledCharacterId).OrderBy(f => f.ActorId, StringComparer.Ordinal))
        {
            var actor = w.Characters.Single(c => c.Id == f.ActorId);
            if (actor.Health == 0 || b.Orders.Any(o => o.ActorId == f.ActorId) || w.Pending.Any(p => p.Intent.ActorId == f.ActorId)) continue;
            bool retreat = actor.Hostile
                ? DemoPredatorEncounters.NeedsRetreat(w, b, actor) && !UsedCombatItem(w, b, actor.Id, b.Round + 1)
                : NeedsRetreat(w, b, actor);
            var order = retreat
                ? new BoardTurn(b.Id, b.Round + 1) { Retreat = true }
                : AutomaticOrder(w, b, f.ActorId);
            var intent = new ActionIntent($"board-ai:{b.Id}:{f.ActorId}:{b.Round + 1}", f.ActorId, b.Id, "board-turn", 1, 0, DecisionSource.Npc,
                ActionKind.BoardTurn, order.Retreat ? "依自身生機與戰術保留退出本次戰鬥"
                    : order.Channel == BoardAttackChannel.Physical
                    ? "依可見站位與生命評估合法射程，先移動後攻擊"
                    : "依可見站位與自身能力選擇技能，保留最後一次施放資源", BoardTurn: order);
            w.Pending.Add(new(w.NextSequence++, intent));
        }
    }

    private static bool NeedsRetreat(WorldState world, BoardBattle battle, CharacterState actor) =>
        battle.Fighters.Count == 2 && world.CombatRules?.DemoChannels?.Retreat?.AutomaticHealthThreshold is { } threshold &&
        actor.Health > 0 && actor.Health <= threshold && !UsedCombatItem(world, battle, actor.Id, battle.Round + 1);

    private static bool UsedCombatItem(WorldState world, BoardBattle battle, string actor, int round) =>
        world.LifeSystem?.CombatUses.Any(use => use.BattleId == battle.Id && use.ActorId == actor && use.Round == round) == true;
    private static BoardTurn AutomaticOrder(WorldState world, BoardBattle battle, string actorId)
    {
        var order = BoardBattlePlanner.Choose(battle, actorId, world.Characters);
        if (order.AttackTargetId is null) return order;
        var attacker = world.Characters.Single(character => character.Id == actorId);
        var channel = DemoBoardChannels.Select(world, battle, attacker);
        if (channel != BoardAttackChannel.Physical) return order with { Channel = channel };
        if (world.CombatRules?.DemoChannels?.PhysicalTechniques is null ||
            world.StaminaRules is not { } stamina || attacker.Stamina is not { } available) return order;

        var choice = BoardTechniques.Available(world, battle, attacker).FirstOrDefault(skill =>
            available.Current - skill.StaminaCost >= stamina.FatigueThreshold);
        return choice is null ? order : order with { TechniqueId = choice.Id };
    }
    internal static void Advance(WorldState w)
    {
        if (w.BoardBattle is not { Phase: BoardBattlePhase.Active } b) return;
        CharacterState Actor(string id) => w.Characters.Single(c => c.Id == id);
        bool Finish(bool roundEnd = false)
        {
            if (b.Phase == BoardBattlePhase.Finished) return true;
            var sides = b.Fighters.Where(f => Actor(f.ActorId).Health > 0).Select(f => f.Side).Distinct().ToArray();
            if (sides.Length == 2 && (!roundEnd || b.Round < w.BoardRules!.MaximumRounds)) return false;
            b.Phase = BoardBattlePhase.Finished; b.Winner = sides.Length == 1 ? sides[0] : null;
            b.Orders.Clear(); ActionExecutor.Emit(w, b.Id, "BoardBattleEnded", b.Winner?.ToString() ?? "Draw"); return true;
        }
        if (Finish(true)) return;
        b.Round++;
        b.LastInitiative = b.Fighters.Where(f => Actor(f.ActorId).Health > 0)
            .OrderByDescending(f => DemoBoardChannels.Initiative(w, b, f, Actor(f.ActorId)))
            .ThenBy(f => f.ActorId, StringComparer.Ordinal).Select(f => f.ActorId).ToList();
        foreach (string id in b.LastInitiative)
        {
            if (Actor(id).Health == 0) continue;
            var actor = b.Fighters.Single(f => f.ActorId == id);
            var order = b.Orders.SingleOrDefault(o => o.ActorId == id)?.Order;
            ActionExecutor.Emit(w, b.Id, "BoardTurnStarted", $"{b.Round}:{id}");
            if (w.CombatRules?.DemoChannels?.PhysicalTechniques is not null && Actor(id).Stamina is { Unconscious: true })
            {
                ActionExecutor.Emit(w, b.Id, "BoardExhausted", id);
                continue;
            }
            DemoBoardWeaknesses.Perceive(w, b, actor, Actor(id));
            if (DemoBoardChannels.IsControlled(b, id, b.Round))
            {
                ActionExecutor.Emit(w, b.Id, "BoardControlSkipped", id);
                continue;
            }
            if (order?.Reinforce == true)
            {
                var caster = Actor(id);
                if (!UsedCombatItem(w, b, id, b.Round) && DemoBoardChannels.ReinforcementError(w, caster, order) is null)
                    DemoBoardChannels.Reinforce(w, b, actor, caster);
                else ActionExecutor.Emit(w, b.Id, "BoardReinforcementRejected", id);
                continue;
            }
            if (order is { EarthStep: true, MoveTo: { } destination })
            {
                if (!UsedCombatItem(w, b, id, b.Round) && DemoEarthStep.Validate(w, b, actor, order) is null)
                    DemoEarthStep.Apply(w, b, actor, destination);
                else ActionExecutor.Emit(w, b.Id, "BoardEarthStepRejected", id);
                continue;
            }
            if (order?.Retreat == true)
            {
                var pursuer = b.Fighters.Single(fighter => fighter.Side != actor.Side);
                var retreat = w.CombatRules!.DemoChannels!.Retreat!;
                var character = Actor(id);
                bool forest = character.HexPosition is { } position &&
                    w.HexMap?.Tiles.Any(tile => tile.Coord == position && tile.Forest) == true;
                int chance = retreat.Chance(DemoBoardChannels.MovementSpeed(w, actor, character),
                    DemoBoardChannels.MovementSpeed(w, pursuer, Actor(pursuer.ActorId)),
                    BoardBattleGeometry.Distance(actor.Cell, pursuer.Cell), forest);
                if (!UsedCombatItem(w, b, id, b.Round) && DemoBoardChannels.Roll(w, chance))
                {
                    b.RetreatedActorId = id;
                    b.Phase = BoardBattlePhase.Finished;
                    b.Orders.Clear();
                    ActionExecutor.Emit(w, b.Id, "BoardRetreated", id);
                    ActionExecutor.Emit(w, b.Id, "BoardBattleEnded", "Retreated");
                    return;
                }
                ActionExecutor.Emit(w, b.Id, "BoardRetreatFailed", id);
                continue;
            }
            if (order?.MoveTo is { } cell)
            {
                if (BoardBattleGeometry.CanMove(actor, cell, b.Fighters))
                {
                    actor = actor with { Cell = cell }; b.Fighters[b.Fighters.FindIndex(f => f.ActorId == id)] = actor;
                    ActionExecutor.Emit(w, b.Id, "BoardMoved", $"{id}:{cell.Row},{cell.Depth}");
                }
                else ActionExecutor.Emit(w, b.Id, "BoardMoveRejected", id);
            }
            if (order?.AttackTargetId is { } targetId && !UsedCombatItem(w, b, id, b.Round))
            {
                if (BoardBattleGeometry.Concealed(b, targetId, b.Round))
                {
                    ActionExecutor.Emit(w, b.Id, "BoardTargetConcealed", $"{id}->{targetId}");
                    continue;
                }
                var enemies = b.Fighters.Where(f => f.Side != actor.Side && Actor(f.ActorId).Health > 0 &&
                    !BoardBattleGeometry.Concealed(b, f.ActorId, b.Round)).ToArray();
                var target = enemies.SingleOrDefault(f => f.ActorId == targetId);
                if (target is not null && BoardBattleGeometry.CanTarget(actor, target, enemies) &&
                    DemoBoardChannels.SkillError(w, Actor(id), order.Channel) is null &&
                    DemoBoardElements.Validate(w, Actor(id), order) is null &&
                    (!order.GuideWater || DemoWaterGuidance.Validate(w, Actor(id), order) is null))
                {
                    var attacker = Actor(id);
                    var defender = Actor(targetId);
                    MethodSkillDefinition? technique = null;
                    if (order.TechniqueId is { } requested)
                    {
                        technique = BoardTechniques.Technique(w, b, attacker, requested, b.Round);
                        if (technique is null)
                        {
                            ActionExecutor.Emit(w, b.Id, "BoardAttackRejected", $"{id}->{targetId}:招式條件已改變");
                            continue;
                        }
                        BoardTechniques.Spend(w, b, attacker, technique);
                    }
                    if (order.Element is { } element)
                    {
                        DemoBoardElements.Spend(w, b, Actor(id), element);
                        attacker = Actor(id);
                    }
                    DemoBoardChannels.Reveal(b, id);
                    bool hits = DemoBoardChannels.Hits(w, attacker, defender, order.Channel);
                    int damagePercent = hits ? DemoBoardChannels.CriticalDamagePercent(w) : 100;
                    int damage = 0;
                    if (order.Channel != BoardAttackChannel.Physical)
                        damage = DemoBoardChannels.Apply(w, b, attacker, defender, order.Channel, hits, damagePercent, order.Element);
                    else if (hits)
                    {
                        var attack = CharacterProgression.Stats(attacker, w.Advancement);
                        var defense = CharacterProgression.Stats(defender, w.Advancement);
                        int physicalDefense = DemoBoardChannels.PhysicalDefense(w, b, targetId, defense.Defense);
                        int resistance = DemoBoardChannels.DefenseAfterPenetration(w, order.Channel, physicalDefense);
                        int power = technique is null ? attack.Attack : BoardTechniques.Attack(w, attacker, technique, attack.Attack);
                        damage = CombatMath.Damage(power, resistance,
                            defenseScale: w.CombatRules?.PhysicalDefenseScale, damagePercent: damagePercent);
                        damage = DemoBoardElements.ApplyBonuses(w, b, attacker, defender, order.Channel, order.Element, damage);
                    }
                    if (hits)
                    {
                        int index = w.Characters.FindIndex(c => c.Id == targetId);
                        w.Characters[index] = defender with { Health = Math.Max(0, defender.Health - damage) };
                        DemoInjuries.RecordDamage(w, b, defender, order.Channel, damage);
                        EventDecisions.Request(w,targetId,DecisionTrigger.StateChanged);
                        if (order.Channel == BoardAttackChannel.Physical) EquipmentDurabilityActions.CombatHit(w,b.Id,id,targetId,damage);
                        if (technique is not null && damage > 0) BoardTechniques.Practice(w, b, id, technique);
                        DemoBoardWeaknesses.Observe(w, b, attacker, defender, order.Channel, damage);
                        if (order.GuideWater && damage > 0 && damage < defender.Health)
                            DemoWaterGuidance.Push(w, b, target, id);
                        if (damagePercent > 100)
                            ActionExecutor.Emit(w, b.Id, "BoardCriticalHit", $"{id}->{targetId}:{order.Channel}");
                        ActionExecutor.Emit(w, b.Id, "BoardAttacked", $"{id}->{targetId}:{damage}");
                        if (order.Channel == BoardAttackChannel.Spirit && damage < defender.Health)
                            DemoBoardChannels.ApplySpiritControl(w, b, attacker, w.Characters[index]);
                    }
                    else ActionExecutor.Emit(w, b.Id, "BoardAttackMissed", $"{id}->{targetId}:{order.Channel}");
                }
                else ActionExecutor.Emit(w, b.Id, "BoardAttackRejected", $"{id}->{targetId}:目標已失能或不符當下射程");
            }
            if (Finish()) break;
        }
        if (b.Phase == BoardBattlePhase.Active) LifeActions.Effects(w, b.Id, b.Round);
        Finish(true);
        b.Orders.Clear();
    }
}




