using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class OrganizationLaborIntegrity
{
    internal static void Validate(WorldState w, Func<ILookup<string, LedgerEntry>> loadLedgerByAction, IReadOnlySet<string> processedIntents)
    {
        if(w.OrganizationLaborRules is not { } r)
        {
            if(w.OrganizationLabor.Count+w.LaborRecruitments.Count+w.LaborPayroll.Count>0||
                w.DemoVillageRecruitment is null&&w.MemberRecruitments.Count>0||w.Settlements.SelectMany(s=>s.Buildings).Any(b=>b.LaborCount!=0))
                throw new InvalidDataException("Organization labor data without rules");
            if (w.DemoVillageRecruitment is not null)
            {
                var options = ValidateMemberRules(w);
                DemoVillageRecruitment.ValidateHistory(w);
                if (w.MemberRecruitments.Count > 0)
                    ValidateMembers(w, options, loadLedgerByAction(), processedIntents);
            }
            return;
        }
        var o = ValidateMemberRules(w);
        if(w.SettlementRules is null||w.Time is null||w.SettlementOperationRules is null && !r.RecruitFromDemographics||r.RecruitmentCost<=0||r.DailySalary<=0||
            r.DailySalary>long.MaxValue/int.MaxValue||r.DormitoryBaseCapacity<=0||r.DormitoryCapacityPerLevel<=0||r.BaseMemberCapacity<=0||r.SeniorDormitoryCapacityPerLevel<=0||r.ActionPoints is <1 or >30)
            throw new InvalidDataException("config/organizations/labor.json or recruitment.json: invalid costs, capacity, salary, AP, fixed member template or random stock ranges");
        if (r.RecruitFromDemographics && w.SettlementDailyEconomy is not { Ages: not null, PopulationGrowth: not null })
            throw new InvalidDataException("Demographic labor needs settlement cohorts and population growth.");
        DemoVillageRecruitment.ValidateHistory(w);
        if(w.LaborAutonomy is { } auto&&(w.SettlementOrganizationDemo is null||w.SettlementOperationRules is not { } operation||
            auto.TargetLaborers<0||auto.TargetMembers<1||auto.SalaryReserveDays<1||auto.DormitoryTargetLevel<operation.InitialBuildingLevel))
            throw new InvalidDataException("config/organizations/labor-autonomy.json: invalid target count, salary reserve or dormitory level");
        if(w.OrganizationLabor.Select(l=>l.OrganizationId).Distinct().Count()!=w.OrganizationLabor.Count||
            w.LaborRecruitments.Select(l=>l.Id).Distinct().Count()!=w.LaborRecruitments.Count||w.MemberRecruitments.Select(l=>l.Id).Distinct().Count()!=w.MemberRecruitments.Count||
            w.LaborPayroll.Select(p=>(p.OrganizationId,p.Tick)).Distinct().Count()!=w.LaborPayroll.Count)
            throw new InvalidDataException("Duplicate organization labor state or receipts");
        if (w.OrganizationLabor.Count == 0 && w.LaborRecruitments.Count == 0 && w.LaborPayroll.Count == 0 &&
            w.MemberRecruitments.Count == 0 && !w.Settlements.SelectMany(settlement => settlement.Buildings).Any(building => building.LaborCount != 0) &&
            r.RecruitFromDemographics)
            return;
        var entries = loadLedgerByAction();
        var housingEvents = w.LaborRecruitments.Any(hire => hire.AttachedVillageId is not null) ||
            w.HexMap?.DemoAttachedVillages is { Rules.HouseHiredWorkers: true, Villages.Count: > 0 }
            ? w.Events.Where(item => item.Kind == DemoAttachedVillages.HiredResidenceEvent)
                .ToLookup(item => item.ActionId, StringComparer.Ordinal)
            : null;
        foreach(var labor in w.OrganizationLabor)
        {
            if(!w.Organizations.Any(org=>org.Id==labor.OrganizationId)||labor.Count<0||labor.Count>OrganizationCapacity.LaborLimit(w,labor.OrganizationId)||
                labor.PayrollAccountId!="labor-payroll:"+labor.OrganizationId||!w.Organizations.Any(org=>org.Id==labor.PayrollAccountId))throw new InvalidDataException("Invalid labor capacity or payroll account");
            var hires = w.LaborRecruitments.Where(hire => hire.OrganizationId == labor.OrganizationId).ToArray();
            if (hires.Count(hire => hire.AttachedVillageId is null) > OrganizationCapacity.DormitoryLimit(w, labor.OrganizationId))
                throw new InvalidDataException("The payroll contains hired workers without dormitory accommodation.");
            int count=0;
            foreach(var hire in hires)
            {
                var settlement = w.Settlements.SingleOrDefault(item => item.Id == hire.SettlementId);
                var postings = entries[hire.Id];
                if(hire.CountBefore!=count++||hire.Tick<=0||hire.Tick>w.Clock.Tick||!processedIntents.Contains(hire.Id)||settlement is null||
                    postings.Count() != (hire.Source is { HouseholdMoney: > 0 } ? 2 : 1) ||
                    !postings.Any(e=>e.Tick==hire.Tick&&e.From==labor.OrganizationId&&e.To=="consumed"&&e.ResourceId=="spirit-stone"&&e.Quantity==r.RecruitmentCost&&e.Reason=="LaborRecruitmentFee") ||
                    !ValidSource(w, r, hire, settlement, labor, postings) || !ValidResidence(w, hire, housingEvents))
                    throw new InvalidDataException("Unbacked labor recruitment");
            }
            if(count!=labor.Count||OrganizationCapacity.Assigned(w,labor.OrganizationId)>count)throw new InvalidDataException("Labor headcount or assignment mismatch");
        }
        foreach(var s in w.Settlements)foreach(var b in s.Buildings)
            if(b.LaborCount<0||(long)b.LaborCount+b.EmployeeCount>b.EmployeeLimit||b.LaborCount>0&&
                (!w.SettlementRules.Outputs.ContainsKey(b.Kind)||b.OwnerOrganizationId==s.OrganizationId||b.LaborCount>OrganizationCapacity.LaborCount(w,b.OwnerOrganizationId!)))
                throw new InvalidDataException("Invalid building labor staffing");
        foreach(var p in w.LaborPayroll)
        {
            var labor=w.OrganizationLabor.SingleOrDefault(l=>l.OrganizationId==p.OrganizationId);
            long count=w.LaborRecruitments.Count(h=>h.OrganizationId==p.OrganizationId&&
                (h.Tick<p.Tick||h.Tick==p.Tick&&h.Source?.AfterPayroll!=true));
            if(labor is null||p.Tick<=0||p.Tick>w.Clock.Tick||p.Tick%w.Time.Rules.TicksPerDay!=0||p.Count!=count||p.Required!=checked(count*r.DailySalary)||
                entries[p.Id].Count()!=(p.Paid&&p.Required>0?1:0)||p.Paid&&p.Required>0&&!entries[p.Id].Any(e=>e.Tick==p.Tick&&e.From==p.OrganizationId&&e.To==labor.PayrollAccountId&&e.ResourceId=="spirit-stone"&&e.Quantity==p.Required&&e.Reason=="OrganizationLaborWages"))
                throw new InvalidDataException("Invalid labor daily salary receipt");
        }
        if(w.SettlementDays.Where(d=>d.Laborers>0).GroupBy(d=>(d.OwnerId,d.Tick)).Any(g=>g.Sum(d=>d.Laborers)>
            (w.LaborPayroll.SingleOrDefault(p=>p.OrganizationId==g.Key.OwnerId&&p.Tick==g.Key.Tick&&p.Paid)?.Count??0)))
            throw new InvalidDataException("Labor produced in multiple buildings beyond paid headcount");
        ValidateMembers(w, o, entries, processedIntents);
        var hired=w.LaborRecruitments.Select(r=>r.Id).ToHashSet();var paid=w.LaborPayroll.Select(r=>r.Id).ToHashSet();var joined=w.MemberRecruitments.Select(r=>r.Id).ToHashSet();
        if(w.LaborRecruitments.Any(h=>!w.OrganizationLabor.Any(l=>l.OrganizationId==h.OrganizationId))||
            housingEvents is not null && housingEvents.Any(group => !hired.Contains(group.Key)) || w.Ledger.Any(e=>
            (e.Reason is "LaborRecruitmentFee" or OrganizationLaborActions.HouseholdTransfer)&&!hired.Contains(e.ActionId)||e.Reason=="OrganizationLaborWages"&&!paid.Contains(e.ActionId)||
            (e.From==OrganizationLaborActions.RecruitSource||e.Reason=="MemberRecruitmentFee")&&!joined.Contains(e.ActionId)))
            throw new InvalidDataException("Unbacked organization recruitment or salary ledger");
    }

    private static bool ValidResidence(WorldState world, LaborRecruitmentReceipt hire, ILookup<string, WorldEvent>? events)
    {
        if (hire.AttachedVillageId is not { } id) return events is null || !events.Contains(hire.Id);
        var receipts = events?[hire.Id];
        return hire.Source is not null && world.HexMap?.DemoAttachedVillages is { Rules.HouseHiredWorkers: true } villages &&
            villages.Villages.Any(village => village.BuildingId == id && village.ParentOrganizationId == hire.OrganizationId &&
                village.CompletedAtTick <= hire.Tick) &&
            receipts?.Count() == 1 && receipts.Any(entry => entry.Tick == hire.Tick && entry.Detail == id);
    }

    private static bool ValidSource(WorldState world, OrganizationLaborRules rules, LaborRecruitmentReceipt hire,
        SettlementState settlement, OrganizationLaborState labor, IEnumerable<LedgerEntry> postings)
    {
        if (hire.Source is not { } source) return !rules.RecruitFromDemographics;
        if (!rules.RecruitFromDemographics || world.SettlementDailyEconomy?.Ages is not { } ages ||
            !SettlementDemographics.IsWorkingAge(ages, source.Age) || source.PopulationBefore <= 0 || source.HouseholdMoney < 0 ||
            source.Sequence != postings.Min(entry => entry.Sequence) ||
            source.AfterDailySettlement && !world.SettlementPopulationGrowth.Any(row => row.SettlementId == hire.SettlementId && row.Tick == hire.Tick) ||
            source.AfterPayroll && !world.LaborPayroll.Any(row => row.OrganizationId == hire.OrganizationId && row.Tick == hire.Tick))
            return false;
        return source.HouseholdMoney == 0 || postings.Any(entry => entry.Sequence == source.Sequence && entry.Tick == hire.Tick &&
            entry.From == settlement.ResidentsAccountId && entry.To == labor.PayrollAccountId && entry.ResourceId == "spirit-stone" &&
            entry.Quantity == source.HouseholdMoney && entry.Reason == OrganizationLaborActions.HouseholdTransfer);
    }

    private static MemberRecruitmentOptions ValidateMemberRules(WorldState w)
    {
        if (w.MemberRecruitmentRules is not { Options: { } o, Template: { } template } ||
            string.IsNullOrWhiteSpace(o.MemberName) || template.Id != o.MemberTemplateId || template.OrganizationId is not null ||
            template.Position != OrganizationPosition.None || template.Hostile || template.EquippedWeaponId is not null ||
            o.MemberCost <= 0 || o.MoneyMinimum < 1 || o.MoneyMaximum < o.MoneyMinimum || o.Supplies is null ||
            o.Supplies.Any(p => p.Key is "spirit-stone" or "contribution" or "pill" || !w.Items.Any(i => i.Id == p.Key) ||
                p.Value.Minimum < 0 || p.Value.Maximum < p.Value.Minimum))
            throw new InvalidDataException("config/organizations/recruitment.json: invalid member template, price or stock ranges");
        return o;
    }

    private static void ValidateMembers(WorldState w, MemberRecruitmentOptions o, ILookup<string, LedgerEntry> entries, IReadOnlySet<string> processedIntents)
    {
        foreach(var m in w.MemberRecruitments)
        {
            var expected=OrganizationLaborActions.InitialStock(o,m.RandomBefore,out ulong after);
            var household = w.DemoVillageRecruitment is null ? null : w.Settlements.SingleOrDefault(settlement => settlement.Id == m.SettlementId);
            bool stockMatches = household is null
                ? m.Stock.OrderBy(row => row.Key).SequenceEqual(expected.OrderBy(row => row.Key))
                : m.Stock.Count == expected.Count && m.Stock.All(row => expected.TryGetValue(row.Key, out long cap) && row.Value >= 0 && row.Value <= cap);
            string stockSource = household?.ResidentsAccountId ?? OrganizationLaborActions.RecruitSource;
            string stockReason = household is null ? "RecruitInitialStock" : "RecruitHouseholdStock";
            if(m.Tick<0||m.Tick==0&&w.DemoVillageRecruitment is null||m.Tick>w.Clock.Tick||
                m.RandomBefore==0||m.RandomAfter!=after||m.MemberId!="recruited:"+m.Id||!processedIntents.Contains(m.Id)||
                !w.Characters.Any(c=>c.Id==m.MemberId)||!w.Organizations.Any(org=>org.Id==m.OrganizationId)||!w.Settlements.Any(s=>s.Id==m.SettlementId)||
                !stockMatches||entries[m.Id].Count()!=1+m.Stock.Count(p=>p.Value>0)||
                !entries[m.Id].Any(e=>e.Tick==m.Tick&&e.From==m.OrganizationId&&e.To==m.MemberId&&e.ResourceId=="spirit-stone"&&e.Quantity==o.MemberCost&&e.Reason=="MemberRecruitmentFee")||
                m.Stock.Where(p=>p.Value>0).Any(p=>entries[m.Id].Count(e=>e.Tick==m.Tick&&e.From==stockSource&&
                    e.To==m.MemberId&&e.ResourceId==p.Key&&e.Quantity==p.Value&&e.Reason==stockReason)!=1))
                throw new InvalidDataException("Invalid fixed member recruitment or random stock backing");
        }
    }
}
