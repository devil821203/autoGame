using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoClinicActions
{
    internal const string OperatingReason = "ClinicOperatingSupplies";
    public sealed record Facility(string Id, string OwnerId, HexCoord Position, long CompletedTick, string? SettlementId);

    internal static void EnableFresh(WorldState world, GameConfiguration config)
    {
        var rules = config.Read<DemoClinicRules>(DemoClinicRules.ConfigurationPath);
        world.HexMap!.DemoClinic = rules;
        world.HexMap.BuildingDefinitions.Add(rules.Building);
        if (rules.EnableSettlementClinics)
        {
            world.SettlementBuildingRules!.Add(new(SettlementBuildingKind.Clinic, SettlementTerrainRequirement.Land, RequiresEmployees: false));
            world.SettlementConstructionRules!.Add(new(SettlementBuildingKind.Clinic, rules.Building.Cost,
                rules.Building.Materials?.GetValueOrDefault("wood") ?? 0));
        }
        ValidateRules(world);
    }

    public static Facility? AtPhysician(WorldState world, CharacterState provider)
    {
        if (world.HexMap is not { DemoClinic: { } rules } map || provider.TestProfession != TestProfession.Physician ||
            provider.HexPosition is not { } position)
            return null;
        if (provider.OrganizationId is { } owner && map.Buildings.FirstOrDefault(building => building.DefinitionId == DemoClinicRules.BuildingId &&
                building.Status == BuildingStatus.Complete && building.Coord == position && building.OrganizationId == owner) is { } clinic &&
            map.Tiles.Any(tile => tile.Coord == position && tile.LocalOrganizationId == owner))
            return new(clinic.Id, owner, clinic.Coord, clinic.DueTick, null);
        if (!rules.EnableSettlementClinics) return null;
        foreach (var town in world.Settlements)
        {
            var building = town.Buildings.FirstOrDefault(item => item.Kind == SettlementBuildingKind.Clinic && item.Position == position);
            if (building is null || !SettlementMaintenance.IsUsable(world, building)) continue;
            if (world.SettlementConstruction.SingleOrDefault(item => item.BuildingId == building.Id && item.SponsorId == town.OrganizationId) is { } receipt)
                return new(building.Id, town.OrganizationId, building.Position, receipt.Tick, town.Id);
        }
        return null;
    }

    public static int InTreatment(WorldState world, string clinicId) =>
        world.LifeSystem?.Work.Count(work => work.Service?.ClinicId == clinicId) ?? 0;

    internal static string? Validate(WorldState world, ActionIntent intent, CharacterState provider)
    {
        if (intent.ClinicId is not { } id) return null;
        if (intent.ResourceId is not ("medical" or "severe-injury") ||
            world.HexMap?.DemoClinic is not { } rules || AtPhysician(world, provider) is not { } clinic || clinic.Id != id)
            return "醫館須完工且由現地有資格的醫師執業。";
        if (InTreatment(world, id) >= rules.TreatmentSlots) return "醫館療程床位已滿。";
        long supplies = clinic.SettlementId is { } settlement
            ? SettlementDailyEconomy.Available(world, world.Settlements.Single(town => town.Id == settlement), clinic.OwnerId, rules.OperatingItem)
            : Inventory.Balance(world, clinic.OwnerId, rules.OperatingItem);
        return supplies < rules.OperatingUnits
            ? "醫館營運材料不足。" : null;
    }

    internal static void Supply(WorldState world, ActionIntent intent)
    {
        if (intent.ClinicId is not { } id) return;
        var map = world.HexMap!;
        var clinic = FindFacility(world, id) ?? throw new InvalidOperationException("Validated clinic disappeared before service.");
        var rules = map.DemoClinic!;
        ActionExecutor.Transfer(world, intent with { ResourceId = rules.OperatingItem, Quantity = rules.OperatingUnits },
            clinic.OwnerId, "consumed", OperatingReason);
    }

    internal static bool PaidOperatingCost(WorldState world, PaidServiceContract contract, IEnumerable<LedgerEntry> entries)
    {
        if (contract.ClinicId is not { } id) return !entries.Any(entry => entry.Reason == OperatingReason);
        if (world.HexMap?.DemoClinic is not { } rules || contract.ServiceId is not ("medical" or "severe-injury") ||
            FindFacility(world, id) is not { } clinic || clinic.Position != contract.Position || clinic.CompletedTick > contract.StartedTick)
            return false;
        var spending = entries.Where(entry => entry.Reason == OperatingReason).ToArray();
        return spending.Length == 1 && spending[0] is { } payment && payment.Tick == contract.StartedTick &&
            payment.From == clinic.OwnerId && payment.To == "consumed" &&
            payment.ResourceId == rules.OperatingItem && payment.Quantity == rules.OperatingUnits;
    }

    private static Facility? FindFacility(WorldState world, string id)
    {
        if (world.HexMap?.Buildings.SingleOrDefault(building => building.Id == id && building.DefinitionId == DemoClinicRules.BuildingId &&
                building.Status == BuildingStatus.Complete) is { } clinic)
            return new(clinic.Id, clinic.OrganizationId, clinic.Coord, clinic.DueTick, null);
        if (world.HexMap?.DemoClinic?.EnableSettlementClinics == true &&
            world.SettlementConstruction.SingleOrDefault(item => item.BuildingId == id && item.Kind == SettlementBuildingKind.Clinic) is { } receipt &&
            world.Settlements.SingleOrDefault(town => town.Id == receipt.SettlementId && town.OrganizationId == receipt.SponsorId) is { } town)
            return new(id, town.OrganizationId, receipt.Position, receipt.Tick, town.Id);
        return null;
    }

    internal static void ValidateRules(WorldState world)
    {
        if (world.HexMap?.DemoClinic is not { } rules) return;
        var definition = world.HexMap.BuildingDefinitions.SingleOrDefault(building => building.Id == DemoClinicRules.BuildingId);
        if (rules.Building is not { Id: DemoClinicRules.BuildingId, Service: DemoClinicRules.BuildingId, Materials.Count: > 0 } ||
            definition is null || definition with { Materials = null } != rules.Building with { Materials = null } ||
            definition.Materials is not { } materials || materials.Count != rules.Building.Materials.Count ||
            materials.Any(item => item.Value <= 0 || rules.Building.Materials.GetValueOrDefault(item.Key) != item.Value) ||
            rules.TreatmentSlots is < 1 or > 30 || rules.OperatingUnits is < 1 or > 100 ||
            rules.EnableSettlementClinics && (rules.Building.Materials.GetValueOrDefault("wood") <= 0 ||
                world.SettlementConstructionRules?.SingleOrDefault(item => item.Kind == SettlementBuildingKind.Clinic) is not { } publicCost ||
                publicCost.Stones != rules.Building.Cost || publicCost.Wood != rules.Building.Materials["wood"]) ||
            !world.Items.Any(item => item.Id == rules.OperatingItem) ||
            world.LifeSystem?.Work.Where(work => work.Service?.ClinicId is not null).GroupBy(work => work.Service!.ClinicId)
                .Any(clinic => clinic.Count() > rules.TreatmentSlots) == true)
            throw new InvalidDataException($"{DemoClinicRules.ConfigurationPath}: invalid clinic installation, capacity or supply.");
    }
}
