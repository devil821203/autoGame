using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class NonAggressionPacts
{
    public const string ConfigurationPath = "organizations/playable-demo-nonaggression-days.json";

    public static bool Active(WorldState world, string? first, string? second)
    {
        if (first is null || second is null || first == second || world.Time?.DiscreteEvents is not { } time) return false;
        return world.SocialOffers.Any(offer => offer.Status == SocialOfferStatus.Accepted && offer.NonAggression is { } terms &&
            terms.SignedAt <= time.WorldTime && terms.EndsAt > time.WorldTime &&
            (terms.ProposerOrganizationId == first && terms.RecipientOrganizationId == second ||
             terms.ProposerOrganizationId == second && terms.RecipientOrganizationId == first));
    }

    internal static string? ValidateSigners(WorldState world, CharacterState proposer, CharacterState recipient, NonAggressionTerms? terms = null)
    {
        if (world.SocialRules?.NonAggressionDays is null || world.Time?.DiscreteEvents is not { } time)
            return "此世界尚未啟用互不侵犯協議。";
        if (proposer.OrganizationId is not { } first || recipient.OrganizationId is not { } second || first == second ||
            !IsLeader(world, proposer, first) || !IsLeader(world, recipient, second) || proposer.HexPosition != recipient.HexPosition ||
            terms is not null && (terms.ProposerOrganizationId != first || terms.RecipientOrganizationId != second))
            return "須由兩個組織的現任首領同地確認。";
        if (Active(world, first, second)) return "雙方已有生效的互不侵犯協議。";
        try { _ = checked(time.WorldTime + (terms?.DurationSeconds ?? Duration(world))); }
        catch (OverflowException) { return "協議期限超出可支援的世界時間。"; }
        return null;
    }

    internal static long Duration(WorldState world) => checked((long)world.SocialRules!.NonAggressionDays!.Value *
        world.Time!.Rules.TicksPerDay * DiscreteTime.SecondsPerStep(world));

    private static bool IsLeader(WorldState world, CharacterState actor, string organization) => actor.Health > 0 &&
        actor.Position == OrganizationPosition.Leader && world.Organizations.Any(item => item.Id == organization && item.LeaderId == actor.Id);

    internal static void ValidateHistory(WorldState world, IReadOnlySet<string> processed)
    {
        if (world.SocialRules?.NonAggressionDays is { } days && (days is < 1 or > 120 || world.Time?.DiscreteEvents is null))
            throw new InvalidDataException($"{ConfigurationPath}: invalid agreement duration or clock.");
        var accepted = new HashSet<string>(StringComparer.Ordinal);
        ILookup<string, WorldEvent>? signatures = null;
        foreach (var offer in world.SocialOffers)
        {
            if (offer.Kind != SocialOfferKind.NonAggression)
            {
                if (offer.NonAggression is not null) throw new InvalidDataException("Unexpected non-aggression terms.");
                continue;
            }
            if (world.SocialRules?.NonAggressionDays is null || offer.NonAggression is not { } terms ||
                terms.ProposerOrganizationId == terms.RecipientOrganizationId ||
                !world.Organizations.Any(item => item.Id == terms.ProposerOrganizationId) ||
                !world.Organizations.Any(item => item.Id == terms.RecipientOrganizationId) ||
                terms.DurationSeconds != Duration(world) || !processed.Contains(offer.Id))
                throw new InvalidDataException("Invalid non-aggression proposal.");
            if (offer.Status == SocialOfferStatus.Accepted)
            {
                if (terms.AcceptanceId is not { } id || !accepted.Add(id) || !processed.Contains(id) || terms.SignedAt is not long start ||
                    terms.EndsAt is not long end || start < 0 || start > world.Time!.DiscreteEvents!.WorldTime ||
                    (offer.ExpiresAtSeconds is long offerEnd ? start >= offerEnd : start / DiscreteTime.SecondsPerStep(world) >= offer.ExpiresTick) ||
                    end <= start || end - start != terms.DurationSeconds)
                    throw new InvalidDataException("Invalid non-aggression signatures or agreement dates.");
                signatures ??= world.Events.Where(item => item.Kind == "NonAggressionSigned").ToLookup(item => item.ActionId, StringComparer.Ordinal);
                if (signatures[id].Count() != 1 || !signatures[id].Any(item => item.Detail == offer.Id &&
                    item.Tick == start / DiscreteTime.SecondsPerStep(world)))
                    throw new InvalidDataException("Non-aggression agreement lacks its resolved signature event.");
            }
            else if (terms.AcceptanceId is not null || terms.SignedAt is not null || terms.EndsAt is not null)
                throw new InvalidDataException("Unsigned non-aggression proposal carries an accepted term.");
        }
    }
}
