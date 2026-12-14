namespace Cultivation.Domain;

public sealed record MindsetRules(int Minimum = 0, int Maximum = 100, int Initial = 50,
    double BaseMultiplier = 0.5, double MultiplierPerPoint = 0.01,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoMindsetDynamics? DemoDynamics = null);

public sealed record MindsetBand(int Minimum, int EfficiencyPercent);

public sealed record DemoMindsetDynamics(int WorkCost, int TrainingCost, int RestRecovery, int RestTarget,
    int CollapseThreshold, MindsetBand[] Bands,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? MeditationRecovery = null)
{
    public const string ConfigurationPath = "characters/playable-demo-mindset.json";

    public double Multiplier(int current)
    {
        foreach (var band in Bands)
            if (current >= band.Minimum) return band.EfficiencyPercent / 100d;
        throw new InvalidDataException($"{ConfigurationPath}: no efficiency band for {current}");
    }

    public void Validate()
    {
        if (WorkCost is <= 0 or > 100 || TrainingCost is <= 0 or > 100 || RestRecovery is <= 0 or > 100 ||
            MeditationRecovery is <= 0 or > 100 ||
            RestTarget is < 0 or > 100 || CollapseThreshold is <= 0 or >= 100 || RestTarget <= CollapseThreshold ||
            Bands is not { Length: > 0 } || Bands[^1]?.Minimum != 0)
            throw new InvalidDataException($"{ConfigurationPath}: invalid costs, recovery, threshold or bands");
        int previous = 101;
        foreach (var band in Bands)
        {
            if (band is null || band.Minimum < 0 || band.Minimum >= previous || band.EfficiencyPercent is < 0 or > 500)
                throw new InvalidDataException($"{ConfigurationPath}: bands must descend from highest to zero with valid efficiencies");
            previous = band.Minimum;
        }
    }
}
public sealed record GrowthModifiers(double MindsetMultiplier, double FatigueMultiplier, double CombinedMultiplier);

public static class CharacterGrowthCalculator
{
    public static GrowthModifiers Modifiers(WorldState world, CharacterState actor)
    {
        double mindset = world.MindsetRules is { } rules && actor.Mindset is { } value
            ? rules.DemoDynamics?.Multiplier(value) ?? (rules.BaseMultiplier + value * rules.MultiplierPerPoint) : 1;
        double fatigue = world.StaminaRules is { } stamina && StaminaCalculator.Fatigued(actor, stamina)
            ? stamina.FatigueMultiplier : 1;
        return new(mindset, fatigue, mindset * fatigue);
    }
    // Integer experience is rounded down once, after combining all applicable modifiers.
    public static long Growth(WorldState world, CharacterState actor, long amount)
    {
        if (amount < 0) throw new ArgumentOutOfRangeException(nameof(amount));
        decimal scaled = decimal.Floor(amount * (decimal)Modifiers(world, actor).CombinedMultiplier);
        return scaled >= long.MaxValue ? long.MaxValue : (long)scaled;
    }
}
