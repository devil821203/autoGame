using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoWaterGuidance
{
    public static int? Cost(WorldState world, CharacterState actor)
    {
        if (world.CombatRules?.DemoChannels?.WaterGuidance != true ||
            DemoBoardElements.ImbuementCost(world, actor) is not { } imbuement ||
            world.HexMap is not { } map) return null;

        var origin = HexNavigation.Position(map, actor);
        bool hasWater = (map.RiverNetwork is not null &&
            origin.Neighbors().Any(cell => RegionGeometry.HasRiverEdge(map, origin, cell))) ||
            map.Tiles.Any(tile => tile.Terrain == HexTerrain.Lake && tile.Coord.IsAdjacentTo(origin));
        return hasWater ? imbuement + DemoBoardChannels.CastingCost(world, actor, BoardAttackChannel.Spell) : null;
    }

    internal static bool IsWaterOrder(BoardTurn order) => order is
    {
        MoveTo: null, AttackTargetId: not null, Channel: BoardAttackChannel.Spell, Element: DemoCombatElement.Water,
        EarthStep: false, Reinforce: false, Retreat: false, TechniqueId: null
    };

    internal static string? Validate(WorldState world, CharacterState actor, BoardTurn order)
    {
        if (!IsWaterOrder(order)) return "御水需在原地對敵施展。";
        if (Cost(world, actor) is not { } cost) return "御水需突破第一境並靠近河川或湖泊。";
        return actor.MortalCultivation!.DemoLife!.TrueQi < cost ? "真炁不足以御水。" : null;
    }

    internal static void Push(WorldState world, BoardBattle battle, BoardFighter target, string casterId)
    {
        var destination = target.Cell with { Depth = target.Cell.Depth + 1 };
        if (!BoardBattleGeometry.CanMove(target, destination, battle.Fighters)) return;
        battle.Fighters[battle.Fighters.FindIndex(fighter => fighter.ActorId == target.ActorId)] = target with { Cell = destination };
        ActionExecutor.Emit(world, battle.Id, "BoardWaterPushed", $"{casterId}|{target.ActorId}");
    }
}
