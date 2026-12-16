namespace Cultivation.Domain;

public sealed record PopulationInvestmentRules(int GroupsPerAttempt,Dictionary<string,long> ResourcesPerGroup,
    decimal SuccessProbability,int PopulationPerSuccess,int ActionPoints);
public sealed record PopulationInvestmentReceipt(string Id,string SettlementId,string OwnerId,long Tick,long Sequence,
    int PopulationBefore,int Capacity,bool Success,int AddedPopulation,ulong RandomBefore,ulong RandomAfter,long Influence);
public sealed record OrganizationLaborRules(long RecruitmentCost,long DailySalary,int DormitoryBaseCapacity,
    int DormitoryCapacityPerLevel,int BaseMemberCapacity,int SeniorDormitoryCapacityPerLevel,int ActionPoints)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RecruitFromDemographics { get; init; }
}
public sealed record RecruitStockRange(int Minimum,int Maximum);
public sealed record MemberRecruitmentOptions(string MemberTemplateId,string MemberName,long MemberCost,
    int MoneyMinimum,int MoneyMaximum,Dictionary<string,RecruitStockRange> Supplies);
public sealed record MemberRecruitmentRules(MemberRecruitmentOptions Options,CharacterState Template);
public sealed record DemoVillageRecruitmentRules(int DaysPerWindow, int IdleWorkersPerSlot, int MaximumSlots,
    int BaseConsentPercent, int ActionPoints, long MemberCost,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoVillageRecruitmentPlanning? NpcPlanning = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoVillageCandidateAssessmentRules? Assessment = null)
{
    public const string ConfigurationPath = "organizations/playable-demo-village-recruitment.json";

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllocateByInfluence { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int ExtraSlotsPerSettlementLevel { get; init; }

    public void Validate()
    {
        if (DaysPerWindow is < 1 or > 120 || IdleWorkersPerSlot is < 1 or > 1000 || MaximumSlots is < 1 or > 100 ||
            BaseConsentPercent is < 1 or > 99 || ActionPoints is < 1 or > 30 || MemberCost <= 0 ||
            ExtraSlotsPerSettlementLevel is < 0 or > 10 ||
            NpcPlanning is { } plan && (plan.TargetMembers is < 1 or > 100 || plan.TreasuryReserve < 0))
            throw new InvalidDataException($"{ConfigurationPath}: invalid recruitment window, capacity, willingness or action points");
        if (Assessment is { } assessment && (assessment.AgeBandYears is < 2 or > 50 ||
            assessment.ExactPerception is < 1 or > 1000 || assessment.ExactMedicineLevel is < 1 or > 100))
            throw new InvalidDataException($"{ConfigurationPath}: invalid candidate assessment settings");
    }
}

public sealed record DemoVillageRecruitmentPlanning(int TargetMembers, long TreasuryReserve,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool VisitKnownSettlements = false);
public sealed record DemoVillageCandidateAssessmentRules(int AgeBandYears, int ExactPerception, int ExactMedicineLevel);
public sealed record RecruitmentInfluence(string? OrganizationId, long Points);

public sealed record DemoVillageRecruitmentAttempt(string Id, string SettlementId, string OrganizationId, string RecruiterId,
    long Tick, long Sequence, long Window, int Slot, int SlotsAtOpening, int IdleWorkersAtOpening, int Age,
    int Reputation, int ConsentPercent, int Roll,
    int PopulationBefore, bool AfterDailySettlement)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Accepted => Roll < ConsentPercent;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RecruitmentInfluence[]? OpeningInfluence { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? OpeningSettlementLevel { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ClanPersonId { get; init; }
}

public sealed class DemoVillageRecruitmentState
{
    public required DemoVillageRecruitmentRules Rules { get; init; }
    public List<DemoVillageRecruitmentAttempt> Attempts { get; init; } = [];
}

public sealed record LaborAutonomyRules(int TargetLaborers,int TargetMembers,int SalaryReserveDays,int DormitoryTargetLevel);
public sealed record OrganizationLaborState(string OrganizationId,string PayrollAccountId,int Count);
public sealed record LaborRecruitmentReceipt(string Id,string OrganizationId,string SettlementId,long Tick,int CountBefore)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LaborSettlementSource? Source { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? AttachedVillageId { get; init; }
}
public sealed record LaborSettlementSource(int Age, int PopulationBefore, long Sequence, long HouseholdMoney,
    bool AfterDailySettlement, bool AfterPayroll);
public sealed record LaborPayrollReceipt(string Id,string OrganizationId,long Tick,int Count,long Required,bool Paid);
public sealed record MemberRecruitmentReceipt(string Id,string OrganizationId,string SettlementId,string MemberId,long Tick,
    ulong RandomBefore,ulong RandomAfter,Dictionary<string,long> Stock);

public static class OrganizationCapacity
{
    public static long LaborLimit(WorldState world, string organization)
    {
        long dormitories = DormitoryLimit(world, organization);
        var state = world.HexMap?.DemoAttachedVillages;
        if (world.OrganizationLaborRules?.RecruitFromDemographics != true || state is not { Rules.HouseHiredWorkers: true })
            return dormitories;
        return dormitories + state.Villages.Where(village => village.ParentOrganizationId == organization)
            .Sum(village => (long)Math.Max(0, state.Rules.PopulationCapacity - village.NamedResidents(world)));
    }

    public static long DormitoryLimit(WorldState w,string organization)=>w.OrganizationLaborRules is not { } r?0:
        w.Settlements.SelectMany(s=>s.Buildings).Where(b=>b.OwnerOrganizationId==organization&&b.Kind==SettlementBuildingKind.Dormitory)
            .Sum(b=>(long)r.DormitoryBaseCapacity+(long)ExtraLevels(w,b)*r.DormitoryCapacityPerLevel);
    public static long MemberLimit(WorldState w,string organization)=>w.OrganizationLaborRules is not { } r || w.SettlementOperationRules is null?long.MaxValue:
        r.BaseMemberCapacity+w.Settlements.SelectMany(s=>s.Buildings).Where(b=>b.OwnerOrganizationId==organization&&b.Kind==SettlementBuildingKind.SeniorDormitory)
            .Sum(b=>(long)(b.Level??w.SettlementOperationRules.InitialBuildingLevel)*r.SeniorDormitoryCapacityPerLevel);
    private static int ExtraLevels(WorldState world, SettlementBuilding dormitory) => world.SettlementOperationRules is { } rules
        ? (dormitory.Level ?? rules.InitialBuildingLevel) - rules.InitialBuildingLevel : 0;
    public static int LaborCount(WorldState w,string organization)=>w.OrganizationLabor.FirstOrDefault(l=>l.OrganizationId==organization)?.Count??0;
    public static long Assigned(WorldState w,string organization)=>w.Settlements.SelectMany(s=>s.Buildings).Where(b=>b.OwnerOrganizationId==organization).Sum(b=>(long)b.LaborCount);
}
