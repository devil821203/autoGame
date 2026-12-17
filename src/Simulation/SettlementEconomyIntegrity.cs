using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class SettlementEconomyIntegrity
{
    public static void ValidateRules(SettlementRuntimeRules r) => ValidateRules(r, null);

    private static void ValidateRules(SettlementRuntimeRules r, IReadOnlyDictionary<string, DemoMealEffect>? preparedFood)
    {
        if(r.DailyOutputOverrides is { } rates && rates.Any(p=>r.Outputs is null||!r.Outputs.ContainsKey(p.Key)||p.Value<=0||p.Value>long.MaxValue/int.MaxValue))
            throw new InvalidDataException("config/settlements/runtime.json: invalid DailyOutputOverrides kind or quantity");
        if (r.Outputs is null || r.Levels is null || r.Prices is null || r.InitialLevel <= 0 || r.InitialPopulation < 0 || r.MinimumHappiness >= r.MaximumHappiness ||
            r.InitialHappiness < r.MinimumHappiness || r.InitialHappiness > r.MaximumHappiness ||
            r.InitialStones < 0 || r.HallCapacity < r.InitialPopulation || r.HousingCapacity <= 0 ||
            r.HallCapacityPerLevel <= 0 || r.EmployeeLimit <= 0 || r.DailyWage <= 0 ||
            r.DailyOutputPerEmployee <= 0 || r.DailyWage > long.MaxValue / r.EmployeeLimit ||
            r.DailyOutputPerEmployee > long.MaxValue / r.EmployeeLimit || r.MaterialInfluence < 0 || r.BuildingInfluence < 0 ||
            r.Outputs.Count != 3 || !r.Outputs.TryGetValue(SettlementBuildingKind.Farm, out var farm) || farm != "food" ||
            !r.Outputs.TryGetValue(SettlementBuildingKind.Forestry, out var forest) || forest != "wood" ||
            !r.Outputs.TryGetValue(SettlementBuildingKind.Mine, out var mine) || mine != "mineral" ||
            r.Levels.Select(l => l.Level).Distinct().Count() != r.Levels.Count ||
            r.Levels.Any(l => l.Level <= r.InitialLevel || l.RequiredPopulation < 0 || l.Stones < 0 || l.Wood < 0) ||
            r.Prices.Select(p => p.Item).Distinct().Count() != r.Prices.Count ||
            r.Outputs.Values.Any(item => !r.Prices.Any(price => price.Item == item)) ||
            r.Prices.Any(p => (!r.Outputs.ContainsValue(p.Item) && preparedFood?.ContainsKey(p.Item) != true) ||
                p.Buy <= 0 || p.Sell <= p.Buy))
            throw new InvalidDataException("config/settlements/runtime.json: invalid initial values, capacity, wages, output, levels or prices");
    }

    public static void Validate(WorldState w)
    {
        SettlementConstructionIntegrity.Validate(w);
        OrganizationSiteIntegrity.Validate(w);
        SettlementOperationsIntegrity.Validate(w);
        if (w.SettlementRules is not { } r)
        {
            if (w.SettlementDays.Count > 0 || w.SettlementInfluence.Count > 0) throw new InvalidDataException("Settlement receipts without rules");
            return;
        }
        ValidateRules(r, w.Time?.DemoEssence?.Effects);
        if (w.Time is null) throw new InvalidDataException("Settlement economy requires calendar");
        var mineRules = w.SettlementDailyEconomy?.Mines;
        mineRules?.Validate(r.EmployeeLimit);
        if (mineRules is not null && w.SettlementOperationRules is not null)
            throw new InvalidDataException("Finite deposits require the Demo's existing paid settlement operations");
        foreach (var s in w.Settlements)
        {
            if (!w.Organizations.Any(o => o.Id == s.ResidentsAccountId) || s.OrganizationId == s.ResidentsAccountId ||
                w.Settlements.Any(other => other.OrganizationId == s.ResidentsAccountId) ||
                s.Happiness < r.MinimumHappiness || s.Happiness > r.MaximumHappiness || s.LastPayrollTick > w.Clock.Tick ||
                s.Level != r.InitialLevel && !r.Levels.Any(l => l.Level == s.Level) ||
                s.Buildings.Count(b => b.Kind == SettlementBuildingKind.TownHall) != 1 ||
                s.PopulationCapacity != checked(r.HallCapacity + (s.Level-r.InitialLevel)*r.HallCapacityPerLevel +
                    s.Buildings.Count(b=>b.Kind==SettlementBuildingKind.Housing)*r.HousingCapacity) ||
                s.Buildings.Any(b => b.PaidThroughTick < 0 || b.PaidThroughTick > w.Clock.Tick || w.SettlementOperationRules is null&&b.EmployeeLimit > r.EmployeeLimit) ||
                s.Influence.Any(p => p.Value < 0 || !w.Organizations.Any(o => o.Id == p.Key)))
                throw new InvalidDataException("Invalid settlement runtime state: " + s.Id);
            foreach (var building in s.Buildings)
            {
                bool finiteMine = mineRules is not null && building.Kind == SettlementBuildingKind.Mine;
                if (finiteMine != building.OreRemaining.HasValue || building.OreRemaining is long remaining &&
                    (remaining < 0 || remaining > mineRules!.OrePerDeposit || remaining == 0 && building.EmployeeCount != 0))
                    throw new InvalidDataException("Invalid finite ore stock or staffing: " + building.Id);
            }
        }
        if (w.SettlementDays.Select(d => d.Id).Distinct().Count() != w.SettlementDays.Count ||
            w.SettlementDays.Select(d => (d.SettlementId,d.BuildingId,d.Tick)).Distinct().Count() != w.SettlementDays.Count ||
            w.SettlementInfluence.Select(d => d.Id).Distinct().Count() != w.SettlementInfluence.Count)
            throw new InvalidDataException("Duplicate settlement receipt");
        var ledgerByAction=w.Ledger.Where(e=>e.Reason is "SettlementWages" or "SettlementProduced" or "SettlementSupport" or
            "SettlementProductionTax").ToLookup(e=>e.ActionId);
        var shift=w.SettlementDailyEconomy?.Ages?.HoursPerShift;
        var hoursByDay=new Dictionary<(string,long),long>();
        var deposits = new Dictionary<(string Settlement, string Building), (long Remaining, long Tick)>();
        var remainders = new Dictionary<(string Settlement, string Building), decimal>();
        foreach (var d in w.SettlementDays)
        {
            int households = d.Employees - d.Laborers;
            if(d.WorkerHours != (long?)shift*households || shift.HasValue && d.Tick%w.Time.Rules.TicksPerDay!=0)
                throw new InvalidDataException("Invalid paid shift duration or day");
            if(d.WorkerHours is long hours)
                hoursByDay[(d.SettlementId,d.Tick)]=checked(hoursByDay.GetValueOrDefault((d.SettlementId,d.Tick))+hours);
            if(w.SettlementOperationRules is not null)continue;
            var s = w.Settlements.SingleOrDefault(s => s.Id == d.SettlementId);
            var b = s?.Buildings.SingleOrDefault(b => b.Id == d.BuildingId);
            if (s is null || b is null || d.Employees <= 0 || d.Employees > r.EmployeeLimit ||
                d.Laborers < 0 || households < 0 || d.Tick <= 0 || d.Tick > w.Clock.Tick || d.Wages != checked(households * r.DailyWage) ||
                d.Output != r.Outputs.GetValueOrDefault(b.Kind))
                throw new InvalidDataException("Invalid settlement payroll/production receipt");
            string owner = SettlementOperations.Owner(w, s, b);
            bool organizationWork = owner != s.OrganizationId;
            if (d.OwnerId != (organizationWork ? owner : null) || !organizationWork && d.Laborers != 0)
                throw new InvalidDataException("Invalid organization production owner or staffing");
            var farmRules = b.Kind == SettlementBuildingKind.Farm && d.Output is not null ? w.SettlementDailyEconomy?.FarmWater : null;
            if ((farmRules is null) != (d.FarmWater is null))
                throw new InvalidDataException("Missing or unexpected freshwater for farm production");
            long expected = d.Output is null ? 0 : checked(d.Employees * r.DailyOutput(b.Kind));
            if (farmRules is not null && d.FarmWater is { } water) expected = farmRules.Yield(expected, water);
            if (b.OreRemaining.HasValue != d.OreBefore.HasValue) throw new InvalidDataException("Missing or unexpected ore receipt");
            if (d.OreBefore is long ore)
            {
                var key = (s.Id, b.Id);
                var prior = deposits.GetValueOrDefault(key, (Remaining: mineRules!.OrePerDeposit, Tick: 0L));
                if (d.Tick <= prior.Tick || ore <= 0 || ore != prior.Remaining)
                    throw new InvalidDataException("Ore history differs from the finite deposit");
                expected = Math.Min(expected, ore);
                deposits[key] = (ore - expected, d.Tick);
            }
            var buildingKey = (s.Id, b.Id);
            decimal exactTax = organizationWork && d.Output is not null
                ? expected * w.SettlementTaxRules!.ProductionRate + remainders.GetValueOrDefault(buildingKey) : 0;
            long tax = (long)decimal.Floor(exactTax);
            decimal remainder = exactTax - tax;
            if (organizationWork) remainders[buildingKey] = remainder;
            var postings = ledgerByAction[d.Id];
            if (d.Quantity != expected - tax || d.GrossQuantity != (organizationWork ? expected : 0) ||
                d.TaxQuantity != tax || d.TaxRemainder != remainder ||
                postings.Count() != (d.Wages > 0 ? 1 : 0) + (d.Quantity > 0 ? 1 : 0) + (tax > 0 ? 1 : 0) ||
                (d.Wages > 0 && postings.Count(e => e.Tick == d.Tick && e.From == owner &&
                    e.To == s.ResidentsAccountId && e.ResourceId == "spirit-stone" && e.Quantity == d.Wages && e.Reason == "SettlementWages") != 1) ||
                (d.Quantity > 0 && postings.Count(e => e.From == "$settlement-production" &&
                    e.To == owner && e.Tick == d.Tick && e.ResourceId == d.Output && e.Quantity == d.Quantity && e.Reason == "SettlementProduced") != 1) ||
                (tax > 0 && postings.Count(e => e.From == "$settlement-production" && e.To == s.OrganizationId &&
                    e.Tick == d.Tick && e.ResourceId == d.Output && e.Quantity == tax && e.Reason == "SettlementProductionTax") != 1))
                throw new InvalidDataException("Invalid settlement payroll/production receipt");
        }
        if (w.OrganizationLaborRules?.RecruitFromDemographics == true)
            foreach (var settlement in w.Settlements)
                foreach (var building in settlement.Buildings)
                    if (building.TaxRemainder != remainders.GetValueOrDefault((settlement.Id, building.Id)))
                        throw new InvalidDataException("Organization production tax remainder differs from settlement receipts.");
        if (mineRules is not null)
            foreach (var s in w.Settlements)
                foreach (var mine in s.Buildings.Where(building => building.OreRemaining.HasValue))
                    if (mine.OreRemaining != deposits.GetValueOrDefault((s.Id, mine.Id),
                        (Remaining: mineRules.OrePerDeposit, Tick: 0L)).Remaining)
                        throw new InvalidDataException("Ore stock differs from actual settlement production");
        foreach(var population in w.SettlementPopulationGrowth)
        {
            hoursByDay.Remove((population.SettlementId,population.Tick),out long hours);
            if(shift.HasValue != population.WorkingPopulationBefore.HasValue ||
                population.WorkingPopulationBefore is int workers && (workers<0 || workers>population.PopulationBefore || hours>(long)workers*shift!.Value))
                throw new InvalidDataException("Paid shifts exceed available settlement workforce");
        }
        if(hoursByDay.Count>0) throw new InvalidDataException("Missing workforce for paid shifts");
        foreach (var d in w.SettlementInfluence)
        {
            if(d.ResourceId=="population-investment")
            {
                if(!w.PopulationInvestments.Any(p=>p.Id==d.Id&&p.SettlementId==d.SettlementId&&p.OwnerId==d.OrganizationId&&p.Influence==d.Points&&d.Quantity==1))
                    throw new InvalidDataException("Unbacked population investment influence");
                continue;
            }
            if (d.ResourceId.StartsWith("building:",StringComparison.Ordinal))
            {
                if(w.SettlementConstruction.Count(b=>b.Id==d.Id&&b.SettlementId==d.SettlementId&&b.SponsorId==d.OrganizationId&&
                    "building:"+b.BuildingId==d.ResourceId&&d.Quantity==1&&b.Points==d.Points)!=1)
                    throw new InvalidDataException("Invalid building influence source");
                continue;
            }
            if (d.ResourceId is not ("wood" or "mineral") || d.Quantity <= 0 || d.Points != checked(d.Quantity * r.MaterialInfluence) ||
                !w.Settlements.Any(s => s.Id == d.SettlementId && ledgerByAction[d.Id].Count(e =>
                    e.From == d.OrganizationId && e.To == s.OrganizationId && e.ResourceId == d.ResourceId && e.Quantity == d.Quantity && e.Reason == "SettlementSupport") == 1))
                throw new InvalidDataException("Invalid settlement influence source");
        }
        foreach (var s in w.Settlements)
            if (s.Influence.Any(p => p.Value != w.SettlementInfluence.Where(d => d.SettlementId == s.Id && d.OrganizationId == p.Key).Sum(d => d.Points)) ||
                w.SettlementInfluence.Where(d => d.SettlementId == s.Id).Any(d => !s.Influence.ContainsKey(d.OrganizationId)))
                throw new InvalidDataException("Settlement influence total mismatch");
    }
}
