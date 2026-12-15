namespace Cultivation.Domain;

public enum RestEnvironment { Outdoors, Ordinary, HomeBed }
public sealed record StaminaRules(int Maximum = 100, int FatigueThreshold = 30,
    int ActivityCost = 10, double FatigueMultiplier = 0.5,
    int OutdoorRecovery = 15, int OrdinaryRecovery = 30, int HomeBedRecovery = 45,
    int UnconsciousRecovery = 10, int HealthRecoveryPerTick = 0);
public sealed record StaminaState(int Current = 100, bool Resting = false, bool Unconscious = false,
    string? HomeLocationId = null, bool HasBed = false);

public sealed record StaminaStatus(int Current, int Maximum, bool Fatigued, bool Resting, bool Unconscious,
    RestEnvironment Environment, int RecoveryPerTick, double GrowthMultiplier);

public static class StaminaCalculator
{
    public static StaminaStatus? Status(WorldState world, CharacterState actor)
    {
        if (world.StaminaRules is not { } rules || actor.Stamina is not { } state) return null;
        return new(state.Current, rules.Maximum, Fatigued(actor, rules), state.Resting, state.Unconscious,
            Environment(actor), Recovery(world, actor, rules), CharacterGrowthCalculator.Modifiers(world, actor).CombinedMultiplier);
    }
    public static bool Fatigued(CharacterState actor, StaminaRules rules) => actor.Stamina!.Current < rules.FatigueThreshold;
    public static int Cost(ActionKind kind, StaminaRules rules) => kind is ActionKind.Travel or ActionKind.Gather or ActionKind.HuntSmallGame or ActionKind.GatherWildFood
        or ActionKind.Brew or ActionKind.Cultivate or ActionKind.LearnMethod or ActionKind.StudyWithMentor
        or ActionKind.SectGather or ActionKind.SectBrew or ActionKind.Breakthrough or ActionKind.CraftLifeItem ? rules.ActivityCost : 0;
    public static int Cost(WorldState world, CharacterState actor, ActionKind kind, StaminaRules rules) =>
        PhysicalCost(world, actor, Cost(kind, rules), rules);

    public static int PhysicalCost(WorldState world, CharacterState actor, int baseline, StaminaRules rules)
    {
        if (baseline == 0 || world.DemoAttributes is not { PhysicalEffortReference: int reference } attributes)
            return baseline;
        var rule = attributes.Attributes.Single(item => item.Id == DemoAttribute.PhysicalEfficiency);
        decimal efficiency = Math.Max(1, DemoAttributeCalculator.Value(world, actor, rule).EffectiveValue);
        return (int)decimal.Clamp(decimal.Ceiling(baseline * (decimal)reference / efficiency), 1, rules.Maximum);
    }
    public static RestEnvironment Environment(CharacterState actor) =>
        actor.Stamina is { HasBed: true, HomeLocationId: { } home } && home == actor.DemoLocationId
            ? RestEnvironment.HomeBed : actor.DemoLocationId is "town" or "sect" or "alchemy"
                ? RestEnvironment.Ordinary : RestEnvironment.Outdoors;
    public static int Recovery(CharacterState actor, StaminaRules rules) => actor.Stamina!.Unconscious
        ? rules.UnconsciousRecovery : Environment(actor) switch
        { RestEnvironment.HomeBed => rules.HomeBedRecovery, RestEnvironment.Ordinary => rules.OrdinaryRecovery, _ => rules.OutdoorRecovery };
    public static bool InAttachedVillageBed(WorldState world, CharacterState actor) =>
        actor.Stamina is { HasBed: true, HomeLocationId: { } home } &&
        home.StartsWith(DemoAttachedVillage.ResidencePrefix, StringComparison.Ordinal) &&
        world.HexMap?.DemoAttachedVillages?.Villages.Any(village => village.Position == actor.HexPosition &&
            village.ResidenceId() == home) == true;
    public static int Recovery(WorldState world, CharacterState actor, StaminaRules rules) =>
        RecoveryRate(world, actor, DemoAttribute.StaminaRecovery,
            !actor.Stamina!.Unconscious && InAttachedVillageBed(world, actor) ? rules.HomeBedRecovery : Recovery(actor, rules));
    public static int HealthRecovery(WorldState world, CharacterState actor, StaminaRules rules) =>
        RecoveryRate(world, actor, DemoAttribute.HealthRecovery, rules.HealthRecoveryPerTick);
    private static int RecoveryRate(WorldState world, CharacterState actor, DemoAttribute id, int baseline)
    {
        if (baseline <= 0 || world.DemoAttributes is not { RestRecoveryReference: int reference } attributes) return baseline;
        var rule = attributes.Attributes.Single(item => item.Id == id);
        decimal effective = decimal.Clamp(DemoAttributeCalculator.Value(world, actor, rule).EffectiveValue, 0, 100_000);
        return (int)decimal.Clamp(decimal.Floor(baseline * effective / reference), 1, 100);
    }
    public static long Growth(WorldState world, CharacterState actor, long amount) =>
        CharacterGrowthCalculator.Growth(world, actor, amount);
}

