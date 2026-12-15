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
}

public sealed record DemoRelationshipRules(int FamiliarityPerInteraction, int RespectForMentor)
{
    public const string ConfigurationPath = "organizations/playable-demo-relationships.json";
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

public enum RelationshipInteractionKind { Cooperation, Apprenticeship, Recruitment, Succession, Assistance, Lesson, Trade, Mission, Reward, Expulsion, Attack, NonAggression }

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
}

public sealed record NonAggressionTerms(string ProposerOrganizationId, string RecipientOrganizationId,
    long DurationSeconds, string? AcceptanceId = null, long? SignedAt = null, long? EndsAt = null);

