using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class SettlementHappiness
{
    internal static void Advance(WorldState world, SettlementState settlement, decimal food)
    {
        if (world.SettlementDailyEconomy?.Happiness is not { } rules ||
            settlement.LastHappiness?.Tick >= world.Clock.Tick) return;
        var map = world.HexMap!;
        var anchor = map.Sites.Single(site => site.Id == settlement.SiteId).Anchor;
        decimal housing = settlement.Population <= 0 ? 1 :
            Math.Min(1, rules.TargetHousingOccupancy * settlement.PopulationCapacity / settlement.Population);
        bool threat = world.Characters.Any(actor => actor.Health > 0 && actor.Hostile &&
            actor.HexPosition is { } position && position.DistanceTo(anchor) <= 1);
        decimal medicine = world.Characters.Any(actor => actor is { Health: > 0, Hostile: false, TestProfession: TestProfession.Physician } &&
            SceneSites.IsAt(map, actor, anchor)) ? 1 : 0;
        decimal water = FreshWater.At(map, anchor) switch
        {
            FreshWaterLevel.Scarce => rules.ScarceFreshWater,
            FreshWaterLevel.Ordinary => rules.OrdinaryFreshWater,
            _ => 1
        };
        int paid = 0;
        for (int index = world.SettlementDays.Count - 1; index >= 0; index--)
        {
            var payment = world.SettlementDays[index];
            if (payment.Tick < world.Clock.Tick) break;
            if (payment.SettlementId == settlement.Id && payment.Wages > 0) paid += payment.Employees;
        }
        decimal wages = settlement.WorkingPopulation == 0 ? 1 : Math.Min(1, paid / (decimal)settlement.WorkingPopulation);
        var sample = new SettlementHappinessSample(world.Clock.Tick, settlement.Happiness, food, housing, threat ? 0 : 1, wages, medicine, water);
        settlement.LastHappiness = sample;
        settlement.Happiness = Measure(rules, sample, world.SettlementRules!);
    }

    internal static void Validate(WorldState world)
    {
        var rules = world.SettlementDailyEconomy?.Happiness;
        rules?.Validate();
        foreach (var settlement in world.Settlements)
        {
            if (settlement.LastHappiness is not { } sample) continue;
            if (rules is null || world.SettlementRules is not { } runtime || world.Time is not { } time ||
                sample.Tick <= 0 || sample.Tick > world.Clock.Tick || sample.Tick % time.Rules.TicksPerDay != 0 ||
                sample.Previous < runtime.MinimumHappiness || sample.Previous > runtime.MaximumHappiness ||
                new[] { sample.Food, sample.Housing, sample.Safety, sample.Wages, sample.Medical, sample.FreshWater }
                    .Any(value => value is < 0 or > 1) || settlement.Happiness != Measure(rules, sample, runtime))
                throw new InvalidDataException($"Invalid happiness measurement for {settlement.Id}.");
        }
    }

    private static decimal Measure(SettlementHappinessRules weights, SettlementHappinessSample sample, SettlementRuntimeRules runtime)
    {
        decimal target = sample.Food * weights.Food + sample.Housing * weights.Housing + sample.Safety * weights.Safety +
            sample.Wages * weights.Wages + sample.Medical * weights.Medical + sample.FreshWater * weights.FreshWater;
        decimal change = Math.Clamp(target - sample.Previous, -weights.MaximumDailyChange, weights.MaximumDailyChange);
        return Math.Clamp(sample.Previous + change, runtime.MinimumHappiness, runtime.MaximumHappiness);
    }
}
