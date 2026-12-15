using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoCropActions
{
    internal const string PlantReason = "DemoCropPlanted";
    internal const string HarvestReason = "DemoCropHarvested";
    internal const string HarvestSource = "$demo-crop";

    internal static void EnableFresh(WorldState world, GameConfiguration config)
    {
        var rules = config.Read<DemoCropRules>(DemoCropRules.ConfigurationPath);
        ValidateRules(rules);
        world.Items.Add(rules.Seed);
        world.LifeSystem!.Recipes.Add(rules.SeedPreparation);
        world.HexMap!.BuildingDefinitions.Add(rules.Plot);
        world.HexMap.DemoCrops = new() { Rules = rules };
        world.Time!.Costs[ActionKind.PlantDemoCrop] = rules.PlantActionPoints;
        world.Time.Costs[ActionKind.HarvestDemoCrop] = rules.HarvestActionPoints;
    }

    internal static bool Handles(ActionKind kind) => kind is ActionKind.PlantDemoCrop or ActionKind.HarvestDemoCrop;

    internal static string? ValidateGround(WorldState world, HexCoord cell)
    {
        var map = world.HexMap!;
        if (map.DemoCrops?.Rules is not { } rules || !map.Tiles.Any(tile => tile.Coord == cell &&
            tile.Terrain == HexTerrain.Plains && !tile.Mountain))
            return "藥草田需要可耕平地。";
        if (FreshWater.At(map, cell) < rules.MinimumWater) return "藥草田的淡水供應不足。";
        if (DemoSpiritField.At(world, cell)?.Available is not { } spirit || spirit < rules.MinimumSpirit)
            return "藥草田的靈氣不足。";
        return null;
    }

    public static HexBuilding? LocalPlot(WorldState world, CharacterState actor) =>
        world.HexMap?.Buildings.FirstOrDefault(building => building.DefinitionId == DemoCropRules.PlotId &&
            building.Status == BuildingStatus.Complete && building.OrganizationId == actor.OrganizationId &&
            building.Coord == actor.HexPosition);

    public static DemoCropCycle? ActiveCrop(WorldState world, string buildingId) =>
        world.HexMap?.DemoCrops?.Cycles.LastOrDefault(cycle => cycle.BuildingId == buildingId && cycle.HarvestId is null);

    internal static string? Validate(WorldState world, ActionIntent intent, CharacterState actor)
    {
        if (world.HexMap?.DemoCrops?.Rules is not { } rules || LocalPlot(world, actor) is not { } plot ||
            intent.TargetId != plot.Id || intent.DurationTicks != 0 || intent.MissionId is not null ||
            intent.OrganizationId is not null || !world.HexMap.Tiles.Any(tile => tile.Coord == plot.Coord &&
                tile.LocalOrganizationId == plot.OrganizationId))
            return "須在仍由己方組織管理的藥草田工作。";
        if (ValidateGround(world, plot.Coord) is { } ground) return ground;
        var active = ActiveCrop(world, plot.Id);
        if (intent.Kind == ActionKind.PlantDemoCrop)
            return intent.ResourceId != rules.Seed.Id || intent.Quantity != rules.SeedCost ||
                Inventory.Balance(world, actor.Id, rules.Seed.Id) < rules.SeedCost || active is not null
                ? "藥草田須空置且播種需要實際種苗。" : null;
        if (intent.ResourceId != rules.CropItem || intent.Quantity != rules.Yield ||
            active is null || world.Clock.Tick < active.MatureAt) return "藥草尚未成熟。";
        return InventoryCapacity.CanReceive(world, actor.Id, rules.CropItem, rules.Yield) ? null : "行囊已滿。";
    }

    internal static void Execute(WorldState world, ActionIntent intent)
    {
        var state = world.HexMap!.DemoCrops!;
        if (intent.Kind == ActionKind.PlantDemoCrop)
        {
            state.Cycles.Add(new(intent.Id, intent.TargetId, intent.ActorId, world.Clock.Tick,
                checked(world.Clock.Tick + GrowthTicks(world, state.Rules))));
            ActionExecutor.Transfer(world, intent, intent.ActorId, "consumed", PlantReason);
            ActionExecutor.Emit(world, intent.Id, PlantReason, intent.TargetId);
            return;
        }
        int index = state.Cycles.FindLastIndex(cycle => cycle.BuildingId == intent.TargetId && cycle.HarvestId is null);
        state.Cycles[index] = state.Cycles[index] with
        {
            HarvestId = intent.Id, HarvesterId = intent.ActorId, HarvestedAt = world.Clock.Tick
        };
        ActionExecutor.Transfer(world, intent, HarvestSource, intent.ActorId, HarvestReason);
        ActionExecutor.Emit(world, intent.Id, HarvestReason, intent.TargetId);
    }

    private static long GrowthTicks(WorldState world, DemoCropRules rules) =>
        (long)world.Time!.Rules.TicksPerDay * rules.GrowthDays;

    internal static HashSet<string> ValidateHistory(WorldState world, Func<ILookup<string, LedgerEntry>> loadLedger,
        IReadOnlySet<string> processed)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (world.HexMap?.DemoCrops is not { } state) return ids;
        var rules = state.Rules;
        ValidateRules(rules);
        var recipe = world.LifeSystem?.Recipes.SingleOrDefault(item => item.Id == rules.SeedPreparation.Id);
        var building = world.HexMap.BuildingDefinitions.SingleOrDefault(item => item.Id == rules.Plot.Id);
        if (world.Time is not { Rules.TicksPerDay: > 0 } time || state.Cycles is null ||
            !world.Items.Contains(rules.Seed) || !world.Items.Any(item => item.Id == rules.CropItem) ||
            recipe is null || recipe with { Inputs = null! } != rules.SeedPreparation with { Inputs = null! } ||
            !MatchInputs(recipe.Inputs, rules.SeedPreparation.Inputs) ||
            building is null || building with { Materials = null } != rules.Plot with { Materials = null } ||
            !MatchInputs(building.Materials, rules.Plot.Materials) ||
            time.Costs.GetValueOrDefault(ActionKind.PlantDemoCrop) != rules.PlantActionPoints ||
            time.Costs.GetValueOrDefault(ActionKind.HarvestDemoCrop) != rules.HarvestActionPoints)
            throw new InvalidDataException("Invalid crop rules, action costs or seed recipe.");
        if (state.Cycles.Count == 0) return ids;
        var backing = loadLedger();
        var actors = world.Characters.Select(actor => actor.Id).ToHashSet(StringComparer.Ordinal);
        var plots = world.HexMap.Buildings.Where(building => building.DefinitionId == rules.Plot.Id &&
            building.Status == BuildingStatus.Complete).ToDictionary(plot => plot.Id, StringComparer.Ordinal);
        var previous = new Dictionary<string, DemoCropCycle>(StringComparer.Ordinal);
        bool Payment(string id, string from, string to, string item, long quantity, long tick, string reason) =>
            ids.Add(id) && processed.Contains(id) && backing[id].Count() == 1 && backing[id].Any(row =>
                row.From == from && row.To == to && row.ResourceId == item && row.Quantity == quantity && row.Tick == tick && row.Reason == reason);
        foreach (var crop in state.Cycles)
        {
            if (crop is null || !plots.TryGetValue(crop.BuildingId, out var plot) || crop.PlantedAt < plot.DueTick ||
                crop.PlantedAt > world.Clock.Tick || crop.MatureAt != checked(crop.PlantedAt + GrowthTicks(world, rules)) ||
                previous.TryGetValue(crop.BuildingId, out var last) && (last.HarvestedAt is not { } closed || closed > crop.PlantedAt) ||
                !actors.Contains(crop.PlanterId) || !Payment(crop.PlantId, crop.PlanterId, "consumed", rules.Seed.Id,
                    rules.SeedCost, crop.PlantedAt, PlantReason))
                throw new InvalidDataException("Crop cycle lacks a completed plot or valid seed consumption.");
            if (crop.HarvestId is { } id)
            {
                if (crop.HarvestedAt is not { } tick || tick < crop.MatureAt || tick > world.Clock.Tick ||
                    crop.HarvesterId is not { } actor || !actors.Contains(actor) ||
                    !Payment(id, HarvestSource, actor, rules.CropItem, rules.Yield, tick, HarvestReason))
                    throw new InvalidDataException("Crop harvest is early, duplicated or unbacked.");
            }
            else if (crop.HarvestedAt is not null || crop.HarvesterId is not null)
                throw new InvalidDataException("An open crop cycle has harvest data.");
            previous[crop.BuildingId] = crop;
        }
        return ids;
    }

    private static void ValidateRules(DemoCropRules rules)
    {
        if (rules is not { Plot: { Id: DemoCropRules.PlotId, Service: DemoCropRules.PlotId, Materials.Count: > 0 } } ||
            rules.Seed is not { Id.Length: > 0 } || rules.SeedPreparation is not { Skill: LifeSkillKind.Pharmacy, Inputs.Count: > 0 } ||
            rules.SeedPreparation.Output != rules.Seed.Id || rules.Seed.Id == rules.CropItem ||
            rules.GrowthDays is < 1 or > 120 || rules.PlantActionPoints is < 1 or > 30 || rules.HarvestActionPoints is < 1 or > 30 ||
            rules.SeedCost is < 1 or > 100 || rules.Yield is < 1 or > 100 || !Enum.IsDefined(rules.MinimumWater) || rules.MinimumSpirit < 0)
             throw new InvalidDataException($"{DemoCropRules.ConfigurationPath}: invalid crop terrain, labor or recipe settings.");
    }

    private static bool MatchInputs(Dictionary<string, long>? left, Dictionary<string, long>? right) =>
        left is not null && right is not null && left.Count == right.Count &&
        left.All(row => row.Value > 0 && right.GetValueOrDefault(row.Key) == row.Value);
}
