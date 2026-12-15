using Cultivation.Domain;

namespace Cultivation.Simulation;

public sealed record BoardTechniqueChoice(string Id, string Name, int StaminaCost);

public static class BoardTechniques
{
    public static IEnumerable<MethodSkillDefinition> LearnedPhysical(WorldState world, CharacterState actor)
    {
        var learned = world.Methods?.Learners.GetValueOrDefault(actor.Id);
        var configured = world.CombatRules?.DemoChannels?.PhysicalTechniques;
        if (learned is null || configured is null) yield break;
        foreach (string id in configured)
            if (learned.ContainsKey(id) && FindSkill(world, id) is { } skill) yield return skill;
    }

    public static int Capacity(WorldState world, CharacterState actor)
    {
        var settings = world.CombatRules?.DemoChannels;
        // The playable Demo changes the cultivation stage at breakthrough. Legacy
        // scenarios without mortal progression keep their existing numeric realm.
        int realm = actor.MortalCultivation is { } cultivation ? (int)cultivation.Stage : actor.Realm;
        return settings?.PhysicalTechniqueSlotsByRealm is { } slots
            ? slots[Math.Clamp(realm, 0, slots.Length - 1)]
            : settings?.PhysicalTechniques?.Length ?? 0;
    }

    public static bool IsConfigured(CharacterState actor, string id) =>
        actor.ConfiguredBoardTechniques?.Contains(id, StringComparer.Ordinal) ?? true;

    public static bool CanReconfigure(WorldState world, string actorId) =>
        !BoardBattleActions.Participant(world, actorId) && CombatActions.Active(world, actorId) is null;

    internal static bool ValidLoadout(WorldState world, CharacterState actor, IReadOnlyList<string> skills)
    {
        if (world.CombatRules?.DemoChannels?.PhysicalTechniques is null || skills.Count > Capacity(world, actor))
            return false;
        var learned = LearnedPhysical(world, actor).Select(skill => skill.Id).ToHashSet(StringComparer.Ordinal);
        return skills.Distinct(StringComparer.Ordinal).Count() == skills.Count && skills.All(learned.Contains);
    }

    public static IEnumerable<BoardTechniqueChoice> Available(WorldState world, BoardBattle battle, CharacterState actor)
    {
        if (world.CombatRules?.DemoChannels?.PhysicalTechniques is not { } configured) yield break;
        foreach (string id in configured)
            if (Technique(world, battle, actor, id, battle.Round + 1) is { } skill)
                yield return new(skill.Id, skill.Name, Cost(world, actor, skill));
    }

    internal static MethodSkillDefinition? Technique(WorldState world, BoardBattle battle, CharacterState actor, string id, int round)
    {
        if (world.Methods?.Learners.GetValueOrDefault(actor.Id)?.ContainsKey(id) != true ||
            !IsConfigured(actor, id) ||
            world.StaminaRules is null || actor.Stamina is not { Unconscious: false, Resting: false } stamina ||
            world.CombatRules?.DemoChannels?.PhysicalTechniques?.Contains(id, StringComparer.Ordinal) != true ||
            FindSkill(world, id) is not { } skill || stamina.Current < Cost(world, actor, skill) ||
            battle.TechniqueUses?.Any(use => use.ActorId == actor.Id && use.TechniqueId == id &&
                round - use.Round <= (skill.CooldownRounds ?? 0)) == true)
            return null;
        return skill;
    }

    internal static int Attack(WorldState world, CharacterState actor, MethodSkillDefinition skill, int baseAttack)
    {
        var agility = world.DemoAttributes!.Attributes.Single(rule => rule.Id == DemoAttribute.Agility);
        decimal effective = decimal.Clamp(DemoAttributeCalculator.Value(world, actor, agility).EffectiveValue, 0, 1_000_000);
        decimal damage = baseAttack * skill.PhysicalAttackMultiplier!.Value + effective * (skill.AgilityCoefficient ?? 0);
        return (int)decimal.Clamp(decimal.Floor(damage), 1, int.MaxValue);
    }

    internal static void Spend(WorldState world, BoardBattle battle, CharacterState actor, MethodSkillDefinition skill)
    {
        int cost = Cost(world, actor, skill);
        var stamina = actor.Stamina!;
        if (cost > 0)
        {
            int index = world.Characters.FindIndex(person => person.Id == actor.Id);
            int remaining = stamina.Current - cost;
            world.Characters[index] = actor with
            {
                Stamina = stamina with { Current = remaining, Resting = remaining == 0, Unconscious = remaining == 0 }
            };
        }
        (battle.TechniqueUses ??= []).Add(new(actor.Id, skill.Id, battle.Round, cost));
        ActionExecutor.Emit(world, battle.Id, "BoardTechniqueUsed", $"{actor.Id}|{skill.Id}|{cost}");
    }

    internal static void Practice(WorldState world, BoardBattle battle, string actorId, MethodSkillDefinition skill)
    {
        var methods = world.Methods!;
        var learner = methods.Learners[actorId];
        var before = new MethodSkillProgress(skill.Id, learner[skill.Id]);
        var updated = MethodProficiencyCalculator.Gain(before, methods.Catalog.TrainingRules.BaseSkillProficiency);
        learner[skill.Id] = updated.Proficiency;
        ActionExecutor.Emit(world, battle.Id, "BoardTechniquePracticed", $"{actorId}|{skill.Id}");
    }

    internal static void ValidateConfiguration(WorldState world, DemoCombatChannelRules settings)
    {
        if (settings.PhysicalTechniques is not { } ids) return;
        if (world.StaminaRules is not { } stamina || ids.Any(id => FindSkill(world, id) is not { } skill ||
            !skill.Tags.Contains("招式", StringComparer.Ordinal) || skill.UseStaminaCost > stamina.Maximum ||
            skill.PhysicalAttackMultiplier is null or <= 0 or > 1000 || skill.AgilityCoefficient is > 1000 ||
            skill.CooldownRounds is > 1000))
            throw new InvalidDataException("Enabled board techniques require a valid physical motion and stamina rules");
    }

    internal static void ValidateUses(WorldState world, BoardBattle battle)
    {
        if (battle.TechniqueUses is not { } uses) return;
        var rounds = new HashSet<(string Actor, int Round)>();
        var last = new Dictionary<(string Actor, string Technique), int>();
        foreach (var use in uses)
        {
            if (use is null || use.Round <= 0 || use.Round > battle.Round ||
                !rounds.Add((use.ActorId, use.Round)) || !battle.Fighters.Any(fighter => fighter.ActorId == use.ActorId) ||
                world.CombatRules?.DemoChannels?.PhysicalTechniques?.Contains(use.TechniqueId, StringComparer.Ordinal) != true ||
                FindSkill(world, use.TechniqueId) is not { } skill || use.StaminaCost < 0 ||
                use.StaminaCost > (world.StaminaRules?.Maximum ?? 0) ||
                last.TryGetValue((use.ActorId, use.TechniqueId), out int previous) &&
                    use.Round - previous <= (skill.CooldownRounds ?? 0))
                throw new InvalidDataException("Invalid board technique or cooldown history");
            last[(use.ActorId, use.TechniqueId)] = use.Round;
        }
    }

    private static MethodSkillDefinition? FindSkill(WorldState world, string id) =>
        world.Methods?.Catalog.Methods.SelectMany(method => method.Skills).SingleOrDefault(skill => skill.Id == id);

    private static int Cost(WorldState world, CharacterState actor, MethodSkillDefinition skill) =>
        StaminaCalculator.PhysicalCost(world, actor, skill.UseStaminaCost, world.StaminaRules!);
}
