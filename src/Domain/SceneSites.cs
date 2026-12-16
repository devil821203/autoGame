namespace Cultivation.Domain;

public enum SiteKind { Sect = 1, Gang = 2, Stronghold = 3, Village = 4, Town = 5, City = 6, MerchantGuild = 7, School = 8, Clan = 9 }
public sealed record SiteSlot(string Id, int RequiredLevel);
// Persistent scene identity and layout metadata. No duplicate inventories or residents.
public sealed record SceneSite(string Id, string Name, SiteKind Kind, HexCoord Anchor,
    string MainBuilding, int MainLevel, List<SiteSlot> Slots, string? OrganizationId = null);

public static class SceneSites
{
    public const int MinimumIndependentCenterDistance = 3;

    public static OrganizationKind? OrganizationType(SiteKind site) => site switch
    {
        SiteKind.Sect => OrganizationKind.Sect,
        SiteKind.Gang => OrganizationKind.Gang,
        SiteKind.Stronghold => OrganizationKind.Stronghold,
        SiteKind.MerchantGuild => OrganizationKind.MerchantGuild,
        SiteKind.School => OrganizationKind.School,
        SiteKind.Clan => OrganizationKind.Clan,
        _ => null
    };

    public static bool AllowsIndependentCenter(HexCoord center, IEnumerable<HexCoord> existingCenters) =>
        existingCenters.All(existing => existing.DistanceTo(center) >= MinimumIndependentCenterDistance);

    public static IEnumerable<SceneSite> At(WorldState w, HexCoord coord) => w.HexMap?.Sites.Where(s => s.Anchor == coord) ?? [];
    public static SceneSite? PlayerManagedSite(WorldState world)
    {
        var actor = world.Characters.Single(character => character.Id == world.ControlledCharacterId);
        if (actor is not { Health: > 0, OrganizationId: { } organization } ||
            !world.Organizations.Any(owner => owner.Id == organization && owner.LeaderId == actor.Id)) return null;
        return world.HexMap?.Sites.Where(site => site.OrganizationId == organization)
            .OrderBy(site => site.Id, StringComparer.Ordinal).FirstOrDefault();
    }

    public static bool ShowsDedicatedScene(WorldState world, string siteId) =>
        world.DemoAttributes is null || PlayerManagedSite(world)?.Id == siteId;

    public static bool IsAt(HexMapState map, CharacterState actor, HexCoord anchor) =>
        (map.Regional is null ? actor.RegionId == "valley" : RegionGeometry.At(map,anchor)?.Id == actor.RegionId) &&
        HexNavigation.Position(map,actor) == anchor;
    public static bool CanEnter(WorldState w, SceneSite site)
    {
        if (w.HexMap is not { } map || map.Sites.SingleOrDefault(s => s.Id == site.Id) is not { } actual) return false;
        var player = w.Characters.Single(c => c.Id == w.ControlledCharacterId);
        return IsAt(map,player,actual.Anchor) &&
            !w.Scheduled.Any(t => t.Intent.ActorId == player.Id && t.Intent.Kind == ActionKind.Travel);
    }
}
