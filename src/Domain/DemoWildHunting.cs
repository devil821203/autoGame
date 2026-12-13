namespace Cultivation.Domain;

public sealed record DemoWildHuntingRules(int Plains, int Desert, int ForestBonus, int FreshWaterBonus,
    int RecoveryPerDay, int HarvestDepletion, int SearchDepletion)
{
    public const string ConfigurationPath = "world/playable-demo-wild-hunting.json";

    public void Validate()
    {
        if (Plains is < 1 or > 100 || Desert is < 1 or > 100 || ForestBonus is < 0 or > 100 ||
            FreshWaterBonus is < 0 or > 100 || RecoveryPerDay is < 1 or > 100 ||
            HarvestDepletion is < 1 or > 100 || SearchDepletion is < 1 or > 100 || SearchDepletion > HarvestDepletion)
            throw new InvalidDataException($"{ConfigurationPath}: invalid abundance, recovery or depletion values");
    }
}

public sealed class DemoWildHuntingState
{
    public required DemoWildHuntingRules Rules { get; init; }
    public List<DemoWildHuntReceipt> Hunts { get; init; } = [];
}

public sealed record DemoWildHuntReceipt(string ActionId, string ActorId, HexCoord Site, long Tick,
    int Capacity, int Before, int Roll, int After)
{
    public bool Caught => Roll < Before;
}
