namespace Cultivation.Domain;

public sealed record DemoVitalityRules(decimal ExhaustedMultiplier,decimal PositiveMinimumMultiplier,
    int StepPercent,decimal StepMultiplier,int HighestStep)
{
    public const string ConfigurationPath="cultivation/playable-demo-vitality.json";

    public decimal TrainingMultiplier(DemoLifeSpan life)
    {
        life.Validate();
        if(ExhaustedMultiplier<=0 || PositiveMinimumMultiplier<=ExhaustedMultiplier || StepMultiplier<=0 ||
            StepPercent is <=0 or >100 || HighestStep<1 || HighestStep>100/StepPercent)
            throw new InvalidDataException($"{ConfigurationPath}: invalid vitality multiplier steps");
        if(life.RemainingVitality==0) return ExhaustedMultiplier;
        int step=(int)Math.Min(HighestStep,decimal.Floor(100m*life.RemainingVitality/life.RemainingLife/StepPercent));
        return PositiveMinimumMultiplier + step*StepMultiplier;
    }
}

public readonly record struct DemoLifeSpan(long Age,long Limit,long Vitality)
{
    public long RemainingLife => Math.Max(0,Limit-Age);
    public long RemainingVitality => Math.Max(0,Vitality-Age);
    public bool NaturalDeath => RemainingLife==0;

    public void Validate()
    {
        if(Age<0 || Limit<0 || Vitality<0 || Vitality>Limit)
            throw new InvalidDataException("Invalid age, natural life limit or vitality");
    }

    public DemoLifeSpan Extend(long years)
    {
        Validate();
        if(years<0) throw new ArgumentOutOfRangeException(nameof(years));
        return this with {Limit=checked(Limit+years),Vitality=checked(Vitality+years)};
    }
}
