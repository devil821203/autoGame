using Cultivation.Domain;

namespace Cultivation.Presentation;

internal static class PlayerKnowledge
{
    internal static IEnumerable<SettlementState> Settlements(WorldState world)
    {
        if (world.HexMap is not { } map) return [];
        var player = world.Characters.Single(c => c.Id == world.ControlledCharacterId);
        var sites = map.Sites.Where(site => SceneSites.IsAt(map, player, site.Anchor))
            .Select(site => site.Id).ToHashSet(StringComparer.Ordinal);
        var managed = world.Organizations.Where(org => org.LeaderId == player.Id)
            .Select(org => org.Id).ToHashSet(StringComparer.Ordinal);
        return world.Settlements.Where(s => sites.Contains(s.SiteId) || managed.Contains(s.OrganizationId));
    }
}
