namespace Cultivation.Domain;

public sealed record SettlementResidentConsumption(string ResourceId, long UnitsPerResident, long MoneyPerUnit)
{
    public long? MaximumUnitsPerResident { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public long MaximumUnits => MaximumUnitsPerResident ?? UnitsPerResident;
}
public sealed record SettlementPopulationGrowthRules(long InitialValue, long MinimumValue, long Threshold,
    long PointsPerGroup, int PopulationPerThreshold)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SettlementPopulationWaterRules? Water { get; init; }
}
public sealed record SettlementPopulationWaterRules(decimal Scarce, decimal Ordinary, decimal Abundant)
{
    public const string ConfigurationPath = "settlements/playable-demo-population-water.json";

    public void Validate()
    {
        if (Scarce <= 0 || Scarce > Ordinary || Ordinary > Abundant || Abundant > 2)
            throw new InvalidDataException($"{ConfigurationPath}: expected ordered growth ratios above zero through 2");
    }

    public long PositiveGrowth(long points, FreshWaterLevel source) => checked((long)decimal.Floor(points * (source switch
    {
        FreshWaterLevel.Scarce => Scarce,
        FreshWaterLevel.Ordinary => Ordinary,
        FreshWaterLevel.Abundant => Abundant,
        _ => throw new InvalidDataException("Invalid freshwater level for population growth")
    })));
}
public sealed record SettlementFarmWaterRules(decimal Scarce, decimal Ordinary, decimal Abundant)
{
    public const string ConfigurationPath = "settlements/playable-demo-farm-water.json";

    public void Validate()
    {
        if (Scarce <= 0 || Scarce > Ordinary || Ordinary > Abundant || Abundant > 2)
            throw new InvalidDataException($"{ConfigurationPath}: expected ordered productivity ratios above zero through 2");
    }

    public long Yield(long baseYield, FreshWaterLevel water) => checked((long)decimal.Floor(baseYield * (water switch
    {
        FreshWaterLevel.Scarce => Scarce,
        FreshWaterLevel.Ordinary => Ordinary,
        FreshWaterLevel.Abundant => Abundant,
        _ => throw new InvalidDataException("Invalid freshwater level for farm production")
    })));
}

public sealed record SettlementDailyEconomyRules(List<SettlementResidentConsumption> Consumption)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PopulationIncomeRules? Income { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SettlementAgeRules? Ages { get; init; }
    public SettlementPopulationGrowthRules? PopulationGrowth { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SettlementFarmWaterRules? FarmWater { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SettlementMineRules? Mines { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SettlementMaintenanceRules? Maintenance { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SettlementHappinessRules? Happiness { get; init; }
}
public sealed record SettlementHappinessRules(int Food, int Housing, int Safety, int Wages, int Medical, int FreshWater,
    decimal MaximumDailyChange, decimal TargetHousingOccupancy, decimal ScarceFreshWater, decimal OrdinaryFreshWater)
{
    public const string ConfigurationPath = "settlements/playable-demo-happiness.json";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public decimal MaximumGrowthAdjustment { get; init; }

    public void Validate()
    {
        int[] weights = [Food, Housing, Safety, Wages, Medical, FreshWater];
        if (weights.Any(weight => weight is < 1 or > 100) || weights.Sum() != 100 ||
            MaximumDailyChange is <= 0 or > 100 || TargetHousingOccupancy is <= 0 or > 1 ||
            ScarceFreshWater < 0 || ScarceFreshWater > OrdinaryFreshWater || OrdinaryFreshWater > 1 ||
            MaximumGrowthAdjustment is < 0 or > 0.5m)
            throw new InvalidDataException($"{ConfigurationPath}: invalid weights, daily change or occupancy.");
    }
}
public sealed record SettlementHappinessSample(long Tick, decimal Previous, decimal Food, decimal Housing,
    decimal Safety, decimal Wages, decimal Medical, decimal FreshWater);
public sealed record SettlementMineRules(long OrePerDeposit, int InitialWorkers)
{
    public const string ConfigurationPath = "settlements/playable-demo-mines.json";

    public void Validate(int employeeLimit)
    {
        if (OrePerDeposit is < 1 or > 1_000_000 || InitialWorkers < 1 || InitialWorkers > employeeLimit)
            throw new InvalidDataException($"{ConfigurationPath}: invalid OrePerDeposit or InitialWorkers");
    }
}
public sealed record SettlementAgeRules(int WorkingAge,int RetirementAge,int MaximumAge,SortedDictionary<int,int> InitialAgeWeights)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? HoursPerShift { get; init; }
}
public sealed record SettlementMigration(long Tick,string Origin,string Destination,int Age,string BuildingId,long HouseholdMoney);
public sealed record PopulationIncomeRules(int DaysPerPeriod,int MoneyPerResident,int ControllerPercent);
public sealed record PopulationIncomeReceipt(long Period,long Tick,int Population,string? ControllerId);
public sealed record SettlementConsumptionReceipt(string Id, string SettlementId, long Tick, int Population,
    int SettlementLevel, string ResourceId, long StockBefore, long ReservedQuantity, long Quantity, long Income);
public sealed record SettlementPopulationReceipt(string Id, string SettlementId, long Tick, int PopulationBefore,
    int Capacity, long ProgressBefore, long ConsumedGroups, long MinimumGroups, long Delta,
    int AddedPopulation, int PopulationAfter, long ProgressAfter)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int NaturalDeaths { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? WorkingPopulationBefore { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FreshWaterLevel? SettlementWater { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public decimal? HappinessAtOpening { get; init; }
}
