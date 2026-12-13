using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoBoardWeaknesses
{
    public static BoardAttackChannel? Known(WorldState world, BoardBattle battle, string observerId, CharacterState target)
    {
        var rules = ApplicableRules(world, target);
        if (rules is null) return null;
        return battle.WeaknessObservations?.Any(item => item.ObserverId == observerId && item.TargetId == target.Id &&
            item.SuccessfulHits >= rules.ObservationHits) == true ? rules.Channel : null;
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

    internal static void Observe(WorldState world, BoardBattle battle, CharacterState actor, CharacterState target,
        BoardAttackChannel channel, int damage)
    {
        if (damage <= 0 || ApplicableRules(world, target) is not { } rules || rules.Channel != channel) return;
        var observations = battle.WeaknessObservations ??= [];
        int index = observations.FindIndex(item => item.ObserverId == actor.Id && item.TargetId == target.Id);
        var previous = index < 0 ? null : observations[index];
        if (previous is not null && (previous.LastObservedRound == battle.Round || previous.SuccessfulHits >= rules.ObservationHits))
            return;
        int hits = (previous?.SuccessfulHits ?? 0) + 1;
        var observation = new BoardWeaknessObservation(actor.Id, target.Id, hits, battle.Round);
        if (index < 0) observations.Add(observation);
        else observations[index] = observation;
        if (hits == rules.ObservationHits)
            ActionExecutor.Emit(world, battle.Id, "BoardWeaknessRecognized", $"{actor.Id}|{target.Id}|{channel}");
    }
}
