namespace Cultivation.Domain;

public sealed record DemoCropRules(BuildingDefinition Plot, ItemDefinition Seed, LifeRecipe SeedPreparation,
    string CropItem, int GrowthDays, int PlantActionPoints, int HarvestActionPoints, int SeedCost, int Yield,
    FreshWaterLevel MinimumWater, long MinimumSpirit)
{
    public const string ConfigurationPath = "life/playable-demo-crops.json";
    public const string PlotId = "medicinal-plot";
}

public sealed record DemoCropCycle(string PlantId, string BuildingId, string PlanterId, long PlantedAt, long MatureAt,
    string? HarvestId = null, string? HarvesterId = null, long? HarvestedAt = null);

public sealed class DemoCropState
{
    public required DemoCropRules Rules { get; init; }
    public List<DemoCropCycle> Cycles { get; init; } = [];
}
