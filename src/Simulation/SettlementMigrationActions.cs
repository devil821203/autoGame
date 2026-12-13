using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class SettlementMigrationActions
{
    private static long Interval(WorldState w) => checked((long)w.Time!.Rules.TicksPerDay *
        (w.SettlementDailyEconomy!.Income?.DaysPerPeriod ?? w.Time.Rules.DaysPerSeason));

    private static SettlementBuilding? Vacancy(WorldState w,SettlementState s)
    {
        long payroll = checked((1L+s.Buildings.Sum(b=>b.EmployeeCount))*w.SettlementRules!.DailyWage);
        return Inventory.Balance(w,s.OrganizationId,"spirit-stone") < payroll ? null :
            s.Buildings.FirstOrDefault(b => (b.Kind is SettlementBuildingKind.Farm or SettlementBuildingKind.Forestry or SettlementBuildingKind.Shop ||
                b.Kind == SettlementBuildingKind.Mine && b.OreRemaining is > 0) &&
                b.EmployeeCount+b.LaborCount < b.EmployeeLimit && SettlementMaintenance.IsUsable(w, b));
    }

    internal static void Advance(WorldState w)
    {
        if (w.SettlementMigrations is not { } history || w.SettlementDailyEconomy?.Ages is null || w.Clock.Tick % Interval(w) != 0) return;
        var rules=w.SettlementDailyEconomy!.Ages!;
        var map=w.HexMap!;
        var occupied = map.Ecology?.Populations.Where(p=>p.Count>0).Select(p=>p.Cell)
            .Concat(map.Ecology.Individuals.Where(m=>m.Health>0).Select(m=>m.Cell)).ToHashSet();
        var anchors=map.Sites.ToDictionary(s=>s.Id,s=>s.Anchor);
        HexNavigation.DurationEstimator? travelEstimator = null;
        // Local residents take funded vacancies before other settlements recruit.
        foreach (var town in w.Settlements.OrderBy(s=>s.Id,StringComparer.Ordinal))
        {
            int idle=town.WorkingPopulation-town.Buildings.Sum(b=>b.EmployeeCount);
            while (idle>0 && Vacancy(w,town) is { } local)
            {
                town.Buildings[town.Buildings.IndexOf(local)]=local with {EmployeeCount=local.EmployeeCount+1};
                idle--;
                EventDecisions.SettlementPlanningChanged(w,town);
            }
        }
        foreach (var origin in w.Settlements.OrderBy(s=>s.Id,StringComparer.Ordinal))
        {
            if (origin.WorkingPopulation <= origin.Buildings.Sum(b=>b.EmployeeCount) || Vacancy(w,origin) is not null) continue;
            var destinations=w.Settlements.Where(s=>s!=origin && s.Population<s.PopulationCapacity &&
                s.WorkingPopulation==s.Buildings.Sum(b=>b.EmployeeCount)).Select(s=>(Town:s,Job:Vacancy(w,s)))
                .Where(p=>p.Job is not null)
                .Select(p=>(p.Town,p.Job,Distance:(travelEstimator ??= new(map))
                    .Estimate(anchors[origin.SiteId],anchors[p.Town.SiteId],occupied)))
                .Where(p=>p.Distance<long.MaxValue).OrderBy(p=>p.Distance).ThenBy(p=>p.Town.Id,StringComparer.Ordinal);
            var choice=destinations.FirstOrDefault();
            if (choice.Town is not { } target || choice.Job is not { } job) continue;
            var groups=origin.ResidentsByAge!;
            int age=groups.Keys.First(age=>age>=rules.WorkingAge && age<rules.RetirementAge);
            long money=Inventory.Balance(w,origin.ResidentsAccountId,"spirit-stone")/origin.Population;
            if (--groups[age]==0) groups.Remove(age);
            origin.Population--; origin.WorkingPopulation--;
            target.Population++; target.WorkingPopulation++;
            target.ResidentsByAge![age]=target.ResidentsByAge.GetValueOrDefault(age)+1;
            target.Buildings[target.Buildings.IndexOf(job)]=job with {EmployeeCount=job.EmployeeCount+1};
            string id=$"migration:{origin.Id}:{w.Clock.Tick}";
            if (money>0) w.Ledger.Add(new(w.NextSequence++,w.Clock.Tick,id,origin.ResidentsAccountId,target.ResidentsAccountId,"spirit-stone",money,"HouseholdMigration"));
            history.Add(new(w.Clock.Tick,origin.Id,target.Id,age,job.Id,money));
            ActionExecutor.Emit(w,id,"SettlementMigration",target.Id);
            EventDecisions.SettlementPlanningChanged(w,origin);
            EventDecisions.SettlementPlanningChanged(w,target);
        }
    }

    internal static Dictionary<(string,long),int> Validate(WorldState w)
    {
        var net=new Dictionary<(string,long),int>();
        var payments=w.Ledger.Where(e=>e.Reason=="HouseholdMigration").ToDictionary(e=>e.ActionId);
        var towns=w.Settlements.ToDictionary(s=>s.Id);
        var seen=new HashSet<(string,long)>();
        foreach(var move in w.SettlementMigrations ?? [])
        {
            if(w.SettlementDailyEconomy?.Ages is not { } rules || move.Tick<=0 || move.Tick>w.Clock.Tick ||
                move.Tick%Interval(w)!=0 || !seen.Add((move.Origin,move.Tick)) || move.Origin==move.Destination ||
                !towns.TryGetValue(move.Origin,out var origin) || !towns.TryGetValue(move.Destination,out var target) ||
                move.Age<rules.WorkingAge || move.Age>=rules.RetirementAge || !target.Buildings.Any(b=>b.Id==move.BuildingId) ||
                move.HouseholdMoney<0)
                throw new InvalidDataException("Invalid settlement migration");
            payments.Remove($"migration:{origin.Id}:{move.Tick}",out var row);
            if(move.HouseholdMoney==0 ? row is not null : row is null || row.Tick!=move.Tick || row.From!=origin.ResidentsAccountId ||
                row.To!=target.ResidentsAccountId || row.Quantity!=move.HouseholdMoney || row.ResourceId!="spirit-stone")
                throw new InvalidDataException("Invalid migrant household transfer");
            net[(origin.Id,move.Tick)]=net.GetValueOrDefault((origin.Id,move.Tick))-1;
            net[(target.Id,move.Tick)]=net.GetValueOrDefault((target.Id,move.Tick))+1;
        }
        if(payments.Count!=0) throw new InvalidDataException("Unbacked migrant household transfer");
        return net;
    }
}
