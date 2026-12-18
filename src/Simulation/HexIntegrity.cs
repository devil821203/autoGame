using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class HexIntegrity
{
    internal static void Validate(WorldState w, IReadOnlySet<string> processedIntents)
    {
        var map = w.HexMap!;
        var tilesByCell = new Dictionary<HexCoord, HexTile>(map.Tiles.Count);
        var places = new Dictionary<string, HexTile>(StringComparer.Ordinal);
        var organizations = w.Organizations.Select(org => org.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var tile in map.Tiles)
        {
            if (!tilesByCell.TryAdd(tile.Coord, tile) || !Enum.IsDefined(tile.Terrain) ||
                map.Regional?.Frontier is null && (tile.Coord.Q is < -128 or > 128 || tile.Coord.R is < -128 or > 128) ||
                tile.LocalOrganizationId is not null && !organizations.Contains(tile.LocalOrganizationId))
                throw new InvalidDataException("Invalid hex territory");
            if (tile.PlaceId is { } place && !places.TryAdd(place, tile))
                throw new InvalidDataException("Invalid hex map or movement rules");
        }
        if (map.Ecology is { } ecology)
        {
            _ = new HexEcology(ecology);
            if (ecology.Populations.Any(p => !tilesByCell.ContainsKey(p.Cell)) ||
                ecology.Individuals.Any(m => !tilesByCell.ContainsKey(m.Cell)))
                throw new InvalidDataException("Ecology references a missing cell.");
        }
        if (map.EcologyCombatants is { } combatants && (map.Ecology is null ||
            combatants.Any(pair => !w.Characters.Any(c => c.Id == pair.Key && c.Hostile) ||
                !map.Ecology.Populations.Any(population => population.Id == pair.Value))))
            throw new InvalidDataException("Invalid ecology combatant binding.");
        if (map.NodeHistory is { } history)
        {
            _ = new HexWorldNodes(history);
            if (history.Any(node => node.CreatedAt > w.Clock.Tick || node.ClosedAt > w.Clock.Tick ||
                !tilesByCell.ContainsKey(node.Anchor) ||
                node.Kind == HexWorldNodeKind.OrganizationSite && node.ClosedAt is null &&
                !map.Sites.Any(site => site.Id == node.SourceId && site.Anchor == node.Anchor && site.OrganizationId == node.OwnerId)))
                throw new InvalidDataException("Node history references missing world data.");
            DemoDenGrowth.Validate(w, map, history);
        }
        if (map.DemoCourtyardRadius is < 1 or > 32) throw new InvalidDataException("Invalid Demo courtyard radius.");
        if (map.LocalSites is { } localSites)
        {
            if (localSites.Select(site => site.SiteId).Distinct(StringComparer.Ordinal).Count() != localSites.Count ||
                localSites.Any(local => !map.Sites.Any(site => site.Id == local.SiteId)))
                throw new InvalidDataException("Invalid local construction sites.");
            foreach (var site in localSites) _ = new LocalConstruction(w, site);
        }
        if (map.ConstructionOffers is { } offers &&
            (offers.Select(o => o.Offer.Blueprint.Id).Distinct(StringComparer.Ordinal).Count() != offers.Count ||
             offers.Any(o => string.IsNullOrWhiteSpace(o.Offer.Blueprint.Id) || !double.IsFinite(o.Offer.ExpectedBenefit) ||
                map.LocalSites?.Any(s => s.SiteId == o.SiteId) != true ||
                !map.BuildingDefinitions.Any(d => d.Id == o.Offer.Blueprint.DefinitionId) ||
                !tilesByCell.ContainsKey(o.Offer.Blueprint.Worksite) ||
                map.Buildings.Any(b => b.IntentId == o.Offer.Blueprint.Id))))
            throw new InvalidDataException("Invalid construction offers.");
        SimulationEngine.ValidateEcologyEvents(w);
        map.DemoWildlifeDanger?.Validate();
        DemoWildHuntingActions.ValidateHistory(w, processedIntents, tilesByCell);
        DemoForageActions.ValidateHistory(w, processedIntents, tilesByCell);
        if (!w.DemoMapEnabled || map.Version != 1 || w.Organizations.Any(o => !Enum.IsDefined(o.Kind)) || map.Tiles.Count < 1 || (map.Regional?.Frontier is null && map.Tiles.Count > 16384) ||
            map.Movement.PlainsTicks is < 1 or > 1000 || map.Movement.ForestTicks is < 1 or > 1000 || map.Movement.DesertTicks is < 1 or > 1000)
            throw new InvalidDataException("Invalid hex map or movement rules");
        foreach (var p in new[] { "town", "sect", "grove", "alchemy", "dungeon" })
            if (!places.TryGetValue(p, out var tile) || !HexNavigation.Passable(tile)) throw new InvalidDataException("Missing or blocked hex place");
        DemoSpiritField.Validate(w, tilesByCell);
        DemoSpiritGenerators.Validate(w);
        DemoSpiritDeposits.Validate(w, tilesByCell);
        HexRiverGeneration.Validate(map, tilesByCell);
        map.TravelLoadRules?.Validate(w.Items);
        map.DemoStoragePouch?.Validate(w.Items);
        DemoTravelMeals.Validate(w);
        w.Time?.DemoEssence?.Validate(w);
        if (map.Bridges is { } bridges)
        {
            var directions = new HashSet<(HexCoord, HexCoord)>();
            foreach (var bridge in bridges)
                if (bridge is null || !tilesByCell.TryGetValue(bridge.A, out var a) || !HexNavigation.Passable(a) ||
                    !tilesByCell.TryGetValue(bridge.B, out var b) || !HexNavigation.Passable(b) ||
                    !RegionGeometry.HasRiverEdge(map, bridge.A, bridge.B) ||
                    !directions.Add((bridge.A, bridge.B)) || !directions.Add((bridge.B, bridge.A)))
                    throw new InvalidDataException("Invalid or duplicate hex river bridge");
        }
        var travelers = map.Journeys.Select(t => t.ActorId).ToHashSet(StringComparer.Ordinal);
        if (travelers.Count != map.Journeys.Count) throw new InvalidDataException("Duplicate hex journeys");
        HexCoord? Resolve(string id) => places.TryGetValue(id, out var place) ? place.Coord :
            HexNavigation.ParseCoordinate(id) is { } cell && tilesByCell.ContainsKey(cell) ? cell : null;
        var logicalPlaces=new Dictionary<(string Region,string Place),HexCoord?>();
        foreach (var actor in w.Characters)
        {
            var position = actor.HexPosition ?? Resolve(actor.DemoLocationId) ?? throw new InvalidDataException("Missing hex position");
            if (!tilesByCell.TryGetValue(position,out var tile) || !HexNavigation.Passable(tile)) throw new InvalidDataException("Invalid actor hex");
            if (travelers.Contains(actor.Id)) continue;
            var key=(actor.RegionId,actor.DemoLocationId);
            if (!logicalPlaces.TryGetValue(key,out var logical))
                logicalPlaces[key]=logical=RegionGeometry.Resolve(map,actor,actor.DemoLocationId,Resolve);
            if (logical != position)
                throw new InvalidDataException("Hex and logical location disagree");
        }
        foreach (var trip in map.Journeys)
        {
            var actor = w.Characters.SingleOrDefault(c => c.Id == trip.ActorId);
            var task = w.Scheduled.SingleOrDefault(t => t.Intent.Id == trip.IntentId && t.Intent.Kind == ActionKind.Travel);
            if (actor is null || task is null || task.Intent.ActorId != trip.ActorId || task.Intent.TargetId != trip.TargetId ||
                task.Intent.ResourceId != "travel" || task.Intent.Quantity != 1 || task.Intent.DurationTicks != 0 ||
                trip.Remaining.Count == 0 || Resolve(trip.TargetId) != trip.Remaining[^1]) throw new InvalidDataException("Invalid hex itinerary");
            if (trip.Burden is { } load && (map.TravelLoadRules is not { } loadRules ||
                load.StepTicks != loadRules.BurdenTicksPerStep || load.StepStamina != loadRules.BurdenStaminaPerStep))
                throw new InvalidDataException("Invalid hex itinerary burden");
            var at = HexNavigation.Position(map, actor);
            foreach (var next in trip.Remaining)
            {
                if (!at.IsAdjacentTo(next) || !tilesByCell.TryGetValue(next,out var tile) || !HexNavigation.Passable(tile)) throw new InvalidDataException("Invalid hex route");
                at = next;
            }
        }
        if (w.Scheduled.Count(t => t.Intent.Kind == ActionKind.Travel) != map.Journeys.Count) throw new InvalidDataException("Orphaned hex travel");
        HexBuildingActions.ValidateWorld(w);
        if (map.Sites.Select(s => s.Id).Distinct().Count() != map.Sites.Count) throw new InvalidDataException("Duplicate scene site");
        foreach (var site in map.Sites)
        {
            var organization = SceneSites.OrganizationType(site.Kind);
            if (string.IsNullOrWhiteSpace(site.Id) || string.IsNullOrWhiteSpace(site.Name) || string.IsNullOrWhiteSpace(site.MainBuilding) ||
                !Enum.IsDefined(site.Kind) || site.MainLevel is < 1 or > 100 || !tilesByCell.TryGetValue(site.Anchor, out var tile) || !HexNavigation.Passable(tile) ||
                site.Slots.Count > 24 || site.Slots.Select(s => s.Id).Distinct().Count() != site.Slots.Count ||
                site.Slots.Any(s => string.IsNullOrWhiteSpace(s.Id) || s.RequiredLevel is < 1 or > 100) ||
                organization is { } kind && !w.Organizations.Any(o => o.Id == site.OrganizationId && o.Kind == kind) ||
                organization is null && (site.OrganizationId is not null || tile.Settlement is null))
                throw new InvalidDataException("Invalid scene site or slots");
        }
    }
}
