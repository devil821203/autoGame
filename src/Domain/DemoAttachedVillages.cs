namespace Cultivation.Domain;

public sealed record DemoAttachedVillageRules(BuildingDefinition Building, int PopulationCapacity, int RecruitmentSlotsPerPeriod)
{
    public const string ConfigurationPath = "settlements/playable-demo-attached-village.json";
    public const string BuildingId = "attached-village";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int PrivateStorageCapacity { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool HouseHiredWorkers { get; init; }
}
public sealed record DemoAttachedVillage(string BuildingId, string ParentOrganizationId, string ParentSiteId,
    HexCoord Position, long CompletedAtTick)
{
    public const string ResidencePrefix = "attached-home:";
    public string ResidenceId() => ResidencePrefix + BuildingId;

    public int NamedResidents(WorldState world)
    {
        string home = ResidenceId();
        return world.Characters.Count(actor => actor.Stamina?.HomeLocationId == home &&
            actor.MortalCultivation?.DemoLife?.NaturalDeathAtTick is null);
    }

    public int HiredResidents(WorldState world) => world.LaborRecruitments.Count(hire => hire.AttachedVillageId == BuildingId);
}

public sealed class DemoAttachedVillageState
{
    public required DemoAttachedVillageRules Rules { get; init; }
    public List<DemoAttachedVillage> Villages { get; init; } = [];
}
