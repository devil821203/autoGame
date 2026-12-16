namespace Cultivation.Domain;

public enum SettlementBuildingKind { TownHall, Housing, Farm, Forestry, Mine, Smithy, Pharmacy, Shop, Dormitory, SeniorDormitory, Clinic }
public enum SettlementTerrainRequirement { Land, Plains, Forest, Mountain }
public sealed record SettlementBuildingRule(SettlementBuildingKind Kind,
    SettlementTerrainRequirement Terrain, bool RequiresEmployees);
public sealed record SettlementBuilding(string Id, SettlementBuildingKind Kind, HexCoord Position,
    int EmployeeCount, int EmployeeLimit)
{
    public long PaidThroughTick { get; init; }
    public string? OwnerOrganizationId { get; init; }
    public int? Level { get; init; }
    public decimal TaxRemainder { get; init; }
    public int LaborCount { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? OreRemaining { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? Condition { get; init; }
}
// Assets belong to the existing OrganizationId ledger account, never a duplicate inventory.
public sealed class SettlementState
{
    public string Id { get; set; } = "";
    public string SiteId { get; set; } = "";
    public string OrganizationId { get; set; } = "";
    public string ResidentsAccountId { get; set; } = "";
    public long LastPayrollTick { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<PopulationIncomeReceipt>? PopulationIncome { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<SettlementShopTaxReceipt>? ShopTaxReceipts { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SortedDictionary<int,int>? ResidentsByAge { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<SettlementMaintenanceReceipt>? Maintenance { get; set; }
    public Dictionary<string, long> Influence { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long AutonomousInfluence { get; set; }
    public int Level { get; set; }
    public decimal Happiness { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SettlementHappinessSample? LastHappiness { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SettlementRankObservation? RankObservation { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<SettlementRankUpgrade>? RankUpgrades { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<SettlementRankDecline>? RankDeclines { get; set; }
    public int Population { get; set; }
    public long GrowthProgress { get; set; }
    public int PopulationCapacity { get; set; }
    public int WorkingPopulation { get; set; }
    public List<HexCoord> Territory { get; set; } = [];
    public List<SettlementBuilding> Buildings { get; set; } = [];
}

public readonly record struct SettlementInfluenceShare(string? OrganizationId, long Points, Int128 Total)
{
    public decimal Fraction => Total == 0 ? (OrganizationId is null ? 1 : 0) : Points / (decimal)Total;
    public bool MeetsPolicyThreshold => OrganizationId is not null && Total > 0 && (Int128)Points * 5 >= Total * 4;
    public bool MeetsControlThreshold => OrganizationId is not null && Total > 0 && Points == Total;

    public static IEnumerable<SettlementInfluenceShare> Read(SettlementState settlement)
    {
        Int128 total = settlement.AutonomousInfluence;
        foreach (long points in settlement.Influence.Values)
            total += points;
        yield return new(null, settlement.AutonomousInfluence, total);
        foreach (var (organization, points) in settlement.Influence.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            yield return new(organization, points, total);
    }
}

public static class SettlementPlacement
{
    public static bool Allows(SettlementBuildingRule rule, HexTile tile) => rule.Terrain switch
    {
        SettlementTerrainRequirement.Land => HexNavigation.Passable(tile),
        SettlementTerrainRequirement.Plains => tile.Terrain == HexTerrain.Plains && !tile.Forest && !tile.Mountain,
        SettlementTerrainRequirement.Forest => tile.Forest && HexNavigation.Passable(tile),
        SettlementTerrainRequirement.Mountain => tile.Mountain && !HexNavigation.IsWater(tile),
        _ => false
    };
}
