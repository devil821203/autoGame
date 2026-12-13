namespace Cultivation.Domain;

public sealed record DemoForageRules(int ForestDailyLimit, int AbundantWaterBonus, int ActionPoints)
{
    public const string ConfigurationPath = "world/playable-demo-forage.json";

    public void Validate()
    {
        if (ForestDailyLimit is < 1 or > 10 || AbundantWaterBonus is < 0 or > 10 || ActionPoints is < 1 or > 10)
            throw new InvalidDataException($"{ConfigurationPath}: invalid daily limit or action points");
    }
}

public sealed record DemoForageReceipt(string ActionId, string ActorId, HexCoord Site, long Tick);

public sealed class DemoForageState
{
    public required DemoForageRules Rules { get; init; }
    public List<DemoForageReceipt> Harvests { get; init; } = [];
}
