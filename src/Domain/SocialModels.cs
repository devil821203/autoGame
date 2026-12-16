namespace Cultivation.Domain;

public sealed record SocialRules(long OfferLifetimeTicks = 30, long CooldownTicks = 5, long LessonPrice = 10,
    long LessonExperience = 2, int AffinityGain = 5, int TrustGain = 5, int MaximumMembers = 30, int SuccessionHealthThreshold = 50,
    int MissionReputationPerItem = 1, int LessonDiscountTrustThreshold = 50, int LessonTrustDiscountPercent = 20,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string[]? MemberWelfareItems = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoRelationshipRules? RelationshipDetails { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? NonAggressionDays { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutonomousNonAggression { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public OrganizationMemberTreatmentRules? MemberTreatment { get; init; }
}

public enum OrganizationMemberTreatment { PaidSalary, MissedSalary, Benefit }

public sealed record OrganizationMemberTreatmentRules(int StartingSatisfaction, int StartingLoyalty,
    int PaidSalarySatisfaction, int MissedSalarySatisfaction, int MissedSalaryLoyalty, int BenefitSatisfaction, int BenefitLoyalty)
{
    public const string ConfigurationPath = "organizations/playable-demo-member-treatment.json";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public OrganizationVoluntaryExitRules? VoluntaryExit { get; init; }

    public (int Satisfaction, int Loyalty) Apply(OrganizationMemberTreatment treatment, int satisfaction, int loyalty)
    {
        var change = treatment switch
        {
            OrganizationMemberTreatment.PaidSalary => (PaidSalarySatisfaction, 0),
            OrganizationMemberTreatment.MissedSalary => (-MissedSalarySatisfaction, -MissedSalaryLoyalty),
            OrganizationMemberTreatment.Benefit => (BenefitSatisfaction, BenefitLoyalty),
            _ => throw new ArgumentOutOfRangeException(nameof(treatment))
        };
        return (Math.Clamp(satisfaction + change.Item1, 0, 100), Math.Clamp(loyalty + change.Item2, 0, 100));
    }
}

public sealed record OrganizationVoluntaryExitRules(int MaximumLoyalty, int MaximumSatisfaction);
public sealed record OrganizationMemberExperience(string OrganizationId, int Satisfaction, int Loyalty,
    int PriorSatisfaction, int PriorLoyalty, string SourceId, long Tick, OrganizationMemberTreatment Treatment);

public sealed record DemoRelationshipRules(int FamiliarityPerInteraction, int RespectForMentor)
{
    public const string ConfigurationPath = "organizations/playable-demo-relationships.json";

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RelationshipDecayRules? Decay { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool LearnFromPaidServices { get; init; }
}

public sealed record RelationshipDecayRules(int DaysPerInterval, int Affinity, int Trust, int Familiarity, int Awe, int Grudge,
    int MentorshipIntervalMultiplier);

public static class SocialRelationshipValues
{
    public static RelationshipState Effective(WorldState world, RelationshipState recorded, bool? mentorship = null)
    {
        var current = Current(world, recorded, mentorship);
        return world.DemoCreeds is { } catalog && world.ClanPeople is not null
            ? catalog.EffectiveAffinity(world, current,
                world.Characters.FirstOrDefault(actor => actor.Id == recorded.FromId)?.OrganizationId)
            : current;
    }

    public static RelationshipState Current(WorldState world, RelationshipState recorded, bool? mentorship = null)
    {
        if (world.SocialRules?.RelationshipDetails?.Decay is not { } rates || recorded.LastInteraction is not { } last ||
            world.Time?.Rules is not { TicksPerDay: > 0 } time) return recorded;
        long elapsed = world.Clock.Tick - last.Tick;
        long interval = (long)rates.DaysPerInterval * time.TicksPerDay;
        if (elapsed < interval) return recorded;
        bool betweenMentorAndStudent = mentorship ?? world.Characters.Any(actor =>
            actor.Id == recorded.FromId && actor.MentorId == recorded.ToId ||
            actor.Id == recorded.ToId && actor.MentorId == recorded.FromId);
        if (betweenMentorAndStudent) interval *= rates.MentorshipIntervalMultiplier;
        long periods = Math.Min(100, elapsed / interval);
        if (periods == 0) return recorded;
        int TowardZero(int value, int rate) => Math.Sign(value) * Math.Max(0, Math.Abs(value) - (int)periods * rate);
        return recorded with
        {
            Affinity = TowardZero(recorded.Affinity, rates.Affinity),
            Trust = TowardZero(recorded.Trust, rates.Trust),
            Familiarity = TowardZero(recorded.Familiarity, rates.Familiarity),
            Awe = TowardZero(recorded.Awe, rates.Awe),
            Grudge = TowardZero(recorded.Grudge, rates.Grudge)
        };
    }
}

public static class SocialPricing
{
    public static long Lesson(SocialRules rules, int teacherTrust)
    {
        if (teacherTrust < rules.LessonDiscountTrustThreshold) return rules.LessonPrice;
        long discount = rules.LessonPrice / 100 * rules.LessonTrustDiscountPercent +
            rules.LessonPrice % 100 * rules.LessonTrustDiscountPercent / 100;
        return Math.Max(1, rules.LessonPrice - discount);
    }
}
public sealed record RelationshipState(string FromId, string ToId, int Affinity = 0, int Trust = 0, int Grudge = 0, bool Cooperating = false)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int Familiarity { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int Awe { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RelationshipInteraction? LastInteraction { get; init; }
}

public enum RelationshipInteractionKind { Cooperation, Apprenticeship, Recruitment, Succession, Assistance, Lesson, Trade, Mission, Reward, Expulsion, Attack, NonAggression, PaidService }

public sealed record RelationshipInteraction(string ActionId, long Tick,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    RelationshipInteractionKind? Kind = null);
public enum SocialOfferKind { Cooperation, Apprenticeship, Recruitment, Succession, NonAggression }
public enum SocialOfferStatus { Pending, Accepted, Declined, Expired }
public sealed record SocialOffer(string Id, string FromId, string ToId, SocialOfferKind Kind,
    long ExpiresTick, string? OrganizationId = null, SocialOfferStatus Status = SocialOfferStatus.Pending, long? ExpiresAtSeconds = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NonAggressionTerms? NonAggression { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AttachedRecruitmentOffer? AttachedRecruitment { get; init; }
}

public sealed record NonAggressionTerms(string ProposerOrganizationId, string RecipientOrganizationId,
    long DurationSeconds, string? AcceptanceId = null, long? SignedAt = null, long? EndsAt = null);
public sealed record AttachedRecruitmentOffer(string VillageId, long OfferedAtTick, long Window);

