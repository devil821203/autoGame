using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoClinicActions
{
    internal const string OperatingReason = "ClinicOperatingSupplies";
    internal const string PrivateBuildReason = "PrivateClinicConstruction";
    public sealed record Facility(string Id, string OwnerId, HexCoord Position, long CompletedTick, string? SettlementId);

    internal static void EnableFresh(WorldState world, GameConfiguration config)
    {
        var rules = config.Read<DemoClinicRules>(DemoClinicRules.ConfigurationPath);
        world.HexMap!.DemoClinic = rules;
        world.HexMap.BuildingDefinitions.Add(rules.Building);
        if (rules.EnablePrivateClinics)
            world.Time!.Costs[ActionKind.OpenPrivateClinic] = checked((int)rules.Building.Ticks);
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
        if (rules.EnablePrivateClinics && map.PrivateClinics?.SingleOrDefault(clinic =>
                clinic.DoctorId == provider.Id && clinic.Position == position) is { } personal &&
            map.DemoAttachedVillages?.Villages.Any(village => village.BuildingId == personal.VillageId &&
                provider.Stamina?.HomeLocationId == village.ResidenceId()) == true)
            return new(personal.Id, provider.Id, personal.Position, personal.OpenedAtTick, null);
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

    internal static string? ValidateOpening(WorldState world, ActionIntent intent, CharacterState doctor)
    {
        if (world.HexMap?.DemoClinic is not { EnablePrivateClinics: true } rules ||
            doctor.TestProfession != TestProfession.Physician || DemoAttachedVillages.LocalVillage(world, doctor) is not { } room ||
            doctor.Stamina?.HomeLocationId != room.ResidenceId() || room.BuildingId != intent.TargetId ||
            intent.Quantity != 1 || intent.ResourceId != "clinic" || intent.DurationTicks != 0 ||
            intent.MissionId is not null || intent.OrganizationId is not null)
            return "須由現地持有合法床位的醫師設立私人診間。";
        if (world.HexMap.PrivateClinics?.Any(clinic => clinic.DoctorId == doctor.Id) == true)
            return "此醫師已有登記的私人診間。";
        return PrivateCosts(rules).Any(item => Inventory.Balance(world, doctor.Id, item.Key) < item.Value)
            ? "醫師的設備建置費用或材料不足。" : null;
    }

    internal static void OpenPrivate(WorldState world, ActionIntent intent)
    {
        var doctor = world.Characters.Single(actor => actor.Id == intent.ActorId);
        var room = DemoAttachedVillages.LocalVillage(world, doctor)!;
        var map = world.HexMap!;
        (map.PrivateClinics ??= []).Add(new(intent.Id, doctor.Id, room.BuildingId, room.Position, world.Clock.Tick, world.NextSequence));
        foreach (var item in PrivateCosts(map.DemoClinic!))
            ActionExecutor.Transfer(world, intent with { ResourceId = item.Key, Quantity = item.Value },
                doctor.Id, "consumed", PrivateBuildReason);
        ActionExecutor.Emit(world, intent.Id, "PrivateClinicOpened", room.BuildingId);
    }

    private static IEnumerable<KeyValuePair<string, long>> PrivateCosts(DemoClinicRules rules) =>
        rules.Building.Materials!.Prepend(new("spirit-stone", rules.Building.Cost));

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
        if (world.HexMap?.PrivateClinics?.SingleOrDefault(item => item.Id == id) is { } personal)
            return new(personal.Id, personal.DoctorId, personal.Position, personal.OpenedAtTick, null);
        if (world.HexMap?.DemoClinic?.EnableSettlementClinics == true &&
            world.SettlementConstruction.SingleOrDefault(item => item.BuildingId == id && item.Kind == SettlementBuildingKind.Clinic) is { } receipt &&
            world.Settlements.SingleOrDefault(town => town.Id == receipt.SettlementId && town.OrganizationId == receipt.SponsorId) is { } town)
            return new(id, town.OrganizationId, receipt.Position, receipt.Tick, town.Id);
        return null;
    }

    internal static void ValidatePrivate(WorldState world, Func<ILookup<string, LedgerEntry>> loadLedger,
        IReadOnlySet<string> processed)
    {
        if (world.HexMap?.PrivateClinics is not { } clinics) return;
        if (world.HexMap.DemoClinic is not { EnablePrivateClinics: true } rules ||
            world.HexMap.DemoAttachedVillages is not { } housing || clinics.Any(clinic => clinic is null) ||
            clinics.Select(clinic => clinic.Id).Distinct(StringComparer.Ordinal).Count() != clinics.Count ||
            clinics.Select(clinic => clinic.DoctorId).Distinct(StringComparer.Ordinal).Count() != clinics.Count)
            throw new InvalidDataException("Invalid private clinic registry or ownership.");
        if (clinics.Count == 0) return;
        var ledger = loadLedger();
        var homes = DemoAttachedVillages.ResidenceHistory(world);
        var costs = PrivateCosts(rules).ToArray();
        foreach (var clinic in clinics)
        {
            if (!processed.Contains(clinic.Id) || clinic.OpenedAtTick < 0 || clinic.OpenedAtTick > world.Clock.Tick ||
                clinic.Sequence <= 0 || clinic.Sequence >= world.NextSequence ||
                !world.Characters.Any(actor => actor.Id == clinic.DoctorId && actor.TestProfession == TestProfession.Physician) ||
                housing.Villages.SingleOrDefault(room => room.BuildingId == clinic.VillageId && room.Position == clinic.Position) is not { } village ||
                village.CompletedAtTick > clinic.OpenedAtTick ||
                homes[clinic.DoctorId].LastOrDefault(change => change.Sequence < clinic.Sequence).Home != village.ResidenceId())
                throw new InvalidDataException("Private clinic lacks its licensed doctor or occupied residence.");
            var payments = ledger[clinic.Id].Where(entry => entry.Reason == PrivateBuildReason).ToArray();
            if (payments.Length != costs.Length || costs.Any(item => payments.Count(entry => entry.From == clinic.DoctorId &&
                    entry.To == "consumed" && entry.Tick == clinic.OpenedAtTick && entry.Sequence >= clinic.Sequence &&
                    entry.ResourceId == item.Key && entry.Quantity == item.Value) != 1))
                throw new InvalidDataException("Private clinic lacks its actual opening assets.");
        }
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
            rules.EnablePrivateClinics && (rules.Building.Materials.ContainsKey("spirit-stone") ||
                world.Time?.Costs.GetValueOrDefault(ActionKind.OpenPrivateClinic) != rules.Building.Ticks) ||
            !world.Items.Any(item => item.Id == rules.OperatingItem) ||
            world.LifeSystem?.Work.Where(work => work.Service?.ClinicId is not null).GroupBy(work => work.Service!.ClinicId)
                .Any(clinic => clinic.Count() > rules.TreatmentSlots) == true)
            throw new InvalidDataException($"{DemoClinicRules.ConfigurationPath}: invalid clinic installation, capacity or supply.");
    }
}
