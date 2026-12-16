using Cultivation.Domain;
using System.Text.Json;

namespace Cultivation.Simulation;

public static class DemoAttachedVillages
{
    private const string ResidenceEvent = "AttachedVillageResidenceChanged";
    internal const string HiredResidenceEvent = "LaborHousedInAttachedVillage";
    private sealed record ResidenceChange(string ActorId, string? ResidenceId);

    public static DemoAttachedVillage? LocalVillage(WorldState world, CharacterState actor) =>
        world.HexMap?.DemoAttachedVillages?.Villages.FirstOrDefault(village => village.Position == actor.HexPosition &&
            (CanLiveAt(world, actor, village) || actor.Stamina?.HomeLocationId == village.ResidenceId()));

    private static bool CanLiveAt(WorldState world, CharacterState actor, DemoAttachedVillage village) =>
        village.ParentOrganizationId == actor.OrganizationId || actor.OrganizationId is null &&
        actor.MonsterKind == MonsterKind.None && world.OrganizationPolicies.Any(policy =>
            policy.OrganizationId == village.ParentOrganizationId && policy.OpenApplications && actor.Reputation >= policy.MinimumReputation);

    public static int Residents(WorldState world, DemoAttachedVillage village) =>
        village.NamedResidents(world) + village.HiredResidents(world);

