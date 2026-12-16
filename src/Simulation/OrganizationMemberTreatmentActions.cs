using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class OrganizationMemberTreatmentActions
{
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

        foreach (var member in world.Characters)
        {
            if (member.MemberExperience is not { } experience) continue;
            if (rules is null || member.OrganizationId != experience.OrganizationId ||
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
                    world.Events.FindLast(row => row.ActionId == experience.SourceId && row.Tick == experience.Tick &&
                        row.Kind == "MemberSalaryMissed" && row.Detail == member.Id) is not null;
            }
            return ledgerByAction()[experience.SourceId].Any(row => row.From == experience.OrganizationId &&
                row.To == member.Id && row.Tick == experience.Tick && row.Quantity > 0 &&
                (experience.Treatment == OrganizationMemberTreatment.PaidSalary ? row.Reason == "SectSalary" :
                    row.Reason is "OrganizationReward" or "OrganizationWelfare"));
        }
    }
}
