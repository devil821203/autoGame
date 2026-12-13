namespace Cultivation.Domain;

public sealed record DemoCultivationLifeRules(int MinimumAge, int MaximumAge, int MortalMinimumYears,
    int MortalMaximumYears, int FirstRealmYears, int AttemptActionPoints, int MinimumHealth,
    int FailureHealthCost, decimal BaseChance, decimal ChancePerFoundationLevel, decimal MaximumChance)
{
    public const string ConfigurationPath = "cultivation/playable-demo-life.json";

    public void Validate()
    {
        if (MinimumAge < 0 || MaximumAge < MinimumAge || MaximumAge >= MortalMinimumYears ||
            MortalMinimumYears != 50 || MortalMaximumYears != 100 || FirstRealmYears != 200 ||
            AttemptActionPoints is < 1 or > 30 || MinimumHealth is < 1 or > 100 ||
            FailureHealthCost is < 0 or >= 100 || BaseChance is < 0 or > 1 ||
            ChancePerFoundationLevel is <= 0 or > 1 || MaximumChance < BaseChance || MaximumChance > 1)
            throw new InvalidDataException($"{ConfigurationPath}: invalid age, lifespan, attempt cost or chance");
    }

    public decimal SuccessChance(MortalCultivationState state)
    {
        decimal levels = (decimal)state.SpiritLevel + state.BodyLevel + state.QiLevel;
        return Math.Min(MaximumChance, BaseChance + levels * ChancePerFoundationLevel);
    }
}

public sealed record DemoCultivationLife(long BirthYear, int MortalBaseYears, long AdditionalYears,
    long VitalityLimit, decimal? TrueQi = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? NaturalDeathAtTick { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public decimal? SpiritEnergy { get; init; }

    public DemoLifeSpan At(long year, CultivationStage stage, DemoCultivationLifeRules rules)
    {
        long baseYears = stage == CultivationStage.Mortal ? MortalBaseYears : rules.FirstRealmYears;
        return new(checked(year - BirthYear), checked(baseYears + AdditionalYears), VitalityLimit);
    }
}
