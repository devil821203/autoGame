using System.Text.Json.Serialization;

namespace Cultivation.Domain;

public sealed record DemoForageRules(int ForestDailyLimit, int AbundantWaterBonus, int ActionPoints,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DemoShoreForageRules? Shore = null)
{
    public const string ConfigurationPath = "world/playable-demo-forage.json";

    public void Validate()
    {
        if (ForestDailyLimit is < 1 or > 10 || AbundantWaterBonus is < 0 or > 10 || ActionPoints is < 1 or > 10)
            throw new InvalidDataException($"{ConfigurationPath}: invalid daily limit or action points");
        if (Shore is { } shore && (shore.RiverDailyLimit is < 0 or > 10 ||
            shore.LakeDailyLimit is < 0 or > 10 || shore.CoastDailyLimit is < 0 or > 10))
            throw new InvalidDataException($"{ConfigurationPath}: Shore daily limits must be between 0 and 10");
    }
}

public sealed record DemoShoreForageRules(int RiverDailyLimit, int LakeDailyLimit, int CoastDailyLimit);

public sealed record DemoForageReceipt(string ActionId, string ActorId, HexCoord Site, long Tick);

public sealed class DemoForageState
{
    public required DemoForageRules Rules { get; init; }
    public List<DemoForageReceipt> Harvests { get; init; } = [];
}
