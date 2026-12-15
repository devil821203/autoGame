namespace Cultivation.Domain;

public sealed record DemoAttachedVillageRules(BuildingDefinition Building, int PopulationCapacity, int RecruitmentSlotsPerPeriod)
{
    public const string ConfigurationPath = "settlements/playable-demo-attached-village.json";
    public const string BuildingId = "attached-village";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int PrivateStorageCapacity { get; init; }
}
public sealed record DemoAttachedVillage(string BuildingId, string ParentOrganizationId, string ParentSiteId,
    HexCoord Position, long CompletedAtTick)
{
    public const string ResidencePrefix = "attached-home:";
    public string ResidenceId() => ResidencePrefix + BuildingId;
}

public sealed class DemoAttachedVillageState
{
    public required DemoAttachedVillageRules Rules { get; init; }
    public List<DemoAttachedVillage> Villages { get; init; } = [];
}
