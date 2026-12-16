using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class OrganizationLaborActions
{
    private const int MinimumPayrollDays = 10;
    internal const string RecruitSource="$recruitment";
    internal const string HouseholdTransfer = "LaborHouseholdMigration";
    public static bool Handles(ActionKind k)=>k is ActionKind.RecruitOrganizationLabor or ActionKind.RecruitOrganizationMember or ActionKind.SetOrganizationLabor;
    internal static void EnableFresh(WorldState w,GameConfiguration config, bool finitePopulation = false)
    {
        w.OrganizationLaborRules=config.Read<OrganizationLaborRules>("organizations/labor.json");
        if (finitePopulation) w.OrganizationLaborRules = w.OrganizationLaborRules with { RecruitFromDemographics = true };
        EnableMembers(w,config);
    }
    internal static void EnableMembers(WorldState w,GameConfiguration config)
    {
        var o=config.Read<MemberRecruitmentOptions>("organizations/recruitment.json");
        var template=config.Read<List<CharacterState>>("characters/autonomous.json").SingleOrDefault(c=>c.Id==o.MemberTemplateId)
            ??throw new InvalidDataException("organizations/recruitment.json: unknown MemberTemplateId");
        w.MemberRecruitmentRules=new(o,template);
    }
    public static string? Validate(WorldState w,ActionIntent i)
    {
        if (i.Kind == ActionKind.RecruitOrganizationMember && w.DemoVillageRecruitment is not null)
            return DemoVillageRecruitment.ValidateOrder(w, i);
        if(w.OrganizationLaborRules is not { } r||w.MemberRecruitmentRules is null||i.DurationTicks!=0||i.MissionId is not null||
            i.OrganizationId is null||!w.Organizations.Any(o=>o.Id==i.OrganizationId&&o.LeaderId==i.ActorId))return "Organization labor unavailable or leader permission required";
        var s=w.Settlements.SingleOrDefault(s=>s.Id==i.TargetId);var actor=w.Characters.Single(c=>c.Id==i.ActorId);
        if(s is null||!SceneSites.IsAt(w.HexMap!,actor,w.HexMap!.Sites.Single(t=>t.Id==s.SiteId).Anchor))return "Must arrive at settlement";
        if(!w.OrganizationSites.Any(t=>t.SettlementId==s.Id&&t.OrganizationId==i.OrganizationId))return "Organization site required";
        if(i.Kind==ActionKind.SetOrganizationLabor)
        {
            var b=s.Buildings.SingleOrDefault(b=>b.Id==i.ResourceId&&b.OwnerOrganizationId==i.OrganizationId&&w.SettlementRules!.Outputs.ContainsKey(b.Kind));
            if(b is null||i.Quantity<0||i.Quantity>int.MaxValue||i.Quantity+b.EmployeeCount>b.EmployeeLimit)return "Invalid organization labor assignment";
            if (r.RecruitFromDemographics && i.Quantity > b.LaborCount &&
                (b.OreRemaining == 0 || !SettlementMaintenance.IsUsable(w, b))) return "設施目前無法安排新增工作";
            return OrganizationCapacity.Assigned(w,i.OrganizationId)-b.LaborCount+i.Quantity>OrganizationCapacity.LaborCount(w,i.OrganizationId)?"Not enough unassigned organization labor":null;
        }
        if(i.Quantity!=1||i.ResourceId!="recruit")return "Recruit one person per order";
        if (i.Kind == ActionKind.RecruitOrganizationLabor && !HasDormitorySpace(w, i.OrganizationId) &&
            (!r.RecruitFromDemographics || DemoAttachedVillages.AvailableWorkerResidence(w, i.OrganizationId,
                w.HexMap!.Sites.Single(site => site.Id == s.SiteId).Anchor) is null))
            return "雜役宿舍及可入住的附屬村落床位已滿或尚未建成";
        if (i.Kind == ActionKind.RecruitOrganizationLabor && r.RecruitFromDemographics &&
            (w.SettlementDailyEconomy?.Ages is null || !SettlementDemographics.HasIdleWorker(s)))
            return "聚落沒有可受僱的閒置成年居民";
        if(i.Kind==ActionKind.RecruitOrganizationMember&&w.Characters.Count(c=>c.OrganizationId==i.OrganizationId)>=OrganizationCapacity.MemberLimit(w,i.OrganizationId))return "Organization member capacity reached";
        if(i.Kind==ActionKind.RecruitOrganizationMember&&w.OrganizationPolicies.Any(p=>p.OrganizationId==i.OrganizationId&&w.Characters.Count(c=>c.OrganizationId==i.OrganizationId)>=p.MaximumMembers))return "Organization policy member capacity reached";
        long cost=i.Kind==ActionKind.RecruitOrganizationLabor?r.RecruitmentCost:w.MemberRecruitmentRules.Options.MemberCost;
        long treasury = Inventory.Balance(w, i.OrganizationId, "spirit-stone");
        if (treasury < cost) return "Insufficient organization recruitment money";
        int salaryReserveDays = Math.Max(MinimumPayrollDays, w.LaborAutonomy?.SalaryReserveDays ?? 0);
        if ((w.LaborAutonomy is not null || r.RecruitFromDemographics) && i.Kind == ActionKind.RecruitOrganizationLabor &&
            !CanFundPayroll(treasury, cost, OrganizationCapacity.LaborCount(w, i.OrganizationId) + 1L,
                r.DailySalary, salaryReserveDays))
            return $"招募後須保留所有受僱勞工至少 {salaryReserveDays} 日的薪資";
        return null;
    }

    internal static bool CanFundPayroll(long treasury, long hiringCost, long hiredWorkers, long dailySalary, int days) =>
        (Int128)treasury >= hiringCost + (Int128)hiredWorkers * dailySalary * Math.Max(MinimumPayrollDays, days);

    private static bool HasDormitorySpace(WorldState world, string organization) =>
        world.LaborRecruitments.Count(hire => hire.OrganizationId == organization && hire.AttachedVillageId is null) <
        OrganizationCapacity.DormitoryLimit(world, organization);

    internal static void Execute(WorldState w,ActionIntent i)
    {
        string org=i.OrganizationId!;
        bool changed=true;
        if(i.Kind==ActionKind.SetOrganizationLabor)
        {
            var s=w.Settlements.Single(s=>s.Id==i.TargetId);int n=s.Buildings.FindIndex(b=>b.Id==i.ResourceId);
            changed=s.Buildings[n].LaborCount!=i.Quantity;
            s.Buildings[n]=s.Buildings[n] with{LaborCount=checked((int)i.Quantity)};
        }
        else if(i.Kind==ActionKind.RecruitOrganizationLabor)
        {
            int n=w.OrganizationLabor.FindIndex(l=>l.OrganizationId==org);
            if(n<0)
            {
                string account="labor-payroll:"+org;
                w.Organizations.Add(new(account,w.Organizations.Single(o=>o.Id==org).Name+"雜役薪資帳"));
                w.OrganizationLabor.Add(new(org,account,0));n=w.OrganizationLabor.Count-1;
            }
            var labor=w.OrganizationLabor[n];
            LaborSettlementSource? source = null;
            DemoAttachedVillage? residence = null;
            if (w.OrganizationLaborRules!.RecruitFromDemographics)
            {
                var settlement = w.Settlements.Single(item => item.Id == i.TargetId);
                if (!HasDormitorySpace(w, org))
                {
                    var origin = w.HexMap!.Sites.Single(site => site.Id == settlement.SiteId).Anchor;
                    residence = DemoAttachedVillages.AvailableWorkerResidence(w, org, origin)
                        ?? throw new InvalidOperationException("Approved attached village housing is no longer available.");
                }
                var ages = w.SettlementDailyEconomy!.Ages!;
                int age = settlement.ResidentsByAge!.Keys.First(year => SettlementDemographics.IsWorkingAge(ages, year));
                long cash = Inventory.Balance(w, settlement.ResidentsAccountId, "spirit-stone") / settlement.Population;
                source = new(age, settlement.Population, w.NextSequence, cash,
                    w.SettlementPopulationGrowth.Any(row => row.SettlementId == settlement.Id && row.Tick == w.Clock.Tick),
                    w.LaborPayroll.Any(row => row.OrganizationId == org && row.Tick == w.Clock.Tick));
                SettlementDemographics.RemoveIdleWorker(settlement, ages, age);
                if (cash > 0)
                    w.Ledger.Add(new(w.NextSequence++, w.Clock.Tick, i.Id, settlement.ResidentsAccountId, labor.PayrollAccountId,
                        "spirit-stone", cash, HouseholdTransfer));
                EventDecisions.SettlementPlanningChanged(w, settlement);
            }
            w.Ledger.Add(new(w.NextSequence++,w.Clock.Tick,i.Id,org,"consumed","spirit-stone",w.OrganizationLaborRules!.RecruitmentCost,"LaborRecruitmentFee"));
            w.LaborRecruitments.Add(new(i.Id,org,i.TargetId,w.Clock.Tick,labor.Count)
            {
                Source = source, AttachedVillageId = residence?.BuildingId
            });
            w.OrganizationLabor[n]=labor with{Count=checked(labor.Count+1)};
            if (residence is not null)
                ActionExecutor.Emit(w, i.Id, DemoAttachedVillages.HiredResidenceEvent, residence.BuildingId);
        }
        else
        {
            var rules=w.MemberRecruitmentRules!;var s=w.Settlements.Single(s=>s.Id==i.TargetId);var anchor=w.HexMap!.Sites.Single(t=>t.Id==s.SiteId).Anchor;
            var recruiter=w.Characters.Single(c=>c.Id==i.ActorId);
            var attempt = w.DemoVillageRecruitment is null ? null : DemoVillageRecruitment.Attempt(w, s, i, recruiter);
            if (attempt is { Accepted: false }) return;
            string region=RegionGeometry.At(w.HexMap!,anchor)?.Id ?? recruiter.RegionId;
            string location=w.HexMap!.Regional is null ? anchor.ToString() : RegionGeometry.LocalPlace(w.HexMap,anchor);
            string id="recruited:"+i.Id;var t=rules.Template;
            string? surname = attempt?.ClanPersonId is { } residentId
                ? w.ClanPeople!.Single(person => person.Id == residentId).Surname : null;
            var character=t with{Id=id,Name=surname+rules.Options.MemberName+" "+(w.MemberRecruitments.Count+1),OrganizationId=org,Position=OrganizationPosition.Member,
                RegionId=region,DemoLocationId=location,HexPosition=anchor,TestProfession=TestProfession.None,
                Stamina=w.StaminaRules is { } stamina?new(stamina.Maximum):null,Mindset=w.MindsetRules?.Initial,
                LifeSkills=w.LifeSkillRules is null?null:new(),MortalCultivation=w.MortalActionRules is { } mortal?
                    new(){BaseAttributes=Enum.GetValues<MortalAttribute>().ToDictionary(a=>a,_=>mortal.InitialAttributeValue)}:null};
            if (attempt is not null && character.MortalCultivation is { } cultivation && w.Time?.DemoLifeRules is { } life)
            {
                long birthYear = CalendarCalculator.Year(w.Clock.Tick, w.Time.Rules) - attempt.Age;
                int lifespan = Math.Min(life.MortalMaximumYears,
                    Math.Max(attempt.Age + 1, (life.MortalMinimumYears + life.MortalMaximumYears) / 2));
                character = character with { MortalCultivation = cultivation with { DemoLife = new(birthYear, lifespan, 0, lifespan) } };
            }
            character = DemoNpcAppearance.WithAppearance(w, character, DemoNpcAppearance.Select(w, id));
            w.Characters.Add(character);
            if (attempt?.ClanPersonId is { } personId) DemoClanLineage.MaterializeResident(w, personId, id);
            ulong before=w.RandomState;var stock=InitialStock(rules.Options,before,out ulong after);w.RandomState=after;
            if (attempt is not null)
                stock = stock.ToDictionary(row => row.Key, row => Math.Min(row.Value,
                    checked((long)(Inventory.Balance(w, s.ResidentsAccountId, row.Key) / attempt.PopulationBefore))),
                    StringComparer.Ordinal);
            w.Ledger.Add(new(w.NextSequence++,w.Clock.Tick,i.Id,org,id,"spirit-stone",rules.Options.MemberCost,"MemberRecruitmentFee"));
            foreach(var(item,quantity)in stock.Where(p=>p.Value>0))
                w.Ledger.Add(new(w.NextSequence++,w.Clock.Tick,i.Id,attempt is null ? RecruitSource : s.ResidentsAccountId,
                    id,item,quantity,attempt is null ? "RecruitInitialStock" : "RecruitHouseholdStock"));
            w.MemberRecruitments.Add(new(i.Id,org,s.Id,id,w.Clock.Tick,before,after,stock));
            TimeActions.Refresh(w);
            // The new actor did not exist when R3 seeded its startup requests.
            // Queue only after its inventory, recruitment receipt and AP state exist.
            EventDecisions.Request(w,id,DecisionTrigger.Startup);
        }
        ActionExecutor.Emit(w,i.Id,"OrganizationLaborChanged",$"{org}:{i.Kind}:{i.ResourceId}:{i.Quantity}");
        if(changed)EventDecisions.OrganizationChanged(w,org);
    }
    internal static Dictionary<string,long> InitialStock(MemberRecruitmentOptions o,ulong before,out ulong after)
    {
        var random=new SeededRandom(before);
        long Draw(int min,int max)
        {
            ulong width=(ulong)((long)max-min+1),limit=((ulong)uint.MaxValue+1)/width*width;uint roll;
            do{roll=random.NextUInt32();}while(roll>=limit);
            return min+(long)(roll%width);
        }
        var stock=new Dictionary<string,long>{{"spirit-stone",Draw(o.MoneyMinimum,o.MoneyMaximum)}};
        foreach(var(item,range)in o.Supplies.OrderBy(p=>p.Key,StringComparer.Ordinal))stock.Add(item,Draw(range.Minimum,range.Maximum));
        after=random.State;return stock;
    }
    internal static void PayDaily(WorldState w)
    {
        if(w.OrganizationLaborRules is not { } r||w.Time is null||w.Clock.Tick==0||w.Clock.Tick%w.Time.Rules.TicksPerDay!=0)return;
        foreach(var labor in w.OrganizationLabor.OrderBy(l=>l.OrganizationId,StringComparer.Ordinal))
        {
            if(w.LaborPayroll.Any(p=>p.OrganizationId==labor.OrganizationId&&p.Tick==w.Clock.Tick))continue;
            string id=$"labor-payroll:{labor.OrganizationId}:{w.Clock.Tick}";long due=checked(labor.Count*r.DailySalary);
            bool paid=Inventory.Balance(w,labor.OrganizationId,"spirit-stone")>=due;
            if(paid&&due>0)w.Ledger.Add(new(w.NextSequence++,w.Clock.Tick,id,labor.OrganizationId,labor.PayrollAccountId,"spirit-stone",due,"OrganizationLaborWages"));
            w.LaborPayroll.Add(new(id,labor.OrganizationId,w.Clock.Tick,labor.Count,due,paid));
            ActionExecutor.Emit(w,id,paid?"LaborSalaryPaid":"LaborSalaryUnpaid",$"{labor.OrganizationId}:{labor.Count}:{due}");
            // A new unpaid payroll also changes today's usable labor/production state.
            if(due>0)EventDecisions.OrganizationChanged(w,labor.OrganizationId);
        }
    }
    internal static bool PaidToday(WorldState w,string organization)=>w.LaborPayroll.Any(p=>p.OrganizationId==organization&&p.Tick==w.Clock.Tick&&p.Paid);
}
