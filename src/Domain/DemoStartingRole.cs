namespace Cultivation.Domain;

public sealed record DemoStartingRole(string Id, string Name, string FirstGoal,
    Aspiration Aspiration = Aspiration.Balanced,
    TestProfession Profession = TestProfession.None,
    OrganizationPosition Position = OrganizationPosition.None,
    Dictionary<string, long>? Stock = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? PlayerGoal = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AutonomousActionCategory[]? PriorityFocus { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string ActiveGoal => PlayerGoal ?? FirstGoal;
}
