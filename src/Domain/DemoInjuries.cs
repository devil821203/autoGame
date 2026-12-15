namespace Cultivation.Domain;

public enum DemoInjuryKind { Body, Meridians, Mind }
public enum DemoInjurySeverity { Minor = 1, Moderate = 2, Serious = 3, Severe = 4, Critical = 5 }

public sealed record DemoInjuryRule(DemoInjurySeverity Severity, string Name, int MinimumDamage, int RestTicks,
    int MinimumMedicineLevel, int Herbs, int PenaltyPercent)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? TreatmentTicks { get; init; }
}

public sealed record DemoInjuryRules(DemoInjuryRule[] Grades)
{
    public const string ConfigurationPath = "life/playable-demo-injuries.json";

    public void Validate()
    {
        if (Grades is null || Grades.Any(rule => rule is null) ||
            !Grades.Select(rule => rule.Severity).SequenceEqual(Enum.GetValues<DemoInjurySeverity>()) ||
            Grades.Any(rule => string.IsNullOrWhiteSpace(rule.Name) || rule.MinimumDamage is < 1 or > 100 ||
                rule.RestTicks is < 1 or > 100_000 || rule.MinimumMedicineLevel is < 0 or > 100 ||
                rule.Herbs is < 0 or > 100 || rule.PenaltyPercent is < 1 or > 90 || rule.TreatmentTicks is < 1 or > 30) ||
            Grades.Zip(Grades.Skip(1)).Any(pair => pair.First.MinimumDamage >= pair.Second.MinimumDamage ||
                pair.First.PenaltyPercent >= pair.Second.PenaltyPercent || pair.First.RestTicks > pair.Second.RestTicks))
            throw new InvalidDataException($"{ConfigurationPath}: invalid injury grade and treatment rules.");
    }
}

public sealed record DemoInjury(DemoInjuryKind Kind, DemoInjurySeverity Severity, long AppliedAtTick,
    string BattleId, int RemainingRestTicks)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Treated { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsTreatment => !Treated && Severity > DemoInjurySeverity.Moderate;
}
