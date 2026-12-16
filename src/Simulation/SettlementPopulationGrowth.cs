using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class SettlementPopulationGrowth
{
    private static (int Added,long Progress) Result(SettlementPopulationGrowthRules r,int population,int capacity,long before,long delta)
    {
        long value=Math.Max(r.MinimumValue,checked(before+delta));
        long groups=Math.Min(value/r.Threshold,(capacity-population)/r.PopulationPerThreshold);
        return (checked((int)groups*r.PopulationPerThreshold),checked(value-groups*r.Threshold));
    }
    private static long Delta(SettlementPopulationGrowthRules rules, long groups, long minimum, FreshWaterLevel? water,
        decimal growthAdjustment, decimal? happiness)
    {
        long points = checked((groups - minimum) * rules.PointsPerGroup);
        if (points <= 0) return points;
        if (rules.Water is { } limits && water is { } source) points = limits.PositiveGrowth(points, source);
        return happiness is { } score
            ? checked((long)decimal.Floor(points * (1 + (score - 50) / 50 * growthAdjustment))) : points;
    }

    internal static void Advance(WorldState w,SettlementState s)
    {
        if(w.SettlementDailyEconomy?.PopulationGrowth is not { } r)return;
        string id=$"settlement-population:{s.Id}:{w.Clock.Tick}";
        if(w.SettlementPopulationGrowth.Any(p=>p.Id==id))return;
        var daily=w.SettlementConsumption.Where(c=>c.SettlementId==s.Id&&c.Tick==w.Clock.Tick).ToArray();
        long groups=daily.Min(c=>c.Quantity);
        long minimum=checked(s.Population*w.SettlementDailyEconomy.Consumption.Single(c=>c.ResourceId=="food").UnitsPerResident);
        FreshWaterLevel? water = r.Water is null ? null : FreshWater.At(w.HexMap!, w.HexMap!.Sites.Single(site => site.Id == s.SiteId).Anchor);
        decimal adjustment = w.SettlementDailyEconomy.Happiness?.MaximumGrowthAdjustment ?? 0;
        decimal? happiness = adjustment > 0 ? s.Happiness : null;
        long delta = Delta(r, groups, minimum, water, adjustment, happiness);
        var result=Result(r,s.Population,s.PopulationCapacity,s.GrowthProgress,delta);
        int before=s.Population;
        int? workers=w.SettlementDailyEconomy.Ages?.HoursPerShift is null ? null : s.WorkingPopulation;
        int deaths=SettlementDemographics.AdvanceYear(w,s);
        w.SettlementPopulationGrowth.Add(new(id,s.Id,w.Clock.Tick,before,s.PopulationCapacity,s.GrowthProgress,groups,minimum,delta,
            result.Added,checked(s.Population+result.Added),result.Progress)
        { NaturalDeaths = deaths, WorkingPopulationBefore = workers, SettlementWater = water, HappinessAtOpening = happiness });
        SettlementDemographics.Add(w,s,result.Added,newborn:true);s.GrowthProgress=result.Progress;
        ActionExecutor.Emit(w,id,"SettlementPopulationGrowth",$"{s.Id}:groups={groups}:delta={delta}:progress={result.Progress}:added={result.Added}");
        if(result.Added>0)EventDecisions.SettlementPlanningChanged(w,s);
    }
    internal static void Validate(WorldState w)
    {
        if(w.SettlementDailyEconomy?.PopulationGrowth is not { } rules)
        {
            if(w.SettlementPopulationGrowth.Count!=0||w.Settlements.Any(s=>s.GrowthProgress!=0))throw new InvalidDataException("Population growth state without rules");
            return;
        }
        rules.Water?.Validate();
        decimal adjustment = w.SettlementDailyEconomy.Happiness?.MaximumGrowthAdjustment ?? 0;
        decimal maximumPoints = long.MaxValue / (1 + adjustment) / Math.Max(1, rules.Water?.Abundant ?? 1) /
            (int.MaxValue * w.SettlementDailyEconomy.Consumption.Max(rule => rule.MaximumUnits));
        if(rules.MinimumValue<0||rules.InitialValue<rules.MinimumValue||rules.Threshold<=rules.MinimumValue||rules.InitialValue>=rules.Threshold||
            rules.PointsPerGroup<=0||rules.PointsPerGroup>maximumPoints||rules.PopulationPerThreshold<=0||
            w.SettlementDailyEconomy.Consumption.Select(c=>c.UnitsPerResident).Distinct().Count()!=1)
            throw new InvalidDataException("settlements/daily-economy.json: invalid PopulationGrowth initial/minimum/threshold/points/population increment or unequal minimum consumption");
        var growthDays=w.SettlementPopulationGrowth.Select(p=>(p.SettlementId,p.Tick)).ToHashSet();
        if(w.SettlementPopulationGrowth.Select(p=>p.Id).Distinct().Count()!=w.SettlementPopulationGrowth.Count||
            growthDays.Count!=w.SettlementPopulationGrowth.Count)
            throw new InvalidDataException("Duplicate settlement population settlement");
        var days=w.SettlementConsumption.ToLookup(c=>(c.SettlementId,c.Tick));
        foreach(var p in w.SettlementPopulationGrowth)
        {
            var s=w.Settlements.SingleOrDefault(s=>s.Id==p.SettlementId);var daily=days[(p.SettlementId,p.Tick)].ToArray();
            if(s is null||daily.Length!=w.SettlementDailyEconomy.Consumption.Count||p.Tick<=0||p.Tick>w.Clock.Tick||p.Tick%w.Time!.Rules.TicksPerDay!=0||
                p.PopulationBefore<0||p.Capacity<p.PopulationBefore||
                p.Capacity>SettlementRankProgression.HistoricalCapacity(s,w.SettlementRules!)||p.ProgressBefore<rules.MinimumValue||
                daily.Any(c=>c.Population!=p.PopulationBefore)||p.ConsumedGroups!=daily.Min(c=>c.Quantity)||
                p.MinimumGroups!=checked(p.PopulationBefore*w.SettlementDailyEconomy.Consumption[0].UnitsPerResident)||
                ((rules.Water is null) != (p.SettlementWater is null)) ||
                p.SettlementWater is { } water && !Enum.IsDefined(water) ||
                (adjustment > 0 ? p.HappinessAtOpening is null or < 0 or > 100 : p.HappinessAtOpening is not null) ||
                p.Delta != Delta(rules, p.ConsumedGroups, p.MinimumGroups, p.SettlementWater, adjustment, p.HappinessAtOpening))
                throw new InvalidDataException("Invalid settlement population consumption backing");
            var result=Result(rules,p.PopulationBefore,p.Capacity,p.ProgressBefore,p.Delta);
            if(p.AddedPopulation!=result.Added||p.NaturalDeaths<0||p.NaturalDeaths>p.PopulationBefore||
                p.NaturalDeaths>0&&(w.SettlementDailyEconomy.Ages is null||!SettlementDemographics.YearEnds(w,p.Tick))||
                p.PopulationAfter!=p.PopulationBefore+result.Added-p.NaturalDeaths||p.ProgressAfter!=result.Progress)
                throw new InvalidDataException("Invalid settlement population threshold result");
        }
        var moves=SettlementMigrationActions.Validate(w);
        var recruits = (w.DemoVillageRecruitment?.Attempts ?? []).Where(attempt => attempt.Accepted)
            .ToLookup(attempt => attempt.SettlementId);
        var labor = w.LaborRecruitments.Where(recruitment => recruitment.Source is not null)
            .ToLookup(recruitment => recruitment.SettlementId);
        foreach(var s in w.Settlements)
        {
            long progress=rules.InitialValue;int? population=null;
            var changes = new Queue<(long Tick, long Sequence, int Before, int After, bool AfterDailySettlement)>(
                w.PopulationInvestments.Where(row => row.SettlementId == s.Id)
                    .Select(row => (row.Tick, row.Sequence, Before: row.PopulationBefore,
                        After: checked(row.PopulationBefore + row.AddedPopulation), AfterDailySettlement: false))
                    .Concat(recruits[s.Id].Select(row => (row.Tick, row.Sequence, Before: row.PopulationBefore,
                        After: row.PopulationBefore - 1, row.AfterDailySettlement)))
                    .Concat(labor[s.Id].Select(row => (row.Tick, row.Source!.Sequence, Before: row.Source.PopulationBefore,
                        After: row.Source.PopulationBefore - 1, row.Source.AfterDailySettlement)))
                    .OrderBy(row => row.Tick).ThenBy(row => row.AfterDailySettlement).ThenBy(row => row.Sequence));
            void CheckChange()
            {
                var change = changes.Dequeue();
                if (population is { } old && change.Before != old)
                    throw new InvalidDataException("Population investment or recruitment history mismatch");
                population = change.After;
            }
            foreach(var p in w.SettlementPopulationGrowth.Where(p=>p.SettlementId==s.Id).OrderBy(p=>p.Tick))
            {
                while (changes.TryPeek(out var change) &&
                    (change.Tick < p.Tick || change.Tick == p.Tick && !change.AfterDailySettlement)) CheckChange();
                if(p.ProgressBefore!=progress||population is { } previous&&p.PopulationBefore!=previous)throw new InvalidDataException("Population growth history mismatch");
                progress=p.ProgressAfter;population=checked(p.PopulationAfter+moves.GetValueOrDefault((s.Id,p.Tick)));
            }
            while (changes.Count > 0) CheckChange();
            if(s.GrowthProgress!=progress||s.Population>s.PopulationCapacity||population is { } end&&s.Population!=end)
                throw new InvalidDataException("Population growth state mismatch");
        }
        if(days.Any(day=>!growthDays.Contains(day.Key)))
            throw new InvalidDataException("Missing daily population growth receipt");
    }
}
