using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoBoardChannels
{
    private static readonly DemoBattleReserve Empty = new(0, 0, 0);

    internal static int MovementSpeed(WorldState world, BoardFighter fighter, CharacterState actor) =>
        world.CombatRules?.DemoChannels?.ChannelInitiative == true && world.DemoAttributes is not null
            ? Stat(world, actor, DemoAttribute.Agility)
            : fighter.Speed;

    internal static int Initiative(WorldState world, BoardBattle battle, BoardFighter fighter, CharacterState actor)
    {
        if (world.CombatRules?.DemoChannels?.ChannelInitiative != true || world.DemoAttributes is null)
            return fighter.Speed;

        var order = battle.Orders.SingleOrDefault(item => item.ActorId == fighter.ActorId)?.Order;
        if (order is { EarthStep: true } or { Reinforce: true }) return Stat(world, actor, DemoAttribute.QiSpeed);
        var channel = order is { AttackTargetId: not null } && SkillError(world, actor, order.Channel) is null
            ? order.Channel : BoardAttackChannel.Physical;
        return Stat(world, actor, channel switch
        {
            BoardAttackChannel.Spirit => DemoAttribute.SpiritSpeed,
            BoardAttackChannel.Spell => DemoAttribute.QiSpeed,
            _ => DemoAttribute.Agility
        });
    }

    public static int CastingCost(WorldState world, CharacterState actor, BoardAttackChannel channel)
    {
        if (channel == BoardAttackChannel.Physical || world.CombatRules?.DemoChannels is not { } rules)
            return 0;

        bool spirit = channel == BoardAttackChannel.Spirit;
        int baseCost = spirit ? rules.SpiritCost : rules.TrueQiCost;
        return AdjustedCastingCost(world, actor, baseCost, spirit ? DemoAttribute.SpiritEfficiency : DemoAttribute.QiEfficiency);
    }

    internal static int AdjustedCastingCost(WorldState world, CharacterState actor, int baseCost, DemoAttribute stat)
    {
        int reference = world.CombatRules?.DemoChannels?.EfficiencyReference ?? 0;
        if (reference == 0 || world.DemoAttributes is null) return baseCost;
        return Math.Clamp(baseCost * reference / Math.Max(1, Stat(world, actor, stat)), 1, baseCost * 2);
    }

    public static string? SkillError(WorldState world, CharacterState actor, BoardAttackChannel channel)
    {
        if (channel == BoardAttackChannel.Physical) return null;
        if (!Enum.IsDefined(channel) || world.CombatRules?.DemoChannels is null || world.DemoAttributes is null ||
            world.BoardBattle is not { } battle)
            return "此傷害方式尚未開啟。";
        if (actor.MortalCultivation?.Stage is not (CultivationStage.Cultivator or CultivationStage.Divinity or CultivationStage.Immortal))
            return "首次突破後才能主動施展靈魂與術法技能。";
        int cost = CastingCost(world, actor, channel);
        if (channel == BoardAttackChannel.Spell && (actor.MortalCultivation.DemoLife?.TrueQi ?? 0) < cost)
            return "真炁不足。";
        if (channel == BoardAttackChannel.Spirit && AvailableSpirit(world, battle, actor) < cost)
            return "本場可用神元不足。";
        return null;
    }

    internal static BoardAttackChannel Select(WorldState world, BoardBattle battle, CharacterState actor)
    {
        if (world.CombatRules?.DemoChannels is not { } rules || actor.MortalCultivation?.Stage != CultivationStage.Cultivator)
            return BoardAttackChannel.Physical;
        int best = CharacterProgression.Stats(actor, world.Advancement).Attack;
        var selected = BoardAttackChannel.Physical;
        long minimumCasts = 1L + rules.AutomaticReserveCasts;
        foreach (var channel in new[] { BoardAttackChannel.Spirit, BoardAttackChannel.Spell })
        {
            if (SkillError(world, actor, channel) is not null) continue;
            decimal available = channel == BoardAttackChannel.Spirit
                ? AvailableSpirit(world, battle, actor)
                : actor.MortalCultivation.DemoLife?.TrueQi ?? 0;
            if (available < minimumCasts * CastingCost(world, actor, channel)) continue;
            int attack = Stat(world, actor, channel == BoardAttackChannel.Spirit ? DemoAttribute.SpiritAttack : DemoAttribute.SpellAttack);
            if (attack <= best) continue;
            best = attack;
            selected = channel;
        }
        return selected;
    }

    internal static bool Hits(WorldState world, CharacterState actor, CharacterState target, BoardAttackChannel channel)
    {
        if (world.CombatRules?.DemoChannels?.Hit is not { } rules || world.DemoAttributes is null) return true;
        var (precision, perception) = channel switch
        {
            BoardAttackChannel.Spirit => (DemoAttribute.SpiritPrecision, DemoAttribute.DivineSense),
            BoardAttackChannel.Spell => (DemoAttribute.QiPrecision, DemoAttribute.QiSense),
            _ => (DemoAttribute.Dexterity, DemoAttribute.Senses)
        };
        return Roll(world, rules.Chance(Stat(world, actor, precision), Stat(world, target, perception)));
    }

    internal static int CriticalDamagePercent(WorldState world)
    {
        var rules = world.CombatRules?.DemoChannels?.Critical;
        return rules is not null && Roll(world, rules.ChancePercent) ? rules.DamagePercent : 100;
    }

    internal static int DefenseAfterPenetration(WorldState world, BoardAttackChannel channel, int defense)
    {
        int percent = world.CombatRules?.DemoChannels?.Penetration?.Percent(channel) ?? 0;
        return defense > 0 ? defense - (int)((long)defense * percent / 100) : defense;
    }

    internal static bool IsControlled(BoardBattle battle, string actor, int round) =>
        Reserve(battle, actor).SkipTurnRound == round;

    internal static void ApplySpiritControl(WorldState world, BoardBattle battle, CharacterState actor, CharacterState target)
    {
        if (world.CombatRules?.DemoChannels?.Control is not { } rules || battle.Round >= world.BoardRules!.MaximumRounds)
            return;
        var reserve = Reserve(battle, target.Id);
        bool recovering = reserve.SkipTurnRound > 0 && battle.Round <= reserve.SkipTurnRound + rules.RecoveryRounds;
        int advantage = Stat(world, actor, DemoAttribute.SpiritControl) - Stat(world, target, DemoAttribute.SpiritResistance);
        if (recovering || advantage < rules.MinimumAdvantage)
        {
            ActionExecutor.Emit(world, battle.Id, "BoardControlResisted", target.Id);
            return;
        }
        Set(battle, target.Id, reserve with { SkipTurnRound = battle.Round + 1 });
        ActionExecutor.Emit(world, battle.Id, "BoardControlApplied", target.Id);
    }

    internal static bool Roll(WorldState world, int chance)
    {
        if (chance >= 100) return true;
        if (chance <= 0) return false;
        var random = new SeededRandom(world.RandomState);
        int roll = (int)((ulong)random.NextUInt32() * 100 >> 32);
        world.RandomState = random.State;
        return roll < chance;
    }

    internal static int Apply(WorldState world, BoardBattle battle, CharacterState actor, CharacterState target,
        BoardAttackChannel channel, bool hits, int damagePercent, DemoCombatElement? element = null)
    {
        var rules = world.CombatRules!.DemoChannels!;
        var barrier = Reserve(battle, target.Id);
        var (reduced, blocked) = hits ? Preview(world, battle, actor, target, channel, rules, damagePercent, element) : (0, 0);
        int cost = CastingCost(world, actor, channel);
        if (channel == BoardAttackChannel.Spirit)
        {
            if (world.DemoAttributes?.SpiritRestMultiplier is not null && actor.MortalCultivation is { DemoLife: { } life } cultivation)
            {
                decimal remaining = AvailableSpirit(world, battle, actor) - cost;
                int index = world.Characters.FindIndex(character => character.Id == actor.Id);
                world.Characters[index] = actor with
                {
                    MortalCultivation = cultivation with { DemoLife = life with { SpiritEnergy = remaining } }
                };
            }
            var charge = Reserve(battle, actor.Id);
            Set(battle, actor.Id, charge with { SpentSpirit = checked(charge.SpentSpirit + cost) });
            if (blocked > 0) Set(battle, target.Id, barrier with { SpiritAbsorbed = checked(barrier.SpiritAbsorbed + blocked) });
        }
        else
        {
            SpendTrueQi(world, actor, cost);
            if (blocked > 0) Set(battle, target.Id, barrier with { QiAbsorbed = checked(barrier.QiAbsorbed + blocked) });
        }

        if (hits)
            ActionExecutor.Emit(world, battle.Id, "BoardChannelAttack",
                $"{battle.Round}|{channel}|{actor.Id}|{target.Id}|{reduced}|{blocked}");
        return reduced - blocked;
    }

    internal static void SpendTrueQi(WorldState world, CharacterState actor, int cost)
    {
        var cultivation = actor.MortalCultivation!;
        int index = world.Characters.FindIndex(character => character.Id == actor.Id);
        world.Characters[index] = actor with
        {
            MortalCultivation = cultivation with
            {
                DemoLife = cultivation.DemoLife! with { TrueQi = cultivation.DemoLife.TrueQi - cost }
            }
        };
    }

    internal static void Conceal(BoardBattle battle, string actor, int rounds)
    {
        var reserve = Reserve(battle, actor);
        Set(battle, actor, reserve with { ConcealedThroughRound = battle.Round + rounds - 1 });
    }

    internal static void Reveal(BoardBattle battle, string actor)
    {
        if (Reserve(battle, actor) is { ConcealedThroughRound: > 0 } reserve)
            Set(battle, actor, reserve with { ConcealedThroughRound = 0 });
    }

    public static int? ReinforcementCost(WorldState world, CharacterState actor)
    {
        if (world.CombatRules?.DemoChannels?.Reinforcement is not { } rules ||
            actor.MortalCultivation is not { Stage: CultivationStage.Cultivator or CultivationStage.Divinity or CultivationStage.Immortal,
                DemoLife.TrueQi: not null }) return null;
        return AdjustedCastingCost(world, actor, rules.TrueQiCost, DemoAttribute.QiEfficiency);
    }

    internal static string? ReinforcementError(WorldState world, CharacterState actor, BoardTurn order)
    {
        if (order is not { Reinforce: true, MoveTo: null, AttackTargetId: null, TechniqueId: null, Element: null, EarthStep: false,
                Retreat: false, Channel: BoardAttackChannel.Physical }) return "護體須獨立施展。";
        if (ReinforcementCost(world, actor) is not { } cost) return "須突破至第一境才能施展護體。";
        return actor.MortalCultivation!.DemoLife!.TrueQi < cost ? "真炁不足，無法護體。" : null;
    }

    internal static void Reinforce(WorldState world, BoardBattle battle, BoardFighter caster, CharacterState actor)
    {
        var rules = world.CombatRules!.DemoChannels!.Reinforcement!;
        int cost = ReinforcementCost(world, actor)!.Value;
        SpendTrueQi(world, actor, cost);
        foreach (var ally in battle.Fighters.Where(fighter => fighter.Side == caster.Side &&
            Math.Abs(fighter.Cell.Row - caster.Cell.Row) + Math.Abs(fighter.Cell.Depth - caster.Cell.Depth) <= rules.NeighborDistance))
        {
            if (!world.Characters.Any(character => character.Id == ally.ActorId && character.Health > 0)) continue;
            Set(battle, ally.ActorId, Reserve(battle, ally.ActorId) with
            {
                ReinforcedThroughRound = battle.Round + rules.DurationRounds - 1
            });
        }
        ActionExecutor.Emit(world, battle.Id, "BoardReinforced", $"{actor.Id}|{cost}");
    }

    internal static int PhysicalDefense(WorldState world, BoardBattle battle, string targetId, int defense)
    {
        int bonus = world.CombatRules?.DemoChannels?.Reinforcement is { } rules &&
            Reserve(battle, targetId).ReinforcedThroughRound >= Math.Max(1, battle.Round) ? rules.PhysicalDefenseBonus : 0;
        return (int)Math.Min(int.MaxValue, (long)defense + bonus);
    }

    private static (int Reduced, int Blocked) Preview(WorldState world, BoardBattle battle, CharacterState actor,
        CharacterState target, BoardAttackChannel channel, DemoCombatChannelRules rules, int damagePercent, DemoCombatElement? element)
    {
        var shield = Reserve(battle, target.Id);
        bool spirit = channel == BoardAttackChannel.Spirit;
        int attack = Stat(world, actor, spirit ? DemoAttribute.SpiritAttack : DemoAttribute.SpellAttack);
        int defense = Stat(world, target, spirit ? DemoAttribute.SpiritDefense : DemoAttribute.SpellDefense);
        defense = DefenseAfterPenetration(world, channel, defense);
        int reduced = CombatMath.Damage(attack, defense,
            defenseScale: spirit ? rules.SpiritDefenseScale : rules.SpellDefenseScale, damagePercent: damagePercent);
        reduced = DemoBoardElements.ApplyBonuses(world, battle, actor, target, channel, element, reduced);
        int barrier = Stat(world, target, spirit ? DemoAttribute.SpiritShield : DemoAttribute.QiShield);
        int spent = spirit ? shield.SpiritAbsorbed : shield.QiAbsorbed;
        return (reduced, Math.Min(reduced, Math.Max(0, barrier - spent)));
    }

    private static DemoBattleReserve Reserve(BoardBattle battle, string actor) =>
        battle.DemoReserves?.GetValueOrDefault(actor) ?? Empty;

    private static decimal AvailableSpirit(WorldState world, BoardBattle battle, CharacterState actor)
    {
        int maximum = Stat(world, actor, DemoAttribute.SpiritEnergy);
        return actor.MortalCultivation?.DemoLife?.SpiritEnergy is { } current
            ? Math.Min(current, maximum)
            : Math.Max(0, maximum - Reserve(battle, actor.Id).SpentSpirit);
    }

    private static void Set(BoardBattle battle, string actor, DemoBattleReserve reserve) =>
        (battle.DemoReserves ??= new(StringComparer.Ordinal))[actor] = reserve;

    private static int Stat(WorldState world, CharacterState actor, DemoAttribute id)
    {
        var rule = world.DemoAttributes!.Attributes.Single(item => item.Id == id);
        return (int)decimal.Clamp(DemoAttributeCalculator.Value(world, actor, rule).EffectiveValue, 0, 1_000_000);
    }
}
