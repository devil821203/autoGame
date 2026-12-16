namespace Cultivation.Domain;

public sealed record DemoClanIdentity(string FamilyId, string Surname);

public sealed record DemoClanPerson(string Id, string FamilyId, string Surname, int Generation,
    string? CharacterId = null, string? FirstParentId = null, string? SecondParentId = null);
