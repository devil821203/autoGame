using Cultivation.Domain;
using Cultivation.AI;

namespace Cultivation.Simulation;

internal static class LifeDecisions
{
    internal static IEnumerable<ScoredAction> Evaluate(WorldState w,CharacterState a,DecisionSource source)
    {
        if(w.LifeSystem is not {} life||a.LifeSkills is null)return [];
        var stock=w.Items.ToDictionary(i=>i.Id,i=>Inventory.Balance(w,a.Id,i.Id));
        var present=w.Characters.Where(c=>c.RegionId==a.RegionId&&c.DemoLocationId==a.DemoLocationId&&c.HexPosition==a.HexPosition).ToArray();
        var cropRules = w.HexMap?.DemoCrops?.Rules;
        var plot = cropRules is null ? null : DemoCropActions.LocalPlot(w, a);
        var crop = plot is null ? null : DemoCropActions.ActiveCrop(w, plot.Id);
        bool canPrepareSeeds = plot is not null && crop is null && DemoCropActions.ValidateGround(w, plot.Coord) is null;
        var choices = LifeUtility.Evaluate(new(a,w.Clock.Tick,source,stock,present,life.Recipes,life.Equipment.Where(g=>Inventory.Balance(w,a.Id,g.Id)==1).ToArray(),
            life.ExceptionalOintment)
        {
            GradedOintments = life.GradedOintments, TrueQiTonic = life.TrueQiTonic, SpiritTonic = life.SpiritTonic,
            UnavailableRecipeId = canPrepareSeeds ? null : cropRules?.SeedPreparation.Id,
            ProcessingStockTargets = w.HexMap?.Regional?.Frontier is not null && a.TestProfession == TestProfession.Smith
                ? DemoMarketTransport.MaterialRequirements(w, a, life) : null,
            TrueQiCapacity = life.TrueQiTonic is not null && a.MortalCultivation?.DemoLife?.TrueQi is not null
                ? LifeActions.ResourceCapacity(w, a, DemoAttribute.TrueQi) : 0,
            SpiritCapacity = life.SpiritTonic is not null && a.MortalCultivation?.DemoLife?.SpiritEnergy is not null
                ? LifeActions.ResourceCapacity(w, a, DemoAttribute.SpiritEnergy) : 0
        });
        if (DemoAttachedVillages.AvailableResidence(w, a, source) is { } residence)
            choices = choices.Append(new(residence, a.Caution * (100 - a.Stamina!.Current) / 10, "現地附屬村落有可用住所與床位"));
        if (plot is null || cropRules is null) return choices;
        bool harvest = crop is not null;
        var kind = harvest ? ActionKind.HarvestDemoCrop : ActionKind.PlantDemoCrop;
        var command = new ActionIntent($"crop-work:{a.Id}:{w.Clock.Tick}:{kind}", a.Id, plot.Id,
            harvest ? cropRules.CropItem : cropRules.Seed.Id, harvest ? cropRules.Yield : cropRules.SeedCost, 0, source, kind);
        if (DemoCropActions.Validate(w, command, a) is not null) return choices;
        return choices.Append(new(command, (a.GrowthWeight + a.WealthWeight) / (harvest ? cropRules.HarvestActionPoints : cropRules.PlantActionPoints),
            harvest ? "現地藥草已成熟且行囊有空間" : "已抵達可耕藥田且持有種苗"));
    }
}
