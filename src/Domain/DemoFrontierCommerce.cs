namespace Cultivation.Domain;

public sealed record DemoFrontierCommodity(string ItemId, long OpeningStock, long Capacity, long Produced, long Consumed);
public sealed record DemoFrontierIndustry(string BiomeId, DemoFrontierCommodity[] Commodities);
public sealed record DemoFrontierCommerceRules(int DaysPerPeriod, long OpeningMoney, DemoFrontierIndustry[] Industries)
{
    public const string ConfigurationPath = "economy/playable-demo-frontier-commerce.json";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoFrontierCaravanRules? Caravans { get; init; }
}

public sealed record DemoFrontierCaravanRules(long MaximumCargo, long LocalReservePerResident, int MinimumTravelDays,
    int ImportMarkupPercent, int ExportDiscountPercent, int ReturnRiskPercent)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int TransitLossPercent { get; init; }
}

public enum FrontierCaravanStatus { InTransit, Arrived, Returned }
public enum FrontierCaravanReturnReason { RouteUnavailable, TransitRisk, ReceivingCapacity }

public sealed record DemoFrontierCaravan(string Id, string TradingPointId, string SettlementId, bool Import,
    string ItemId, long Quantity, long Money, long DispatchTick, long ArrivalTick, HexCoord Border,
    long RouteTicks, FrontierCaravanStatus Status = FrontierCaravanStatus.InTransit)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HexCoord? MaterializedDepot { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? ClosedTick { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FrontierCaravanReturnReason? ReturnReason { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long CargoLost { get; init; }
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
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<DemoFrontierCaravan>? Caravans { get; set; }
}
