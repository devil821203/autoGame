using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class NonAggressionPacts
{
    public const string ConfigurationPath = "organizations/playable-demo-nonaggression-days.json";

    internal static ActionIntent? Choose(WorldState world, CharacterState actor, DecisionSource source,
        IEnumerable<CharacterState> nearby, IEnumerable<SocialOffer> received, Func<string, RelationshipState?> relationship)
    {
        if (world.SocialRules is not { AutonomousNonAggression: true, NonAggressionDays: not null } ||
            source == DecisionSource.Player && (!world.PlayerAutoSchedule ||
                actor.AutonomousPriorities?.Any(priority => priority.Category == AutonomousActionCategory.Social && priority.Enabled) != true) ||
            world.Time?.DiscreteEvents is not { } time ||
            actor.Position != OrganizationPosition.Leader || actor.OrganizationId is not { } organization ||
            actor.HexPosition is null || actor.Hostile || actor.Health <= 0 || actor.SocialCooldownUntil > world.Clock.Tick)
            return null;

        var neighbors = nearby.Where(other => other.OrganizationId is not null && other.OrganizationId != organization &&
            other.Position == OrganizationPosition.Leader && other.HexPosition == actor.HexPosition && other.Health > 0 && !other.Hostile)
            .OrderBy(other => other.Id, StringComparer.Ordinal).ToArray();
        if (neighbors.Length == 0) return null;

        bool Willing(CharacterState other) => relationship(other.Id) is { Trust: > 0 } contact &&
            contact.Trust > contact.Grudge && actor.Health >= (world.CombatRules?.MinimumEngageHealth ?? 1);
        foreach (var offer in received.Where(offer => offer.Kind == SocialOfferKind.NonAggression &&
                         (offer.ExpiresAtSeconds is long end ? end > time.WorldTime : offer.ExpiresTick > world.Clock.Tick))
                     .OrderBy(offer => offer.ExpiresTick).ThenBy(offer => offer.Id, StringComparer.Ordinal))
        {
            var proposer = neighbors.FirstOrDefault(other => other.Id == offer.FromId);
            if (proposer is null || ValidateSigners(world, proposer, actor, offer.NonAggression) is not null) continue;
            bool willing = Willing(proposer);
            return Intent(proposer, willing ? ActionKind.AcceptSocialOffer : ActionKind.DeclineSocialOffer,
                willing ? "信任高於仇恨，同意現地簽署互不侵犯協議" : "目前的信任或身體狀態不足，拒絕簽署互不侵犯協議", offer.Id);
        }

        foreach (var other in neighbors)
            if (Willing(other) && ValidateSigners(world, actor, other) is null &&
                !world.SocialOffers.Any(offer => offer.Kind == SocialOfferKind.NonAggression &&
                    (offer.FromId == actor.Id && offer.ToId == other.Id || offer.FromId == other.Id && offer.ToId == actor.Id) &&
                    (offer.Status == SocialOfferStatus.Pending || offer.ExpiresTick > world.Clock.Tick)))
                return Intent(other, ActionKind.InviteNonAggression, "與有信任基礎的現地組織協商互不侵犯");
        return null;

        ActionIntent Intent(CharacterState other, ActionKind kind, string reason, string? offerId = null) =>
            new($"pact:{actor.Id}:{world.Clock.Tick}", actor.Id, other.Id, "social", 1, 0, source, kind,
                SocialOfferId: offerId, DecisionDetail: reason);
    }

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
            !IsLeader(world, proposer, first) || !IsLeader(world, recipient, second) ||
            proposer.HexPosition is null || proposer.HexPosition != recipient.HexPosition ||
            world.HexMap?.Journeys.Any(journey => journey.ActorId == proposer.Id || journey.ActorId == recipient.Id) == true ||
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
        if (world.SocialRules is { AutonomousNonAggression: true, NonAggressionDays: null } ||
            world.SocialRules?.NonAggressionDays is { } days && (days is < 1 or > 120 || world.Time?.DiscreteEvents is null))
            throw new InvalidDataException($"{ConfigurationPath}: invalid agreement duration or clock.");
        var accepted = new HashSet<string>(StringComparer.Ordinal);
        var termsByPair = new Dictionary<(string First, string Second), List<(long Start, long End)>>();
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
                var pair = string.CompareOrdinal(terms.ProposerOrganizationId, terms.RecipientOrganizationId) < 0
                    ? (terms.ProposerOrganizationId, terms.RecipientOrganizationId)
                    : (terms.RecipientOrganizationId, terms.ProposerOrganizationId);
                if (!termsByPair.TryGetValue(pair, out var periods)) termsByPair.Add(pair, periods = []);
                periods.Add((start, end));
            }
            else if (terms.AcceptanceId is not null || terms.SignedAt is not null || terms.EndsAt is not null)
                throw new InvalidDataException("Unsigned non-aggression proposal carries an accepted term.");
        }
        foreach (var periods in termsByPair.Values)
        {
            long previousEnd = 0;
            foreach (var period in periods.OrderBy(period => period.Start))
            {
                if (period.Start < previousEnd) throw new InvalidDataException("Non-aggression agreement terms overlap.");
                previousEnd = period.End;
            }
        }
    }
}