    internal static DemoAttachedVillage? AvailableWorkerResidence(WorldState world, string organization, HexCoord origin)
    {
        if (world.HexMap?.DemoAttachedVillages is not { Rules.HouseHiredWorkers: true } state) return null;
        return state.Villages.Where(village => village.ParentOrganizationId == organization &&
                Residents(world, village) < state.Rules.PopulationCapacity)
            .OrderBy(village => village.Position.DistanceTo(origin)).ThenBy(village => village.BuildingId, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    internal static string? ValidateResidence(WorldState world, ActionIntent intent, CharacterState actor)
    {
        if (world.HexMap?.DemoAttachedVillages is not { } state || LocalVillage(world, actor) is not { } village ||
            actor.Stamina is not { } stamina || intent.TargetId != village.BuildingId ||
            intent.ResourceId != "housing" || intent.Quantity is < 0 or > 1 || intent.MissionId is not null ||
            intent.OrganizationId is not null || intent.DurationTicks != 0)
            return "須親自抵達可居住的附屬村落。";
        bool movingOut = intent.Quantity == 0;
        if (movingOut) return stamina.HomeLocationId == village.ResidenceId() ? null : "此處無本人住所。";
        if (!CanLiveAt(world, actor, village) || stamina.HomeLocationId == village.ResidenceId() ||
            Residents(world, village) >= state.Rules.PopulationCapacity)
            return "附屬村落未開放入住、床位已滿，或本人已入住。";
        return null;
    }

    internal static DemoAttachedVillage? RecruitmentVillage(WorldState world, CharacterState candidate, string? organization) =>
        candidate.Stamina?.HomeLocationId is { } home && IsAttachedHome(home)
            ? world.HexMap?.DemoAttachedVillages?.Villages.SingleOrDefault(village =>
                village.ParentOrganizationId == organization && village.ResidenceId() == home)
            : null;

    internal static string? ValidateRecruitment(WorldState world, DemoAttachedVillage village, CharacterState leader,
        CharacterState candidate, bool opening)
    {
        if (leader.HexPosition != village.Position || candidate.HexPosition != village.Position ||
            candidate.Stamina?.HomeLocationId != village.ResidenceId() || !CanLiveAt(world, candidate, village) ||
            world.DemoVillageRecruitment is null || world.Time is null ||
            world.SettlementDailyEconomy?.Ages is not { } ageRules || DemoBreakthroughActions.Life(world, candidate) is not { } life ||
            !SettlementDemographics.IsWorkingAge(ageRules, life.Age))
            return "須由首領親赴附屬村落，邀請符合資格且已入住的凡人。";
        long window = RecruitmentWindow(world, world.Clock.Tick);
        if (opening && RecruitmentSlots(world, village, window) <= 0)
            return "當期附屬村落招募名額已用畢。";
        return null;
    }

    internal static long RecruitmentWindow(WorldState world, long tick) =>
        tick / ((long)world.DemoVillageRecruitment!.Rules.DaysPerWindow * world.Time!.Rules.TicksPerDay);

    public static int RecruitmentSlots(WorldState world, DemoAttachedVillage village) =>
        world.DemoVillageRecruitment is not null && world.Time is not null
            ? RecruitmentSlots(world, village, RecruitmentWindow(world, world.Clock.Tick)) : 0;

    private static int RecruitmentSlots(WorldState world, DemoAttachedVillage village, long window) =>
        Math.Max(0, (world.HexMap?.DemoAttachedVillages?.Rules.RecruitmentSlotsPerPeriod ?? 0) -
            world.SocialOffers.Count(offer => offer.AttachedRecruitment is { } period &&
                period.VillageId == village.BuildingId && period.Window == window));

    internal static ActionIntent? AvailableResidence(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (world.StaminaRules is not { } stamina || actor.Stamina is not { HomeLocationId: null, Resting: false } current ||
            current.Current > stamina.FatigueThreshold || LocalVillage(world, actor) is not { } village) return null;
        var intent = new ActionIntent($"attached-housing:{actor.Id}:{world.Clock.Tick}", actor.Id, village.BuildingId,
            "housing", 1, 0, source, ActionKind.ChangeAttachedResidence);
        return ValidateResidence(world, intent, actor) is null ? intent : null;
    }

    internal static void ChangeResidence(WorldState world, ActionIntent intent)
    {
        int index = world.Characters.FindIndex(actor => actor.Id == intent.ActorId);
        var actor = world.Characters[index];
        string? home = intent.Quantity == 0 ? null : LocalVillage(world, actor)!.ResidenceId();
        world.Characters[index] = actor with { Stamina = actor.Stamina! with { HomeLocationId = home, HasBed = home is not null } };
        ActionExecutor.Emit(world, intent.Id, ResidenceEvent, JsonSerializer.Serialize(new ResidenceChange(actor.Id, home)));
    }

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
        var residents = world.Characters.Where(actor => IsAttachedHome(actor.Stamina?.HomeLocationId)).ToArray();
        if (map.DemoAttachedVillages is not { } state)
        {
            if (definition is not null || residents.Length > 0 || world.SocialOffers.Any(offer => offer.AttachedRecruitment is not null))
                throw new InvalidDataException("An attached village building, residence or recruitment offer has no rules.");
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
        var offers = world.SocialOffers.Where(offer => offer.AttachedRecruitment is not null).ToArray();
        if (offers.Any(offer => offer.AttachedRecruitment is { } origin &&
                (world.DemoVillageRecruitment is null || world.Time is null || offer.Kind != SocialOfferKind.Recruitment ||
                 origin.OfferedAtTick < 0 || origin.OfferedAtTick > world.Clock.Tick ||
                 origin.OfferedAtTick >= offer.ExpiresTick || origin.Window != RecruitmentWindow(world, origin.OfferedAtTick) ||
                 !state.Villages.Any(village => village.BuildingId == origin.VillageId && village.ParentOrganizationId == offer.OrganizationId &&
                     village.CompletedAtTick <= origin.OfferedAtTick) || !world.ProcessedIntentIds.Contains(offer.Id))) ||
            offers.GroupBy(offer => (offer.AttachedRecruitment!.VillageId, offer.AttachedRecruitment.Window))
                .Any(group => group.Count() > state.Rules.RecruitmentSlotsPerPeriod))
            throw new InvalidDataException("Invalid attached village recruitment or period quota.");
        if (state.Villages.Count == 0 && residents.Length == 0) return;
        var homes = state.Villages.ToDictionary(village => village.ResidenceId(), StringComparer.Ordinal);
        var changes = new Dictionary<string, ResidenceChange>(StringComparer.Ordinal);
        foreach (var item in world.Events.Where(item => item.Kind == ResidenceEvent))
        {
            var change = ReadResidence(item.Detail);
            if (change is null || item.Tick < 0 || item.Tick > world.Clock.Tick ||
                !world.ProcessedIntentIds.Contains(item.ActionId) ||
                !world.Characters.Any(actor => actor.Id == change.ActorId) ||
                change.ResidenceId is { } home && !homes.ContainsKey(home))
                throw new InvalidDataException("Invalid attached village residence event.");
            changes[change.ActorId] = change;
        }
        if (residents.Any(actor => actor.Stamina is not { HasBed: true, HomeLocationId: { } home } || !homes.ContainsKey(home) ||
                changes.GetValueOrDefault(actor.Id)?.ResidenceId != home) ||
            changes.Values.Any(change => change.ResidenceId is not null && !residents.Any(actor =>
                actor.Id == change.ActorId && actor.Stamina?.HomeLocationId == change.ResidenceId)) ||
            state.Villages.Any(village => Residents(world, village) > state.Rules.PopulationCapacity))
            throw new InvalidDataException("Invalid attached village residence or housing capacity.");
    }

    private static bool IsAttachedHome(string? id) => id?.StartsWith(DemoAttachedVillage.ResidencePrefix, StringComparison.Ordinal) == true;

    private static ResidenceChange? ReadResidence(string detail)
    {
        try { return JsonSerializer.Deserialize<ResidenceChange>(detail); }
        catch (JsonException) { return null; }
    }

    internal static ILookup<string, (long Sequence, string? Home)> ResidenceHistory(WorldState world) =>
        world.Events.Where(item => item.Kind == ResidenceEvent)
            .Select(item => (item.Sequence, Change: ReadResidence(item.Detail)))
            .Where(item => item.Change is not null).OrderBy(item => item.Sequence)
            .ToLookup(item => item.Change!.ActorId, item => (item.Sequence, item.Change!.ResidenceId), StringComparer.Ordinal);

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
                RecruitmentSlotsPerPeriod: > 0 and <= 100, PrivateStorageCapacity: >= 0 and <= 1000 } ||
                rules.RecruitmentSlotsPerPeriod > rules.PopulationCapacity)
            throw new InvalidDataException($"{DemoAttachedVillageRules.ConfigurationPath}: invalid building, housing or recruitment.");
    }
}
