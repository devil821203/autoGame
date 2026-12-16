using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class DemoClanLineage
{
    internal const int MaximumSurnameLength = 8;

    internal static bool ValidSurname(string? surname) =>
        !string.IsNullOrWhiteSpace(surname) && surname.Trim().Length <= MaximumSurnameLength && surname.Trim().All(char.IsLetter);

    internal static void CreateRoot(WorldState world, DemoClanIdentity identity, string founderId) =>
        (world.ClanPeople ??= []).Add(new("founder:" + identity.FamilyId, identity.FamilyId, identity.Surname, 0, founderId));

    internal static string? AdmissionError(WorldState world, string organizationId, CharacterState candidate)
    {
        var organization = world.Organizations.SingleOrDefault(org => org.Id == organizationId);
        if (organization?.ClanIdentity is not { } family) return null;
        var lineage = world.ClanPeople?.SingleOrDefault(person => person.CharacterId == candidate.Id);
        if (!Belongs(organization, lineage, id => world.ClanPeople!.SingleOrDefault(person => person.Id == id)))
            return "世家招募須符合家姓，且可核對至少一位同族父母。";
        return world.SettlementDailyEconomy?.Ages is { } ages && DemoBreakthroughActions.Life(world, candidate) is { } life &&
            SettlementDemographics.IsWorkingAge(ages, life.Age) ? null : "世家候選人須符合現有招募年齡。";
    }

    internal static void Validate(WorldState world)
    {
        if (world.ClanPeople is null && !world.Organizations.Any(org => org.ClanIdentity is not null)) return;
        var families = new Dictionary<string, OrganizationState>(StringComparer.Ordinal);
        foreach (var org in world.Organizations.Where(org => org.ClanIdentity is not null))
        {
            var family = org.ClanIdentity!;
            if (org is not { Kind: OrganizationKind.Clan, Founding: not null } || !ValidSurname(family.Surname) ||
                family.Surname != family.Surname.Trim() || family.FamilyId != "family:" + org.Id ||
                !families.TryAdd(family.FamilyId, org))
                throw new InvalidDataException("Invalid clan identity.");
        }
        if (world.ClanPeople is not { } lineage || families.Count == 0) throw new InvalidDataException("Missing clan lineage.");
        var people = new Dictionary<string, DemoClanPerson>(StringComparer.Ordinal);
        var characters = new Dictionary<string, DemoClanPerson>(StringComparer.Ordinal);
        foreach (var person in lineage)
        {
            if (person is null || string.IsNullOrWhiteSpace(person.Id) || string.IsNullOrWhiteSpace(person.FamilyId) || person.Generation < 0 ||
                !families.TryGetValue(person.FamilyId, out var family) || family.ClanIdentity!.Surname != person.Surname ||
                !people.TryAdd(person.Id, person) ||
                person.CharacterId is { } actorId &&
                (!world.Characters.Any(actor => actor.Id == actorId && actor.MonsterKind == MonsterKind.None) ||
                    !characters.TryAdd(actorId, person)))
                throw new InvalidDataException("Invalid, duplicated or missing clan person.");
        }
        foreach (var pair in families)
        {
            var org = pair.Value;
            if (characters.GetValueOrDefault(org.Founding!.FounderId) is not { Generation: 0 } founder ||
                founder.FamilyId != pair.Key || founder.Id != "founder:" + pair.Key ||
                world.Characters.Where(actor => actor.OrganizationId == org.Id)
                    .Any(actor => !Belongs(org, characters.GetValueOrDefault(actor.Id), id => people.GetValueOrDefault(id))))
                throw new InvalidDataException("Clan founder or member lacks authorized lineage.");
        }
        foreach (var person in people.Values)
        {
            if (person.Generation == 0 ? person.FirstParentId is not null || person.SecondParentId is not null ||
                    person.CharacterId is not null && families[person.FamilyId].Founding!.FounderId != person.CharacterId :
                person.FirstParentId is not null && person.FirstParentId == person.SecondParentId ||
                !HasFamilyParent(person, person.FamilyId, id => people.GetValueOrDefault(id)) ||
                !OlderParent(person.FirstParentId) || !OlderParent(person.SecondParentId))
                throw new InvalidDataException("Clan lineage has a missing, repeated or invalid ancestral link.");

            bool OlderParent(string? id) => id is null || people.GetValueOrDefault(id) is { } parent && parent.Generation < person.Generation;
        }
    }

    private static bool HasFamilyParent(DemoClanPerson person, string family, Func<string, DemoClanPerson?> find) =>
        person.FirstParentId is { } first && find(first)?.FamilyId == family ||
        person.SecondParentId is { } second && find(second)?.FamilyId == family;

    private static bool Belongs(OrganizationState organization, DemoClanPerson? person, Func<string, DemoClanPerson?> find) =>
        organization.ClanIdentity is { } family && person is not null && person.Surname == family.Surname && person.FamilyId == family.FamilyId &&
        (organization.Founding?.FounderId == person.CharacterId || person.Generation > 0 && HasFamilyParent(person, family.FamilyId, find));
}
