using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class DemoNaturalDeath
{
    internal static bool IsDead(CharacterState actor) => actor.MortalCultivation?.DemoLife?.NaturalDeathAtTick is not null;

    internal static void Settle(WorldState world)
    {
        if (world.Time is not { DemoLifeRules: not null } time) return;
        long ticksPerYear = checked((long)time.Rules.TicksPerDay * time.Rules.DaysPerSeason * 4);
        if (world.Clock.Tick % ticksPerYear != 0) return;

        for (int index = 0; index < world.Characters.Count; index++)
        {
            var actor = world.Characters[index];
            if (actor.MortalCultivation is not { DemoLife: { NaturalDeathAtTick: null } life } cultivation ||
                DemoBreakthroughActions.Life(world, actor) is not { NaturalDeath: true })
                continue;

            world.Characters[index] = actor with
            {
                Health = 0,
                SeverelyInjured = false,
                Stamina = actor.Stamina is { } stamina ? stamina with { Resting = stamina.Unconscious } : null,
                MortalCultivation = cultivation with { DemoLife = life with { NaturalDeathAtTick = world.Clock.Tick } }
            };
            world.Plans.RemoveAll(plan => plan.ActorId == actor.Id);
            time.ApRestingActors.Remove(actor.Id);
            time.IdleDecisions.Remove(actor.Id);
            time.EventDecisions?.Ready.Remove(actor.Id);
            if (actor.Id == world.ControlledCharacterId) world.PlayerAutoSchedule = false;
            PaidLifeServices.Interrupt(world, actor.Id);
            EquipmentRepairActions.InterruptActor(world, actor.Id);
            ActionExecutor.Emit(world, "natural-death:" + actor.Id, "NaturalDeath", actor.Id);
        }
    }
}
