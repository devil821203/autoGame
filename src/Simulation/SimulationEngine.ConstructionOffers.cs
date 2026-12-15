using Cultivation.Domain;

namespace Cultivation.Simulation;

public sealed partial class SimulationEngine
{
    public void PreparePlayerCourtyard(string siteId)
    {
        lock (gate)
        {
            if (SceneSites.PlayerManagedSite(state) is { } site && site.Id == siteId && SceneSites.CanEnter(state, site))
                PrepareCourtyard(state, site);
        }
    }

    internal static void PrepareCourtyard(WorldState world, SceneSite site)
    {
        if (world.HexMap is not { DemoCourtyardRadius: { } radius } map ||
            map.LocalSites?.Any(layout => layout.SiteId == site.Id) == true) return;
        var cells = map.Tiles.Where(tile => site.Anchor.DistanceTo(tile.Coord) <= radius && HexNavigation.Passable(tile))
            .Select(tile => new LocalCell(tile.Coord.Q - site.Anchor.Q + radius, tile.Coord.R - site.Anchor.R + radius));
        var planner = new LocalConstruction(site.Id, cells, new(radius, radius));
        (map.LocalSites ??= []).Add(planner.Snapshot());
    }

    public bool WithdrawConstructionOffer(string siteId,string publisherId,string blueprintId)
    {
        lock(gate)
        {
            var map=state.HexMap;
            var site=map?.Sites.SingleOrDefault(s=>s.Id==siteId);
            if(site?.OrganizationId is not { } org || !state.Organizations.Any(o=>o.Id==org && o.LeaderId==publisherId) ||
                !state.Characters.Any(c=>c.Id==publisherId && c.OrganizationId==org && c.Health>0) ||
                map!.ConstructionOffers?.Any(o=>o.SiteId==siteId && o.Offer.Blueprint.Id==blueprintId)!=true) return false;
            var updated=WorldCodec.Clone(state);
            Inventory.BeginFrame(updated);
            updated.HexMap!.ConstructionOffers!.RemoveAll(o=>o.SiteId==siteId && o.Offer.Blueprint.Id==blueprintId);
            SectDuties.ReleaseUnusedConstructionFunds(updated,org);
            SectDuties.RequestConstructionMaterials(updated,org);
            if(updated.Time?.IndependentMissionExpiryEvents==true)
                MissionExpiryEvents.Sync(updated,new EventScheduler(updated.Time.DiscreteEvents!));
            ActionExecutor.Emit(updated,blueprintId,"ConstructionOfferWithdrawn",siteId);
            EventDecisions.Request(updated,publisherId,DecisionTrigger.StateChanged);
            state=updated;
            return true;
        }
    }

    public bool PublishConstructionOffer(string siteId, string publisherId, LocalConstructionOffer offer)
        => PublishConstructionOffers(siteId,publisherId,[offer]);

    public bool PublishConstructionOffers(string siteId,string publisherId,IReadOnlyList<LocalConstructionOffer> offers)
    {
        lock (gate)
        {
            var map = state.HexMap;
            var site = map?.Sites.SingleOrDefault(s => s.Id == siteId);
            var layout = map?.LocalSites?.SingleOrDefault(s => s.SiteId == siteId);
            if (offers.Count==0 || map is null || site?.OrganizationId is not { } organization || layout is null ||
                !state.Organizations.Any(o => o.Id == organization && o.LeaderId == publisherId) ||
                !state.Characters.Any(c => c.Id == publisherId && c.OrganizationId == organization && c.Health > 0))
                return false;
            var planner=new LocalConstruction(state,layout);
            var planned=map.ConstructionOffers?.Where(o=>o.SiteId==siteId).Select(o=>o.Offer.Blueprint).ToList() ?? [];
            var ids=map.ConstructionOffers?.Select(o=>o.Offer.Blueprint.Id).ToHashSet(StringComparer.Ordinal) ?? [];
            var reserved=map.ConstructionOffers?.Select(o=>o.Offer.Blueprint.Worksite).ToHashSet() ?? [];
            var batch=new List<SiteConstructionOffer>();
            foreach(var offer in offers)
            {
                var blueprint=offer.Blueprint with {Footprint=Array.AsReadOnly(offer.Blueprint.Footprint.ToArray())};
                if(!double.IsFinite(offer.ExpectedBenefit) || state.ProcessedIntentIds.Contains(blueprint.Id) ||
                    !ids.Add(blueprint.Id) || !reserved.Add(blueprint.Worksite) ||
                    map.Buildings.Any(b=>b.Coord==blueprint.Worksite && b.Status!=BuildingStatus.Cancelled) ||
                    !map.Tiles.Any(t=>t.Coord==blueprint.Worksite && t.LocalOrganizationId==organization && HexNavigation.Passable(t)) ||
                    !map.BuildingDefinitions.Any(d => d.Id == blueprint.DefinitionId &&
                        d.AllowsOrganization(state.Organizations.First(o => o.Id == organization).Kind)) ||
                    blueprint.DefinitionId == DemoAttachedVillageRules.BuildingId &&
                        DemoAttachedVillages.ValidatePlacement(map, organization, blueprint.Worksite) is not null ||
                    planner.Preview(state,blueprint,planned) is not null) return false;
                planned.Add(blueprint);
                batch.Add(new(siteId,offer with {Blueprint=blueprint}));
            }
            var updated=WorldCodec.Clone(state);
            Inventory.BeginFrame(updated);
            updated.HexMap!.ConstructionOffers ??= [];
            updated.HexMap.ConstructionOffers.AddRange(batch);
            SectDuties.RequestConstructionMaterials(updated,organization);
            if(updated.Time?.IndependentMissionExpiryEvents==true)
                MissionExpiryEvents.Sync(updated,new EventScheduler(updated.Time.DiscreteEvents!));
            EventDecisions.Request(updated,publisherId,DecisionTrigger.StateChanged);
            state=updated;
            return true;
        }
    }
}
