using Cultivation.Domain;

namespace Cultivation.Simulation;

public sealed partial class SimulationEngine
{
    public bool PublishConstructionOffer(string siteId, string publisherId, LocalConstructionOffer offer)
    {
        lock (gate)
        {
            var map = state.HexMap;
            var site = map?.Sites.SingleOrDefault(s => s.Id == siteId);
            var layout = map?.LocalSites?.SingleOrDefault(s => s.SiteId == siteId);
            var blueprint = offer.Blueprint;
            if (map is null || site?.OrganizationId is not { } organization || layout is null ||
                !state.Organizations.Any(o => o.Id == organization && o.LeaderId == publisherId) ||
                !state.Characters.Any(c => c.Id == publisherId && c.OrganizationId == organization && c.Health > 0) ||
                !double.IsFinite(offer.ExpectedBenefit) || state.ProcessedIntentIds.Contains(blueprint.Id) ||
                map.ConstructionOffers?.Any(o => o.Offer.Blueprint.Id == blueprint.Id) == true ||
                !map.Tiles.Any(t => t.Coord == blueprint.Worksite && t.LocalOrganizationId == organization &&
                    HexNavigation.Passable(t)) ||
                !map.BuildingDefinitions.Any(d => d.Id == blueprint.DefinitionId) ||
                new LocalConstruction(state, layout).Preview(state, blueprint) is not null)
                return false;
            map.ConstructionOffers ??= [];
            var saved = blueprint with { Footprint = Array.AsReadOnly(blueprint.Footprint.ToArray()) };
            map.ConstructionOffers.Add(new(siteId, offer with { Blueprint = saved }));
            EventDecisions.Request(state, publisherId, DecisionTrigger.StateChanged);
            return true;
        }
    }
}
