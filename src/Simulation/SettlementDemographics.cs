using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class SettlementDemographics
{
    internal const string RulesPath = "settlements/playable-demo-demographics.json";

    private static void ValidateRules(SettlementAgeRules rules)
    {
        if (rules.HoursPerShift is <= 0 or > 24)
            throw new InvalidDataException($"{RulesPath}: HoursPerShift must be 1 through 24");
        if (rules.WorkingAge <= 0 || rules.RetirementAge <= rules.WorkingAge ||
            rules.MaximumAge <= rules.RetirementAge || rules.InitialAgeWeights is not { Count: > 0 } || rules.InitialAgeWeights.Any(p => p.Key < 0 || p.Key >= rules.MaximumAge || p.Value <= 0))
            throw new InvalidDataException($"{RulesPath}: invalid WorkingAge, RetirementAge or InitialAgeWeights");
    }

    internal static void Initialize(SettlementState settlement, SettlementAgeRules rules)
    {
        ValidateRules(rules);
        long weight = rules.InitialAgeWeights.Values.Sum(n => (long)n);
        var cohorts = new SortedDictionary<int,int>();
        long cumulative = 0;
        int allocated = 0;
        foreach (var (age,part) in rules.InitialAgeWeights)
        {
            cumulative += part;
            int total = (int)((decimal)settlement.Population * cumulative / weight);
            if (total > allocated) cohorts.Add(age,total-allocated);
            allocated = total;
        }
        settlement.ResidentsByAge = cohorts;
        settlement.WorkingPopulation = Workers(cohorts,rules);
    }

    private static int Workers(SortedDictionary<int,int> cohorts,SettlementAgeRules rules) =>
        cohorts.Where(p => p.Key >= rules.WorkingAge && p.Key < rules.RetirementAge).Sum(p => p.Value);

    internal static bool YearEnds(WorldState world,long tick) =>
        tick > 0 && tick % checked(4L * world.Time!.Rules.DaysPerSeason * world.Time.Rules.TicksPerDay) == 0;

    internal static int AdvanceYear(WorldState world,SettlementState settlement)
    {
        if (world.SettlementDailyEconomy?.Ages is not { } rules || !YearEnds(world,world.Clock.Tick)) return 0;
        var next = new SortedDictionary<int,int>();
        int deaths = 0;
        foreach (var (age,count) in settlement.ResidentsByAge!)
        {
            if (age+1 >= rules.MaximumAge) deaths += count;
            else next.Add(age+1,count);
        }
        settlement.ResidentsByAge = next;
        settlement.Population -= deaths;
        settlement.WorkingPopulation = Workers(next,rules);
        int remaining = settlement.WorkingPopulation;
        for (int i = 0; i < settlement.Buildings.Count; i++)
        {
            var building = settlement.Buildings[i];
            int staffed = Math.Min(remaining,building.EmployeeCount);
            if (staffed != building.EmployeeCount) settlement.Buildings[i] = building with {EmployeeCount=staffed};
            remaining -= staffed;
        }
        EventDecisions.SettlementPlanningChanged(world,settlement);
        return deaths;
    }

    internal static void Add(WorldState world,SettlementState settlement,int count,bool newborn)
    {
        if (count == 0) return;
        settlement.Population = checked(settlement.Population + count);
        if (world.SettlementDailyEconomy?.Ages is { } rules)
        {
            var cohorts = settlement.ResidentsByAge!;
            int age = newborn ? 0 : rules.WorkingAge;
            cohorts[age] = checked(cohorts.GetValueOrDefault(age) + count);
            if (newborn) return;
        }
        settlement.WorkingPopulation = checked(settlement.WorkingPopulation + count);
    }

    internal static bool HasIdleWorker(SettlementState settlement) =>
        settlement.WorkingPopulation > settlement.Buildings.Sum(building => building.EmployeeCount);

    internal static bool IsWorkingAge(SettlementAgeRules rules, long age) =>
        age >= rules.WorkingAge && age < rules.RetirementAge;

    internal static void RemoveIdleWorker(SettlementState settlement, SettlementAgeRules rules, int age)
    {
        var cohorts = settlement.ResidentsByAge!;
        if (!HasIdleWorker(settlement) || !IsWorkingAge(rules, age) || cohorts.GetValueOrDefault(age) <= 0)
            throw new InvalidOperationException("A working resident is no longer available to leave");
        if (--cohorts[age] == 0) cohorts.Remove(age);
        settlement.Population--;
        settlement.WorkingPopulation--;
    }

    internal static void AddArrivingWorker(SettlementState settlement, int age)
    {
        var cohorts = settlement.ResidentsByAge!;
        cohorts[age] = checked(cohorts.GetValueOrDefault(age) + 1);
        settlement.Population = checked(settlement.Population + 1);
        settlement.WorkingPopulation = checked(settlement.WorkingPopulation + 1);
    }

    internal static void Validate(WorldState world, SettlementState settlement)
    {
        if (world.SettlementDailyEconomy?.Ages is not { } rules)
        {
            if (settlement.ResidentsByAge is not null) throw new InvalidDataException("Age groups without demographic rules");
            return;
        }
        ValidateRules(rules);
        var cohorts = settlement.ResidentsByAge;
        if (cohorts is null || cohorts.Any(p => p.Key < 0 || p.Key >= rules.MaximumAge || p.Value <= 0) ||
            cohorts.Values.Sum(n => (long)n) != settlement.Population || Workers(cohorts,rules) != settlement.WorkingPopulation)
            throw new InvalidDataException($"Invalid settlement age or workforce totals: {settlement.Id}");
    }
}
