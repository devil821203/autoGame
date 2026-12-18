using System.Text.Json.Serialization;

namespace Cultivation.Domain;

public enum IntelligenceField { Geography, Food, Wildlife, Herbs, Spirit, Ore }
public enum IntelligenceSource { Direct, Public, Purchased }

public sealed record IntelligencePolicy(int FreshnessSeconds, int ReportReward, int DetailPrice)
{
    public const string ConfigurationPath = "world/playable-demo-intelligence.json";
    public int TownSurveyRadius { get; init; } = 1;
}

public sealed record ObservedGeography(HexTerrain Terrain, bool Mountain, bool Forest, string? SiteName, SiteKind? SiteKind,
    string? SiteId = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool HasLandmark { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool TerrainOnly { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool HasRoad { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool HerbGroveLandmark { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool HerbGroveTrail { get; init; }
}
public sealed record IntelligenceObservation(int Id, HexCoord Cell, IntelligenceField Field, long ObservedAt,
    string Observer, ObservedGeography? Geography = null, int? Amount = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? SmallGame { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Wolves { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Bandits { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? SurveyActionId { get; init; }
}
public sealed record IntelligenceReference(int ObservationId, long AcquiredAt, IntelligenceSource Source, string? CenterId = null);
public sealed record ExplorationCommission(string CenterId, HexCoord Target, long AcceptedAt);
public sealed record IntelligenceReceipt(string ActionId, string ActorId, string CenterId, int ObservationId,
    long SettledAt, long Amount, bool Report, bool Commission);

public sealed class ExplorationIntelligenceState
{
    public IntelligencePolicy Policy { get; init; } = null!;
    public List<IntelligenceObservation> Observations { get; init; } = [];
    public Dictionary<string, Dictionary<string, IntelligenceReference>> People { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, Dictionary<string, int>> Centers { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, ExplorationCommission> Commissions { get; init; } = new(StringComparer.Ordinal);
    public List<IntelligenceReceipt> Receipts { get; init; } = [];

    [JsonIgnore] public Dictionary<HexCoord, int> SharedGeography { get; } = [];
}
