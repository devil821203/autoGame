using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoEarthStep
{
    public static int? Cost(WorldState world, CharacterState actor)
    {
        if (world.CombatRules?.DemoChannels?.EarthStep is not { } rules ||
            actor.MortalCultivation is not { Stage: CultivationStage.Cultivator or CultivationStage.Divinity or CultivationStage.Immortal,
                DemoLife.TrueQi: not null } || world.HexMap is not { } map)
            return null;
        var cell = HexNavigation.Position(map, actor);
        return map.Tiles.Any(tile => tile.Coord == cell && HexNavigation.Passable(tile))
            ? DemoBoardChannels.AdjustedCastingCost(world, actor, rules.TrueQiCost, DemoAttribute.QiEfficiency)
            : null;
    }

    internal static string? Validate(WorldState world, BoardBattle battle, BoardFighter fighter, BoardTurn order)
    {
        if (order is not { EarthStep: true, MoveTo: { } cell, AttackTargetId: null, TechniqueId: null,
                Retreat: false, Reinforce: false, Element: null, Channel: BoardAttackChannel.Physical } ||
            world.CombatRules?.DemoChannels?.EarthStep is not { } rules)
            return "土遁需獨立指定移動位置。";
        var actor = world.Characters.Single(character => character.Id == fighter.ActorId);
        if (Cost(world, actor) is not { } cost)
            return "須突破至第一境並站在可通行陸地。";
        if (actor.MortalCultivation!.DemoLife!.TrueQi < cost) return "真炁不足，無法土遁。";
        int distance = Math.Abs(fighter.Cell.Row - cell.Row) + Math.Abs(fighter.Cell.Depth - cell.Depth);
        return !cell.InBounds || distance <= 0 || distance > rules.Distance ||
            battle.Fighters.Any(other => other.ActorId != fighter.ActorId && other.Side == fighter.Side && other.Cell == cell)
            ? "土遁終點已占用或超出距離。" : null;
    }

    internal static void Apply(WorldState world, BoardBattle battle, BoardFighter fighter, BattleCell destination)
    {
        var actor = world.Characters.Single(character => character.Id == fighter.ActorId);
        var rules = world.CombatRules!.DemoChannels!.EarthStep!;
        int cost = Cost(world, actor)!.Value;
        DemoBoardChannels.SpendTrueQi(world, actor, cost);
        battle.Fighters[battle.Fighters.FindIndex(item => item.ActorId == fighter.ActorId)] = fighter with { Cell = destination };
        DemoBoardChannels.Conceal(battle, actor.Id, rules.ConcealedRounds);
        ActionExecutor.Emit(world, battle.Id, "BoardEarthStepUsed", $"{actor.Id}|{cost}");
    }
}
