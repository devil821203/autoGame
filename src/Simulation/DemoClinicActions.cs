using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoClinicActions
{
    internal const string OperatingReason = "ClinicOperatingSupplies";

    internal static void EnableFresh(WorldState world, GameConfiguration config)
    {
        var rules = config.Read<DemoClinicRules>(DemoClinicRules.ConfigurationPath);
        world.HexMap!.DemoClinic = rules;
        world.HexMap.BuildingDefinitions.Add(rules.Building);
        ValidateRules(world);
    }

    public static HexBuilding? AtPhysician(WorldState world, CharacterState provider)
    {
        if (world.HexMap is not { DemoClinic: not null } map || provider.TestProfession != TestProfession.Physician ||
            provider.OrganizationId is not { } owner || provider.HexPosition is not { } position)
            return null;
        return map.Buildings.FirstOrDefault(building => building.DefinitionId == DemoClinicRules.BuildingId &&
            building.Status == BuildingStatus.Complete && building.Coord == position && building.OrganizationId == owner &&
            map.Tiles.Any(tile => tile.Coord == position && tile.LocalOrganizationId == owner));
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
        return Inventory.Balance(world, clinic.OrganizationId, rules.OperatingItem) < rules.OperatingUnits
            ? "醫館營運材料不足。" : null;
    }

    internal static void Supply(WorldState world, ActionIntent intent)
    {
        if (intent.ClinicId is not { } id) return;
        var map = world.HexMap!;
        var clinic = map.Buildings.Single(building => building.Id == id);
        var rules = map.DemoClinic!;
        ActionExecutor.Transfer(world, intent with { ResourceId = rules.OperatingItem, Quantity = rules.OperatingUnits },
            clinic.OrganizationId, "consumed", OperatingReason);
    }

    internal static bool PaidOperatingCost(WorldState world, PaidServiceContract contract, IEnumerable<LedgerEntry> entries)
    {
        if (contract.ClinicId is not { } id) return !entries.Any(entry => entry.Reason == OperatingReason);
        if (world.HexMap?.DemoClinic is not { } rules || contract.ServiceId is not ("medical" or "severe-injury") ||
            world.HexMap.Buildings.SingleOrDefault(building => building.Id == id) is not { } clinic ||
            clinic.DefinitionId != rules.Building.Id || clinic.Status != BuildingStatus.Complete ||
            clinic.Coord != contract.Position || clinic.DueTick > contract.StartedTick)
            return false;
        var spending = entries.Where(entry => entry.Reason == OperatingReason).ToArray();
        return spending.Length == 1 && spending[0] is { } payment && payment.Tick == contract.StartedTick &&
            payment.From == clinic.OrganizationId && payment.To == "consumed" &&
            payment.ResourceId == rules.OperatingItem && payment.Quantity == rules.OperatingUnits;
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
            !world.Items.Any(item => item.Id == rules.OperatingItem) ||
            world.LifeSystem?.Work.Where(work => work.Service?.ClinicId is not null).GroupBy(work => work.Service!.ClinicId)
                .Any(clinic => clinic.Count() > rules.TreatmentSlots) == true)
            throw new InvalidDataException($"{DemoClinicRules.ConfigurationPath}: invalid clinic installation, capacity or supply.");
    }
}
