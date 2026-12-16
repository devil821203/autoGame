namespace Cultivation.Domain;

public sealed record OrganizationPolicy(string OrganizationId, bool OpenApplications = false,
    int MaximumMembers = 30, long MinimumReputation = 0, bool MissionsMembersOnly = false)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? CreedSelection { get; init; }
}
