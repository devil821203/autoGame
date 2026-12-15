namespace Cultivation.Domain;

public sealed record DemoFrontierCommodity(string ItemId, long OpeningStock, long Capacity, long Produced, long Consumed);
public sealed record DemoFrontierIndustry(string BiomeId, DemoFrontierCommodity[] Commodities);
public sealed record DemoFrontierCommerceRules(int DaysPerPeriod, long OpeningMoney, DemoFrontierIndustry[] Industries)
{
    public const string ConfigurationPath = "economy/playable-demo-frontier-commerce.json";
}

public sealed record DemoFrontierTradingPoint(HexCoord Address, string AccountId, string BiomeId)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? PublishedAtSequence { get; init; }
}

public sealed class DemoFrontierCommerce
{
    public required DemoFrontierCommerceRules Rules { get; init; }
    public required DemoFrontierTradingPoint[] Points { get; init; }
    public long LastPeriod { get; set; }
}
