using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class DemoInjuries
{
    private const string Recorded = "DemoInjuryRecorded";

    internal static void EnableFresh(WorldState world, GameConfiguration config)
    {
        var rules = config.Read<DemoInjuryRules>(DemoInjuryRules.ConfigurationPath);
        rules.Validate();
        world.LifeSystem!.InjuryRules = rules;
    }

    internal static void RecordDamage(WorldState world, BoardBattle battle, CharacterState defender,
        BoardAttackChannel channel, int damage)
    {
        int actual = Math.Min(defender.Health, damage);
        if (world.LifeSystem?.InjuryRules is null || defender.MonsterKind != MonsterKind.None || actual <= 0) return;
        var damageByActor = battle.InjuryDamage ??= new(StringComparer.Ordinal);
        if (!damageByActor.TryGetValue(defender.Id, out var hits))
            damageByActor[defender.Id] = hits = new();
        var kind = channel switch
        {
            BoardAttackChannel.Spell => DemoInjuryKind.Meridians,
            BoardAttackChannel.Spirit => DemoInjuryKind.Mind,
            _ => DemoInjuryKind.Body
        };
        hits[kind] = Math.Min(100, hits.GetValueOrDefault(kind) + actual);
    }

    internal static void FinishBattle(WorldState world, BoardBattle battle)
    {
        if (world.LifeSystem?.InjuryRules is not { } rules || battle.InjuryDamage is not { } hits) return;
        foreach (var (actorId, damage) in hits.OrderBy(row => row.Key, StringComparer.Ordinal))
        {
            int index = world.Characters.FindIndex(actor => actor.Id == actorId);
            var actor = world.Characters[index];
            var injuries = (actor.DemoInjuries ?? []).ToDictionary(injury => injury.Kind);
            foreach (var (kind, actual) in damage.OrderBy(row => row.Key))
            {
                var grade = rules.Grades.LastOrDefault(candidate => actual >= candidate.MinimumDamage);
                if (grade is null || injuries.TryGetValue(kind, out var previous) && previous.Severity > grade.Severity) continue;
                injuries[kind] = new(kind, grade.Severity, world.Clock.Tick, battle.Id, grade.RestTicks);
                ActionExecutor.Emit(world, battle.Id, Recorded, Detail(actor.Id, kind, grade.Severity));
            }
            if (injuries.Count > 0)
                world.Characters[index] = actor with { DemoInjuries = injuries.Values.OrderBy(injury => injury.Kind).ToArray() };
        }
    }

    internal static DemoInjury? NextTreatment(CharacterState? actor) =>
        actor?.DemoInjuries?.Where(injury => injury.NeedsTreatment)
            .OrderByDescending(injury => injury.Severity).ThenBy(injury => injury.Kind).FirstOrDefault();

    internal static DemoInjuryRule? Grade(WorldState world, DemoInjury? injury) =>
        injury is null ? null : world.LifeSystem?.InjuryRules?.Grades.SingleOrDefault(grade => grade.Severity == injury.Severity);

    internal static bool Qualified(WorldState world, CharacterState provider, DemoInjury? injury) =>
        injury is null || Grade(world, injury) is { } grade && world.LifeSkillRules is { } skills && provider.LifeSkills is { } progress &&
            LifeSkillCalculator.Level(progress, LifeSkillKind.Medicine, skills) >= grade.MinimumMedicineLevel;

    internal static bool ValidTreatment(WorldState world, bool severe, DemoInjury? injury) =>
        injury is null || severe && injury.NeedsTreatment && Enum.IsDefined(injury.Kind) &&
            !string.IsNullOrWhiteSpace(injury.BattleId) && injury.AppliedAtTick >= 0 && injury.AppliedAtTick <= world.Clock.Tick &&
            Grade(world, injury) is { } grade && injury.RemainingRestTicks == grade.RestTicks;

    internal static CharacterState Treat(WorldState world, CharacterState patient, DemoInjury? wound, string actionId)
    {
        if (wound is null) return patient;
        ActionExecutor.Emit(world, actionId, "DemoInjuryTreated", TreatmentDetail(patient.Id, wound));
        return patient with { DemoInjuries = patient.DemoInjuries!.Select(injury => injury == wound ? injury with { Treated = true } : injury).ToArray() };
    }

    internal static bool NeedsRest(CharacterState actor) => actor.DemoInjuries?.Any(injury => !injury.NeedsTreatment) == true;

    internal static CharacterState Rest(WorldState world, CharacterState actor)
    {
        if (!NeedsRest(actor)) return actor;
        var remaining = new List<DemoInjury>();
        foreach (var wound in actor.DemoInjuries!)
        {
            if (wound.NeedsTreatment)
                remaining.Add(wound);
            else if (wound.RemainingRestTicks > 1)
                remaining.Add(wound with { RemainingRestTicks = wound.RemainingRestTicks - 1 });
            else
                ActionExecutor.Emit(world, wound.BattleId, "DemoInjuryRecovered", Detail(actor.Id, wound.Kind, wound.Severity));
        }
        return actor with { DemoInjuries = remaining.Count == 0 ? null : remaining.ToArray() };
    }

    internal static void Validate(WorldState world)
    {
        var rules = world.LifeSystem?.InjuryRules;
        rules?.Validate();
        if (world.BoardBattle?.InjuryDamage is { } damage &&
            (rules is null || damage.Any(pair => !world.BoardBattle.Fighters.Any(fighter => fighter.ActorId == pair.Key) ||
                pair.Value is null || pair.Value.Any(item => !Enum.IsDefined(item.Key) || item.Value is <= 0 or > 100))))
            throw new InvalidDataException("Invalid board injury damage totals.");
        ILookup<(string ActionId, string Detail, long Tick), WorldEvent>? recorded = null;
        ILookup<string, WorldEvent>? treatments = null;
        foreach (var actor in world.Characters)
        {
            if (actor.DemoInjuries is not { Count: > 0 } injuries) continue;
            if (rules is null || actor.MonsterKind != MonsterKind.None || injuries.Any(injury => injury is null) ||
                injuries.Select(injury => injury.Kind).Distinct().Count() != injuries.Count)
                throw new InvalidDataException("Invalid Demo injury identity.");
            recorded ??= world.Events.Where(item => item.Kind == Recorded).ToLookup(item => (item.ActionId, item.Detail, item.Tick));
            foreach (var injury in injuries)
            {
                var grade = rules.Grades.SingleOrDefault(item => item.Severity == injury.Severity);
                if (grade is null || !Enum.IsDefined(injury.Kind) || injury.AppliedAtTick < 0 || injury.AppliedAtTick > world.Clock.Tick ||
                    injury.RemainingRestTicks < 1 || injury.RemainingRestTicks > grade.RestTicks ||
                    recorded[(injury.BattleId, Detail(actor.Id, injury.Kind, injury.Severity), injury.AppliedAtTick)].Count() != 1)
                    throw new InvalidDataException("Invalid Demo injury grade, remaining recovery or battle source.");
                if (!injury.Treated) continue;
                treatments ??= world.Events.Where(item => item.Kind == "DemoInjuryTreated").ToLookup(item => item.Detail, StringComparer.Ordinal);
                if (injury.Severity <= DemoInjurySeverity.Moderate ||
                    treatments[TreatmentDetail(actor.Id, injury)].Count(item => item.Tick >= injury.AppliedAtTick && item.Tick <= world.Clock.Tick) != 1)
                    throw new InvalidDataException("Treated Demo injury requires one matching treatment event.");
            }
        }
    }

    private static string Detail(string actor, DemoInjuryKind kind, DemoInjurySeverity grade) => $"{actor}:{kind}:{grade}";
    private static string TreatmentDetail(string actor, DemoInjury injury) =>
        FormattableString.Invariant($"{Detail(actor, injury.Kind, injury.Severity)}:{injury.AppliedAtTick}:{injury.BattleId}");
}
