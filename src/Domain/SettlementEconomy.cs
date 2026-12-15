namespace Cultivation.Domain;

public sealed record SettlementLevelRule(int Level, int RequiredPopulation, long Stones, long Wood);
public sealed record SettlementShopPrice(string Item, long Buy, long Sell);
public sealed record DemoSettlementRankRules(int UpgradeDays, decimal MinimumHappiness)
{
    public const string ConfigurationPath = "settlements/playable-demo-rank.json";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int DeclineDays { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public decimal MaximumDeclineHappiness { get; init; }

    public void Validate()
    {
        if (UpgradeDays is < 1 or > 120 || MinimumHappiness is < 0 or > 100 ||
            DeclineDays is < 0 or > 120 || MaximumDeclineHappiness < 0 ||
            DeclineDays > 0 && MaximumDeclineHappiness >= MinimumHappiness)
            throw new InvalidDataException($"{ConfigurationPath}: invalid upgrade or decline duration or happiness.");
    }
}
public sealed record SettlementRankObservation(long LastDayTick, int EligibleDays)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int DecliningDays { get; init; }
}
public sealed record SettlementRankUpgrade(string ActionId, long Tick, int Level);
public sealed record SettlementRankDecline(string ActionId, long Tick, int Level);
public sealed record SettlementBarterPayment(string Item, long Quantity);
public sealed record SettlementShopTaxRules(int RateBasisPoints, int MaximumInfluenceReliefBasisPoints)
{
    public const string ConfigurationPath = "settlements/playable-demo-shop-tax.json";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool TaxSales { get; init; }
}
public sealed record SettlementShopTaxReceipt(string ActionId, string BuyerId, string ShopOwnerId, long Tick,
    long Subtotal, long Tax, long Influence, Int128 TotalInfluence)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SellerId { get; init; }
}
public sealed record SettlementRuntimeRules(int InitialLevel, int InitialPopulation, decimal InitialHappiness,
    decimal MinimumHappiness, decimal MaximumHappiness, long InitialStones, int HallCapacity,
    int HousingCapacity, int HallCapacityPerLevel, int EmployeeLimit, long DailyWage,
    long DailyOutputPerEmployee, long MaterialInfluence, long BuildingInfluence,
    Dictionary<SettlementBuildingKind, string> Outputs, List<SettlementLevelRule> Levels,
    List<SettlementShopPrice> Prices)
{
    public Dictionary<SettlementBuildingKind,long>? DailyOutputOverrides { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool BarterEnabled { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SettlementShopTaxRules? ShopTax { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoSettlementRankRules? RankProgression { get; init; }
    public long DailyOutput(SettlementBuildingKind kind) => DailyOutputOverrides?.GetValueOrDefault(kind,DailyOutputPerEmployee) ?? DailyOutputPerEmployee;
}
public sealed record SettlementDemoLayout(string SiteId, HexCoord Forest, HexCoord Mountain);
public sealed record SettlementDayReceipt(string Id, string SettlementId, string BuildingId,
    long Tick, int Employees, long Wages, string? Output, long Quantity)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? WorkerHours { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FreshWaterLevel? FarmWater { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? OreBefore { get; init; }
    public int Laborers { get; init; }
    public string? OwnerId { get; init; }
    public bool Automatic { get; init; }
    public long GrossQuantity { get; init; }
    public long TaxQuantity { get; init; }
    public decimal TaxRemainder { get; init; }
}
public sealed record SettlementInfluenceReceipt(string Id, string SettlementId, string OrganizationId,
    string ResourceId, long Quantity, long Points);
public sealed record SettlementConstructionRule(SettlementBuildingKind Kind, long Stones, long Wood);
public sealed record SettlementConstructionReceipt(string Id, string SettlementId, string BuildingId,
    string SponsorId, long Tick, SettlementBuildingKind Kind, HexCoord Position, long Stones, long Wood, long Points);
