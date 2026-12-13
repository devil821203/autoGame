using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoBoardChannels
{
    private static readonly DemoBattleReserve Empty = new(0, 0, 0);

    public static string? SkillError(WorldState world, CharacterState actor, BoardAttackChannel channel)
    {
        if (channel == BoardAttackChannel.Physical) return null;
        if (!Enum.IsDefined(channel) || world.CombatRules?.DemoChannels is not { } rules || world.DemoAttributes is null ||
            world.BoardBattle is not { } battle)
            return "此傷害方式尚未開啟。";
        if (actor.MortalCultivation?.Stage is not (CultivationStage.Cultivator or CultivationStage.Divinity or CultivationStage.Immortal))
            return "首次突破後才能主動施展靈魂與術法技能。";
        if (channel == BoardAttackChannel.Spell && (actor.MortalCultivation.DemoLife?.TrueQi ?? 0) < rules.TrueQiCost)
            return "真炁不足。";
        if (channel == BoardAttackChannel.Spirit &&
            Stat(world, actor, DemoAttribute.SpiritEnergy) - Reserve(battle, actor.Id).SpentSpirit < rules.SpiritCost)
            return "本場可用神元不足。";
        return null;
    }

    internal static int Apply(WorldState world, BoardBattle battle, CharacterState actor, CharacterState target, BoardAttackChannel channel)
    {
        var rules = world.CombatRules!.DemoChannels!;
        var barrier = Reserve(battle, target.Id);
        int reduced;
        int blocked;
        if (channel == BoardAttackChannel.Spirit)
        {
            var charge = Reserve(battle, actor.Id);
            Set(battle, actor.Id, charge with { SpentSpirit = checked(charge.SpentSpirit + rules.SpiritCost) });
            reduced = CombatMath.Damage(Stat(world, actor, DemoAttribute.SpiritAttack),
                Stat(world, target, DemoAttribute.SpiritDefense), defenseScale: rules.SpiritDefenseScale);
            blocked = Math.Min(reduced, Math.Max(0, Stat(world, target, DemoAttribute.SpiritShield) - barrier.SpiritAbsorbed));
            if (blocked > 0) Set(battle, target.Id, barrier with { SpiritAbsorbed = checked(barrier.SpiritAbsorbed + blocked) });
        }
        else
        {
            var cultivation = actor.MortalCultivation!;
            int index = world.Characters.FindIndex(character => character.Id == actor.Id);
            world.Characters[index] = actor with
            {
                MortalCultivation = cultivation with { DemoLife = cultivation.DemoLife! with
                {
                    TrueQi = cultivation.DemoLife.TrueQi - rules.TrueQiCost
                }}
            };
            reduced = CombatMath.Damage(Stat(world, actor, DemoAttribute.SpellAttack),
                Stat(world, target, DemoAttribute.SpellDefense), defenseScale: rules.SpellDefenseScale);
            blocked = Math.Min(reduced, Math.Max(0, Stat(world, target, DemoAttribute.QiShield) - barrier.QiAbsorbed));
            if (blocked > 0) Set(battle, target.Id, barrier with { QiAbsorbed = checked(barrier.QiAbsorbed + blocked) });
        }

        ActionExecutor.Emit(world, battle.Id, "BoardChannelAttack",
            $"{battle.Round}|{channel}|{actor.Id}|{target.Id}|{reduced}|{blocked}");
        return reduced - blocked;
    }

    private static DemoBattleReserve Reserve(BoardBattle battle, string actor) =>
        battle.DemoReserves?.GetValueOrDefault(actor) ?? Empty;

    private static void Set(BoardBattle battle, string actor, DemoBattleReserve reserve) =>
        (battle.DemoReserves ??= new(StringComparer.Ordinal))[actor] = reserve;

    private static int Stat(WorldState world, CharacterState actor, DemoAttribute id)
    {
        var rule = world.DemoAttributes!.Attributes.Single(item => item.Id == id);
        return (int)decimal.Clamp(DemoAttributeCalculator.Value(world, actor, rule).EffectiveValue, 0, 1_000_000);
    }
}
