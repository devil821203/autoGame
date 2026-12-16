namespace Cultivation.Domain;

public sealed record DemoWildHuntingRules(int Plains, int Desert, int ForestBonus, int FreshWaterBonus,
    int RecoveryPerDay, int HarvestDepletion, int SearchDepletion,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? HideYield = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? MarketMinimumAbundance = null)
{
    public const string ConfigurationPath = "world/playable-demo-wild-hunting.json";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoWildHuntRareHideRules? RareForestHide { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AuditRegionalCoverage { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoWildHuntSensesRules? Senses { get; init; }

    public void Validate()
    {
        if (Plains is < 1 or > 100 || Desert is < 1 or > 100 || ForestBonus is < 0 or > 100 ||
            FreshWaterBonus is < 0 or > 100 || RecoveryPerDay is < 1 or > 100 ||
            HarvestDepletion is < 1 or > 100 || SearchDepletion is < 1 or > 100 || SearchDepletion > HarvestDepletion ||
            HideYield is < 1 or > 3 || MarketMinimumAbundance is < 1 or > 100 ||
            Senses is { } senses && (senses.Reference is < 0 or > 1000 ||
                senses.PointsPerChancePercent is < 1 or > 100 || senses.MaximumChanceBonus is < 1 or > 100) ||
            RareForestHide is { } rare && (HideYield is null || rare.ChancePercent is < 1 or > 100 || rare.ExtraHide is < 1 or > 2))
            throw new InvalidDataException($"{ConfigurationPath}: invalid abundance, recovery or depletion values");
    }
}

public sealed record DemoWildHuntRareHideRules(int ChancePercent, int ExtraHide);
public sealed record DemoWildHuntSensesRules(int Reference, int PointsPerChancePercent, int MaximumChanceBonus)
{
    public int Chance(int abundance, decimal effectiveSenses) => Math.Min(100, abundance +
        (int)Math.Min(MaximumChanceBonus, decimal.Floor(Math.Max(0, effectiveSenses - Reference) / PointsPerChancePercent)));
}

public sealed class DemoWildHuntingState
{
    public required DemoWildHuntingRules Rules { get; init; }
    public List<DemoWildHuntReceipt> Hunts { get; init; } = [];
}

public sealed record DemoWildHuntReceipt(string ActionId, string ActorId, HexCoord Site, long Tick,
    int Capacity, int Before, int Roll, int After)
{
    public bool Caught => Roll < (Attempt?.Chance ?? Before);
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int HideQuantity { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? RareHideRoll { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoWildHuntAttempt? Attempt { get; init; }
}

public sealed record DemoWildHuntAttempt(decimal EffectiveSenses, int Chance, ulong RandomBefore, ulong RandomAfter);
