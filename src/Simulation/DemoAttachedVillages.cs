using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class DemoAttachedVillages
{
    internal static void EnableFresh(WorldState world, GameConfiguration configuration)
    {
        var rules = configuration.Read<DemoAttachedVillageRules>(DemoAttachedVillageRules.ConfigurationPath);
        ValidateRules(rules);
        world.HexMap!.DemoAttachedVillages = new() { Rules = rules };
        world.HexMap.BuildingDefinitions.Add(rules.Building);
    }

    internal static string? ValidatePlacement(HexMapState map, string organization, HexCoord position)
    {
        if (map.DemoAttachedVillages is null || ParentSite(map, organization, position) is null)
            return "附屬凡人村落須設在己方既有據點三格內的合法用地。";
        if (map.Sites.Any(site => site.Anchor == position && site.OrganizationId != organization))
            return "附屬村落不得占用其他據點。";
        return null;
    }

    internal static void Complete(WorldState world, HexBuilding building)
    {
        if (building.DefinitionId != DemoAttachedVillageRules.BuildingId) return;
        var map = world.HexMap!;
        var parent = ParentSite(map, building.OrganizationId, building.Coord)
            ?? throw new InvalidOperationException("The attached village's parent site was unavailable at completion.");
        map.DemoAttachedVillages!.Villages.Add(new(building.Id, building.OrganizationId, parent.Id,
            building.Coord, world.Clock.Tick));
        ActionExecutor.Emit(world, building.Id, "AttachedVillageCompleted", parent.Id);
    }

    internal static void Validate(WorldState world)
    {
        if (world.HexMap is not { } map) return;
        var definition = map.BuildingDefinitions.SingleOrDefault(item => item.Id == DemoAttachedVillageRules.BuildingId);
        if (map.DemoAttachedVillages is not { } state)
        {
            if (definition is not null) throw new InvalidDataException("An attached village building has no rules.");
            return;
        }
        ValidateRules(state.Rules);
        var expected = state.Rules.Building;
        if (definition is null || definition with { Materials = null } != expected with { Materials = null } ||
            !CostsMatch(definition.Materials, expected.Materials) || state.Villages is null || state.Villages.Any(item => item is null) ||
            state.Villages.Select(item => item.BuildingId).Distinct(StringComparer.Ordinal).Count() != state.Villages.Count)
            throw new InvalidDataException("The attached village definition or identity is invalid.");
        var completed = map.Buildings.Where(building => building.DefinitionId == expected.Id && building.Status == BuildingStatus.Complete);
        foreach (var building in completed)
        {
            if (state.Villages.SingleOrDefault(item => item.BuildingId == building.Id) is not { } village ||
                village.ParentOrganizationId != building.OrganizationId || village.Position != building.Coord ||
                village.CompletedAtTick <= 0 || village.CompletedAtTick > world.Clock.Tick ||
                !map.Sites.Any(site => site.Id == village.ParentSiteId && site.OrganizationId == village.ParentOrganizationId &&
                    village.Position.DistanceTo(site.Anchor) <= HexTerritoryState.MaximumDistanceFromOriginalCenter) ||
                world.Events.Count(item => item.ActionId == village.BuildingId && item.Kind == "AttachedVillageCompleted" &&
                    item.Tick == village.CompletedAtTick && item.Detail == village.ParentSiteId) != 1)
                throw new InvalidDataException("A completed attached village has invalid ownership or missing construction.");
        }
        if (state.Villages.Count != completed.Count())
            throw new InvalidDataException("An attached village lacks its completed building.");
    }

    private static bool CostsMatch(Dictionary<string, long>? first, Dictionary<string, long>? second)
        => first is not null && second is not null && first.Count == second.Count && first.All(row => second.GetValueOrDefault(row.Key) == row.Value);

    private static SceneSite? ParentSite(HexMapState map, string organization, HexCoord position) =>
        map.Sites.Where(site => site.OrganizationId == organization &&
            position.DistanceTo(site.Anchor) <= HexTerritoryState.MaximumDistanceFromOriginalCenter)
            .OrderBy(site => position.DistanceTo(site.Anchor)).ThenBy(site => site.Id, StringComparer.Ordinal).FirstOrDefault();

    private static void ValidateRules(DemoAttachedVillageRules rules)
    {
        if (rules is not { Building: { Id: DemoAttachedVillageRules.BuildingId, Service: DemoAttachedVillageRules.BuildingId,
                Cost: > 0, Ticks: > 0, Materials.Count: > 0 }, PopulationCapacity: > 0 and <= 1000,
                RecruitmentSlotsPerPeriod: > 0 and <= 100 } || rules.RecruitmentSlotsPerPeriod > rules.PopulationCapacity)
            throw new InvalidDataException($"{DemoAttachedVillageRules.ConfigurationPath}: invalid building, housing or recruitment.");
    }
}
