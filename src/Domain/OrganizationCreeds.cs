namespace Cultivation.Domain;

public enum OrganizationCreedEffectScope { SameFamilyMember }

public sealed record OrganizationCreedEffect(OrganizationCreedEffectScope Scope, string StackingGroup,
    int AffinityGainUnits, int MaximumAbsoluteEffect)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int LoyaltyBenefitUnits { get; init; }
}

public sealed record OrganizationCreedRecognition(int EffectiveLoyalty, string[] CreedNames);

public sealed record OrganizationCreedDefinition(string Id, string Name, string Description, int Version,
    OrganizationKind[] Templates, int CapacityCost, string? ExclusiveGroup, long MinimumReputation,
    OrganizationCreedEffect[] Effects);

public sealed record OrganizationCreedCatalog(Dictionary<OrganizationKind, int> Capacity, OrganizationCreedDefinition[] Definitions)
{
    public const string ConfigurationPath = "organizations/playable-demo-creeds.json";

    public void Validate()
    {
        if (Capacity is null || Definitions is null || Capacity.Any(entry => !Enum.IsDefined(entry.Key) || entry.Value < 1) ||
            Definitions.Any(definition => definition is null || string.IsNullOrWhiteSpace(definition.Id) ||
                string.IsNullOrWhiteSpace(definition.Name) || string.IsNullOrWhiteSpace(definition.Description) ||
                definition.Version < 1 || definition.CapacityCost < 1 || definition.MinimumReputation < 0 ||
                definition.ExclusiveGroup is not null && string.IsNullOrWhiteSpace(definition.ExclusiveGroup) ||
                definition.Templates is not { Length: > 0 } || definition.Templates.Distinct().Count() != definition.Templates.Length ||
                definition.Templates.Any(kind => !Capacity.TryGetValue(kind, out int limit) || limit < definition.CapacityCost) ||
                definition.Effects is not { Length: > 0 } || definition.Effects.Any(effect => effect is null ||
                    !Enum.IsDefined(effect.Scope) || string.IsNullOrWhiteSpace(effect.StackingGroup) ||
                    effect.AffinityGainUnits is < -100 or > 100 || effect.LoyaltyBenefitUnits is < -100 or > 100 ||
                    effect.AffinityGainUnits == 0 && effect.LoyaltyBenefitUnits == 0 || effect.MaximumAbsoluteEffect is < 1 or > 100 ||
                    effect.Scope == OrganizationCreedEffectScope.SameFamilyMember && definition.Templates.Any(kind => kind != OrganizationKind.Clan))) ||
            Definitions.Select(definition => definition.Id).Distinct(StringComparer.Ordinal).Count() != Definitions.Length)
            throw new InvalidDataException($"{ConfigurationPath}: invalid creed ID, template, capacity or effect.");
    }

    public IEnumerable<OrganizationCreedDefinition> Eligible(OrganizationKind kind, long reputation) =>
        Definitions.Where(definition => definition.Templates.Contains(kind) && reputation >= definition.MinimumReputation);

    public string? SelectionError(OrganizationKind kind, IReadOnlyList<string>? selected, long? reputation = null)
    {
        if (selected is not { Count: > 0 }) return null;
        if (!Capacity.TryGetValue(kind, out int limit)) return "此組織模板沒有可選信條。";
        var unique = new HashSet<string>(StringComparer.Ordinal);
        var exclusive = new HashSet<string>(StringComparer.Ordinal);
        long cost = 0;
        foreach (string id in selected)
        {
            var definition = Definitions.SingleOrDefault(option => option.Id == id);
            if (definition is null || !definition.Templates.Contains(kind) ||
                reputation is { } currentReputation && currentReputation < definition.MinimumReputation)
                return "信條不適用此組織模板或創立資格。";
            if (!unique.Add(id)) return "不能重複選擇同一信條。";
            if (definition.ExclusiveGroup is { } group && !exclusive.Add(group)) return "選取的信條互斥。";
            cost += definition.CapacityCost;
            if (cost > limit) return "信條超過此組織的容量。";
        }
        return null;
    }

    public RelationshipState EffectiveAffinity(WorldState world, RelationshipState relationship, string? sourceOrganizationId)
    {
        if (world.SocialRules is not { } social || world.ClanPeople is null || sourceOrganizationId is null ||
            world.Organizations.SingleOrDefault(organization => organization.Id == sourceOrganizationId) is not
                { ClanIdentity: { } family, CreedIds.Count: > 0 } organization ||
            !world.ClanPeople.Any(person => person.CharacterId == relationship.ToId && person.FamilyId == family.FamilyId))
            return relationship;

        var groups = Definitions.Where(definition => organization.CreedIds!.Contains(definition.Id, StringComparer.Ordinal))
            .SelectMany(definition => definition.Effects).Where(effect => effect.Scope == OrganizationCreedEffectScope.SameFamilyMember)
            .GroupBy(effect => effect.StackingGroup, StringComparer.Ordinal);
        long affinity = relationship.Affinity;
        foreach (var group in groups)
        {
            long amount = group.Sum(effect => (long)effect.AffinityGainUnits * social.AffinityGain);
            int maximum = group.Min(effect => effect.MaximumAbsoluteEffect);
            affinity += Math.Clamp(amount, -maximum, maximum);
        }
        return relationship with { Affinity = (int)Math.Clamp(affinity, -100, 100) };
    }

    public OrganizationCreedRecognition? Recognition(WorldState world, CharacterState actor)
    {
        if (actor.OrganizationId is not { } owner ||
            actor.Position is not (OrganizationPosition.Leader or OrganizationPosition.Elder or OrganizationPosition.Member) ||
            world.SocialRules?.MemberTreatment is not { } treatment ||
            world.Organizations.SingleOrDefault(organization => organization.Id == owner) is not
                { ClanIdentity: { } family, CreedIds.Count: > 0 } organization ||
            world.ClanPeople?.Any(person => person.CharacterId == actor.Id && person.FamilyId == family.FamilyId) != true)
            return null;

        var effects = Definitions.Where(definition => organization.CreedIds!.Contains(definition.Id, StringComparer.Ordinal))
            .SelectMany(definition => definition.Effects.Where(effect => effect.Scope == OrganizationCreedEffectScope.SameFamilyMember &&
                effect.LoyaltyBenefitUnits != 0).Select(effect => (definition.Name, Effect: effect))).ToArray();
        if (effects.Length == 0) return null;

        long loyalty = actor.MemberExperience?.Loyalty ?? treatment.StartingLoyalty;
        foreach (var group in effects.GroupBy(entry => entry.Effect.StackingGroup, StringComparer.Ordinal))
        {
            long delta = group.Sum(entry => (long)entry.Effect.LoyaltyBenefitUnits * treatment.BenefitLoyalty);
            int cap = group.Min(entry => entry.Effect.MaximumAbsoluteEffect);
            loyalty += Math.Clamp(delta, -cap, cap);
        }
        return new((int)Math.Clamp(loyalty, 0, 100), effects.Select(entry => entry.Name).Distinct(StringComparer.Ordinal).ToArray());
    }
}
