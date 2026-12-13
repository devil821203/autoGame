using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoBoardElements
{
    public static int? ImbuementCost(WorldState world, CharacterState actor)
    {
        if (world.CombatRules?.DemoChannels?.Elements is not { } rules ||
            actor.MortalCultivation is not { Stage: CultivationStage.Cultivator or CultivationStage.Divinity or CultivationStage.Immortal,
                DemoLife.TrueQi: not null }) return null;
        return DemoBoardChannels.AdjustedCastingCost(world, actor, rules.ImbuementQiCost, DemoAttribute.QiEfficiency);
    }

    internal static string? Validate(WorldState world, CharacterState actor, BoardTurn order)
    {
        if (order.Element is not { } element) return null;
        if (!Enum.IsDefined(element) || order is not { AttackTargetId: not null, EarthStep: false, Retreat: false, Reinforce: false })
            return "五行附屬性須選擇合法的攻擊目標。";
        if (ImbuementCost(world, actor) is not { } cost) return "須突破至第一境才能附加五行屬性。";
        int channelCost = order.Channel == BoardAttackChannel.Spell
            ? DemoBoardChannels.CastingCost(world, actor, order.Channel) : 0;
        return actor.MortalCultivation!.DemoLife!.TrueQi < cost + channelCost ? "真炁不足以同時施展攻擊與附屬性。" : null;
    }

    internal static void Spend(WorldState world, BoardBattle battle, CharacterState actor, DemoCombatElement element)
    {
        int cost = ImbuementCost(world, actor)!.Value;
        DemoBoardChannels.SpendTrueQi(world, actor, cost);
        ActionExecutor.Emit(world, battle.Id, "BoardElementImbued", $"{actor.Id}|{element}|{cost}");
    }

    internal static int ApplyBonuses(WorldState world, BoardBattle battle, CharacterState actor, CharacterState target,
        BoardAttackChannel channel, DemoCombatElement? element, int damage)
    {
        int counter = CounterBonus(world, battle, actor, target, element, damage);
        int weakness = DemoBoardWeaknesses.DamageBonus(world, battle, actor, target, channel, damage);
        return (int)Math.Min(int.MaxValue, (long)damage + counter + weakness);
    }

    private static int CounterBonus(WorldState world, BoardBattle battle, CharacterState actor, CharacterState target,
        DemoCombatElement? element, int damage)
    {
        if (damage == 0 || element is not { } source || world.CombatRules?.DemoChannels?.Elements is not { } rules ||
            target is not { MonsterKind: MonsterKind.Wolf, DemoWolfRank: > 0 } ||
            !DemoCombatElementRules.Counters(source, rules.RankedWolfElement))
            return 0;
        int bonus = (int)((long)damage * rules.CounterDamagePercent / 100);
        if (bonus > 0)
            ActionExecutor.Emit(world, battle.Id, "BoardElementCounter", $"{actor.Id}|{target.Id}|{source}|{rules.RankedWolfElement}|{bonus}");
        return bonus;
    }
}
