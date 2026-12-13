using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoBoardWeaknesses
{
    public static BoardAttackChannel? Known(WorldState world, BoardBattle battle, string observerId, CharacterState target)
    {
        var rules = ApplicableRules(world, target);
        if (rules is null) return null;
        return battle.WeaknessObservations?.Any(item => item.ObserverId == observerId && item.TargetId == target.Id &&
            (item.Perceived || item.SuccessfulHits >= rules.ObservationHits)) == true ? rules.Channel : null;
    }

    internal static DemoCombatWeaknessRules? ApplicableRules(WorldState world, CharacterState target) =>
        target is { MonsterKind: MonsterKind.Wolf, DemoWolfRank: > 0 }
            ? world.CombatRules?.DemoChannels?.Elements?.RankedWolfWeakness : null;

    internal static int DamageBonus(WorldState world, BoardBattle battle, CharacterState actor, CharacterState target,
        BoardAttackChannel channel, int damage)
    {
        if (damage == 0 || Known(world, battle, actor.Id, target) != channel) return 0;
        var rules = ApplicableRules(world, target)!;
        int bonus = (int)((long)damage * rules.DamageBonusPercent / 100);
        if (bonus > 0) ActionExecutor.Emit(world, battle.Id, "BoardWeaknessExploited", $"{actor.Id}|{target.Id}|{channel}|{bonus}");
        return bonus;
    }

    internal static void Perceive(WorldState world, BoardBattle battle, BoardFighter observer, CharacterState actor)
    {
        var rules = world.CombatRules?.DemoChannels?.Elements?.RankedWolfWeakness;
        if (rules?.PerceptionThreshold is not int threshold || world.DemoAttributes is not { } attributes) return;
        var sense = rules.Channel switch
        {
            BoardAttackChannel.Spirit => DemoAttribute.DivineSense,
            BoardAttackChannel.Spell => DemoAttribute.QiSense,
            _ => DemoAttribute.Senses
        };
        var attribute = attributes.Attributes.Single(rule => rule.Id == sense);
        if (DemoAttributeCalculator.Value(world, actor, attribute).EffectiveValue < threshold) return;

        var enemies = battle.Fighters.Where(fighter => fighter.Side != observer.Side &&
            !BoardBattleGeometry.Concealed(battle, fighter.ActorId, battle.Round) &&
            world.Characters.Any(character => character.Id == fighter.ActorId && character.Health > 0)).ToArray();
        foreach (var enemy in enemies)
        {
            var target = world.Characters.Single(character => character.Id == enemy.ActorId);
            if (ApplicableRules(world, target) is null || Known(world, battle, actor.Id, target) is not null ||
                !BoardBattleGeometry.CanTarget(observer, enemy, enemies))
                continue;
            var observations = battle.WeaknessObservations ??= [];
            int index = observations.FindIndex(item => item.ObserverId == actor.Id && item.TargetId == target.Id);
            int hits = index < 0 ? 0 : observations[index].SuccessfulHits;
            var seen = new BoardWeaknessObservation(actor.Id, target.Id, hits, battle.Round, Perceived: true);
            if (index < 0) observations.Add(seen);
            else observations[index] = seen;
            Recognize(world, battle, actor, target, rules.Channel);
        }
    }

    internal static void Observe(WorldState world, BoardBattle battle, CharacterState actor, CharacterState target,
        BoardAttackChannel channel, int damage)
    {
        if (damage <= 0 || ApplicableRules(world, target) is not { } rules || rules.Channel != channel) return;
        var observations = battle.WeaknessObservations ??= [];
        int index = observations.FindIndex(item => item.ObserverId == actor.Id && item.TargetId == target.Id);
        var previous = index < 0 ? null : observations[index];
        if (previous is not null &&
            (previous.Perceived || previous.LastObservedRound == battle.Round || previous.SuccessfulHits >= rules.ObservationHits))
            return;
        int hits = (previous?.SuccessfulHits ?? 0) + 1;
        var observation = new BoardWeaknessObservation(actor.Id, target.Id, hits, battle.Round);
        if (index < 0) observations.Add(observation);
        else observations[index] = observation;
        if (hits == rules.ObservationHits)
            Recognize(world, battle, actor, target, channel);
    }

    private static void Recognize(WorldState world, BoardBattle battle, CharacterState observer, CharacterState target, BoardAttackChannel channel) =>
        ActionExecutor.Emit(world, battle.Id, "BoardWeaknessRecognized", $"{observer.Id}|{target.Id}|{channel}");
}
