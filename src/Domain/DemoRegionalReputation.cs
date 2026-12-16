namespace Cultivation.Domain;

public enum RegionalReputationKind { Martial, Commercial, Professional, Social, Infamy }

public sealed record DemoRegionalReputationRules(int MaximumScore, int PerOrderFill, int PerCompletedService, int PerMissionDelivery)
{
    public const string ConfigurationPath = "organizations/playable-demo-regional-reputation.json";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int PerBoardVictory { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int PerWitnessedHostileAttack { get; init; }
}

public sealed record RegionalReputationAward(string SourceId, string OwnerId, string RegionId,
    RegionalReputationKind Kind, long Tick, int Points);

public sealed record RegionalHostileAttack(string ActionId, string AttackerId, string DefenderId, string WitnessId,
    HexCoord Position, long Tick, int EventIndex, long EventSequence);

public sealed class DemoRegionalReputationState
{
    public required DemoRegionalReputationRules Rules { get; init; }
    public List<RegionalReputationAward> Awards { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<RegionalHostileAttack>? WitnessedAttacks { get; set; }
}
