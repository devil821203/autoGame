using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class OrganizationMemberTreatmentActions
{
    internal static ActionIntent? ChooseVoluntaryExit(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (source != DecisionSource.Npc || actor is not
            { Health: > 0, Hostile: false, Position: OrganizationPosition.Member, Aspiration: Aspiration.Wealth,
                OrganizationId: { } organization, MemberExperience: { } experience } ||
            world.SocialRules?.MemberTreatment?.VoluntaryExit is not { } limits ||
            experience.OrganizationId != organization ||
            (world.DemoCreeds?.Recognition(world, actor)?.EffectiveLoyalty ?? experience.Loyalty) > limits.MaximumLoyalty ||
            experience.Satisfaction > limits.MaximumSatisfaction ||
            Inventory.Balance(world, actor.Id, "spirit-stone") < actor.DesiredStones ||
            Inventory.Balance(world, actor.Id, "contribution") > 0 ||
            world.SectWorkAssignments.Any(work => work.ActorId == actor.Id) ||
            world.Missions.Any(mission => mission.OrganizationId == organization && mission.MembersOnly &&
                mission.Status == MissionStatus.Active && mission.Participants.Contains(actor.Id)) ||
            world.Time?.MarketOrders?.Settings.Rules.Venues.Any(venue => MarketOrders.IsAtVenue(world, actor, venue)) != true)
            return null;
        var order = new ActionIntent($"voluntary-exit:{actor.Id}:{world.NextSequence}", actor.Id, organization, "organization",
            1, 0, source, ActionKind.LeaveOrganization, "對待遇與組織忠誠均偏低，已有資金可在當地獨立營生");
        return ActionValidator.Validate(world, order) is null ? order : null;
    }

    internal static void Record(WorldState world, string memberId, string organization, string sourceId,
        OrganizationMemberTreatment treatment)
    {
        if (world.SocialRules?.MemberTreatment is not { } rules) return;
        int index = world.Characters.FindIndex(actor => actor.Id == memberId);
        var member = world.Characters[index];
        if (member.OrganizationId != organization || member.Position is not (OrganizationPosition.Member or OrganizationPosition.Elder))
            return;
        var previous = member.MemberExperience;
        if (previous?.SourceId == sourceId) return;
        int satisfaction = previous?.OrganizationId == organization ? previous.Satisfaction : rules.StartingSatisfaction;
        int loyalty = previous?.OrganizationId == organization ? previous.Loyalty : rules.StartingLoyalty;
        var next = rules.Apply(treatment, satisfaction, loyalty);
        world.Characters[index] = member with
        {
            MemberExperience = new(organization, next.Satisfaction, next.Loyalty, satisfaction, loyalty,
                sourceId, world.Clock.Tick, treatment)
        };
    }

    internal static void Validate(WorldState world, Func<ILookup<string, LedgerEntry>> ledgerByAction)
    {
        var rules = world.SocialRules?.MemberTreatment;
        if (rules is not null && new[]
            {
                rules.StartingSatisfaction, rules.StartingLoyalty, rules.PaidSalarySatisfaction, rules.MissedSalarySatisfaction,
                rules.MissedSalaryLoyalty, rules.BenefitSatisfaction, rules.BenefitLoyalty
            }.Any(value => value is < 0 or > 100))
            throw new InvalidDataException($"{OrganizationMemberTreatmentRules.ConfigurationPath}: values must be within 0–100");
        if (rules?.VoluntaryExit is { } exit && (exit.MaximumLoyalty is < 0 or > 100 ||
            exit.MaximumSatisfaction is < 0 or > 100))
            throw new InvalidDataException($"{OrganizationMemberTreatmentRules.ConfigurationPath}: invalid voluntary exit threshold.");

        var experiencedMembers = world.Characters.Where(member => member.MemberExperience is not null).ToArray();
        if (experiencedMembers.Length == 0) return;
        if (rules is null) throw new InvalidDataException("Organization member treatment rules missing.");
        var missedIds = experiencedMembers.Select(member => member.MemberExperience)
            .Where(experience => experience?.Treatment == OrganizationMemberTreatment.MissedSalary)
            .Select(experience => experience!.SourceId).ToHashSet(StringComparer.Ordinal);
        var missed = new Dictionary<string, WorldEvent>(StringComparer.Ordinal);
        for (int index = world.Events.Count - 1; index >= 0 && missedIds.Count > 0; index--)
        {
            var item = world.Events[index];
            if (item.Kind == "MemberSalaryMissed" && missedIds.Remove(item.ActionId))
                missed.Add(item.ActionId, item);
        }

        foreach (var member in experiencedMembers)
        {
            var experience = member.MemberExperience!;
            if (member.OrganizationId != experience.OrganizationId ||
                member.Position is not (OrganizationPosition.Member or OrganizationPosition.Elder or OrganizationPosition.Leader) ||
                experience.Tick < 0 || experience.Tick > world.Clock.Tick || string.IsNullOrWhiteSpace(experience.SourceId) ||
                experience.PriorSatisfaction is < 0 or > 100 || experience.PriorLoyalty is < 0 or > 100 ||
                !Enum.IsDefined(experience.Treatment) ||
                (experience.Satisfaction, experience.Loyalty) !=
                    rules.Apply(experience.Treatment, experience.PriorSatisfaction, experience.PriorLoyalty) ||
                !HasSource(member, experience))
                throw new InvalidDataException("Invalid organization member treatment or source.");
        }

        bool HasSource(CharacterState member, OrganizationMemberExperience experience)
        {
            if (experience.Treatment == OrganizationMemberTreatment.MissedSalary)
            {
                return experience.SourceId == $"payroll:{experience.OrganizationId}:{experience.Tick}:{member.Id}" &&
                    missed.TryGetValue(experience.SourceId, out var payment) &&
                    payment.Tick == experience.Tick && payment.Detail == member.Id;
            }
            return ledgerByAction()[experience.SourceId].Any(row => row.From == experience.OrganizationId &&
                row.To == member.Id && row.Tick == experience.Tick && row.Quantity > 0 &&
                (experience.Treatment == OrganizationMemberTreatment.PaidSalary ? row.Reason == "SectSalary" :
                    row.Reason is "OrganizationReward" or "OrganizationWelfare"));
        }
    }
}
