using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class SocialIntegrity
{
    internal static void Validate(WorldState w)
    {
        var actors = w.Characters.ToDictionary(c => c.Id, StringComparer.Ordinal);
        if (w.SocialRules is { } pricing && (pricing.LessonDiscountTrustThreshold is < 1 or > 100 || pricing.LessonTrustDiscountPercent is < 0 or > 100)) throw new InvalidDataException("Invalid lesson discount rules.");
        if (w.SocialRules is { MissionReputationPerItem: < 0 or > 100 }) throw new InvalidDataException("Invalid mission reputation reward.");
        if (w.SocialRules is { SuccessionHealthThreshold: < 1 or > 100 }) throw new InvalidDataException("Invalid succession health threshold.");
        if (w.SocialRules?.MemberWelfareItems is { } items &&
            (items.Length == 0 || items.Distinct(StringComparer.Ordinal).Count() != items.Length ||
             items.Any(item => item is not ("food" or "ointment") || !w.Items.Any(definition => definition.Id == item))))
            throw new InvalidDataException("organizations/playable-demo-member-welfare.json: invalid welfare goods");
        if (w.OrganizationPolicies.Select(p => p.OrganizationId).Distinct().Count() != w.OrganizationPolicies.Count ||
            w.OrganizationPolicies.Any(p => w.SocialRules is null || !GovernanceActions.ValidPolicy(p) || !w.Organizations.Any(o => o.Id == p.OrganizationId && o.LeaderId is not null))) throw new InvalidDataException("Invalid organization policies.");
        if (w.SocialRules is not { } r)
        {
            if (w.Relationships.Count > 0 || w.SocialOffers.Count > 0 || w.Characters.Any(c => c.MentorId is not null || c.SocialCooldownUntil != 0)) throw new InvalidDataException("Social state without rules.");
            return;
        }
        if (r.OfferLifetimeTicks <= 0 || r.CooldownTicks <= 0 || r.LessonPrice <= 0 || r.LessonExperience <= 0 || r.AffinityGain is < 1 or > 100 || r.TrustGain is < 1 or > 100 || r.MaximumMembers <= 0) throw new InvalidDataException("Invalid social rules.");
        if (r.RelationshipDetails is { } details && (details.FamiliarityPerInteraction is < 1 or > 100 ||
            details.RespectForMentor is < 0 or > 100))
            throw new InvalidDataException($"{DemoRelationshipRules.ConfigurationPath}: invalid relationship values.");
        if (r.RelationshipDetails?.Decay is { } decay && (decay.DaysPerInterval is < 1 or > 120 ||
            decay.MentorshipIntervalMultiplier is < 1 or > 30 ||
            new[] { decay.Affinity, decay.Trust, decay.Familiarity, decay.Awe, decay.Grudge }.Any(rate => rate is < 0 or > 100)))
            throw new InvalidDataException($"{DemoRelationshipRules.ConfigurationPath}: invalid relationship decay.");
        if (w.Relationships.Select(s => (s.FromId, s.ToId)).Distinct().Count() != w.Relationships.Count || w.Relationships.Any(s => !actors.ContainsKey(s.FromId) || !actors.ContainsKey(s.ToId) || s.FromId == s.ToId || s.Affinity is < -100 or > 100 || s.Trust is < -100 or > 100 || s.Grudge is < 0 or > 100)) throw new InvalidDataException("Invalid sparse relationships.");
        if (w.Relationships.Any(relation => relation.Familiarity is < 0 or > 100 || relation.Awe is < 0 or > 100 ||
            (relation.LastInteraction is { } interaction
                ? r.RelationshipDetails is null || string.IsNullOrWhiteSpace(interaction.ActionId) || interaction.Tick < 0 ||
                    interaction.Tick > w.Clock.Tick || interaction.Kind is { } kind && !Enum.IsDefined(kind)
                : relation.Familiarity != 0 || relation.Awe != 0)))
            throw new InvalidDataException("Invalid detailed relationship interaction.");
        var paidRelationships = w.Relationships.Where(relation => relation.LastInteraction?.Kind == RelationshipInteractionKind.PaidService).ToArray();
        if (paidRelationships.Length > 0)
        {
            var completed = w.PaidServiceReceipts.Where(receipt => receipt.Success)
                .ToLookup(receipt => receipt.ActionId, StringComparer.Ordinal);
            if (r.RelationshipDetails?.LearnFromPaidServices != true || paidRelationships.Any(relation =>
                !completed[relation.LastInteraction!.ActionId].Any(receipt => receipt.Tick == relation.LastInteraction.Tick &&
                    ((receipt.Contract.ClientId, receipt.Contract.ProviderId) == (relation.FromId, relation.ToId) ||
                     (receipt.Contract.ProviderId, receipt.Contract.ClientId) == (relation.FromId, relation.ToId)))))
                throw new InvalidDataException("Relationship service interaction does not match a completed paid service.");
        }
        if (w.SocialOffers.Select(s => s.Id).Distinct().Count() != w.SocialOffers.Count || w.SocialOffers.Any(s => !actors.ContainsKey(s.FromId) || !actors.ContainsKey(s.ToId) || s.FromId == s.ToId || !Enum.IsDefined(s.Kind) || !Enum.IsDefined(s.Status) || s.ExpiresTick <= 0 ||
            s.Status == SocialOfferStatus.Pending && (w.Time?.IndependentSocialExpiryEvents==true?s.ExpiresAtSeconds<w.Time.DiscreteEvents!.WorldTime:s.ExpiresTick <= w.Clock.Tick) || s.Kind is SocialOfferKind.Recruitment or SocialOfferKind.Succession && !w.Organizations.Any(o => o.Id == s.OrganizationId))) throw new InvalidDataException("Invalid social offer.");
        foreach (var actor in w.Characters)
        {
            if (actor.SocialCooldownUntil < 0) throw new InvalidDataException("Invalid social cooldown.");
            var seen = new HashSet<string>(StringComparer.Ordinal) { actor.Id };
            var current = actor;
            while (current.MentorId is not null)
            {
                if (!actors.TryGetValue(current.MentorId, out var mentor) || !seen.Add(mentor.Id)) throw new InvalidDataException("Invalid mentor or mentorship cycle.");
                current = mentor;
            }
        }
    }
}

