namespace Cultivation.Domain;

public sealed record DemoSpiritGeneratorRules(int DailyEnergyLimit, int EnergyPerStone, int MinimumReserve)
{
    public const string ConfigurationPath = "world/playable-demo-spirit-generator.json";
    public const string BuildingPath = "buildings/playable-demo-spirit-generator.json";
    public const string BuildingId = "spirit-generator";

    public void Validate()
    {
        if (DailyEnergyLimit is < 1 or > 1000 || EnergyPerStone < 1 || EnergyPerStone > DailyEnergyLimit ||
            MinimumReserve is < 0 or > 100_000)
            throw new InvalidDataException($"{ConfigurationPath}: invalid generator limit, conversion rate or reserve");
    }
}

public sealed record SpiritGenerationReceipt(string BuildingId, string OwnerId, HexCoord Cell, long Tick,
    long Before, long Remaining, long SpiritStones);

public sealed class DemoSpiritGeneratorState
{
    public required DemoSpiritGeneratorRules Rules { get; init; }
    public List<SpiritGenerationReceipt> Receipts { get; init; } = [];
}
