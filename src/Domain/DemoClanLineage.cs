namespace Cultivation.Domain;

public sealed record DemoClanIdentity(string FamilyId, string Surname);

public sealed record DemoClanPerson(string Id, string FamilyId, string Surname, int Generation,
    string? CharacterId = null, string? FirstParentId = null, string? SecondParentId = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoClanResidence? Residence { get; init; }
}

public sealed record DemoClanResidence(string SettlementId, long BirthYear);
