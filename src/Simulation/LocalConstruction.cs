using Cultivation.Domain;

namespace Cultivation.Simulation;

public sealed class LocalConstruction
{
    private readonly Dictionary<string, LocalBlueprint> blueprints = new(StringComparer.Ordinal);
    private readonly HashSet<LocalCell> walkable;
    private readonly LocalCell entrance;
    private readonly string siteId;

    public LocalConstruction(string siteId, IEnumerable<LocalCell> walkable, LocalCell entrance)
    {
        this.siteId = siteId;
        this.walkable = walkable.ToHashSet();
        this.entrance = entrance;
        if (!this.walkable.Contains(entrance)) throw new ArgumentException("Site entrance must be walkable.");
    }

    public BuildingStatus? Status(WorldState world, string id) =>
        world.HexMap?.Buildings.SingleOrDefault(b => b.IntentId == id)?.Status;

    public LocalConstruction(WorldState world, LocalConstructionSnapshot snapshot)
        : this(snapshot.SiteId, snapshot.Walkable, snapshot.Entrance)
    {
        foreach (var blueprint in snapshot.Blueprints)
        {
            if (Status(world, blueprint.Id) == BuildingStatus.Cancelled)
            {
                if (!blueprints.TryAdd(blueprint.Id, blueprint with { Footprint = Array.AsReadOnly(blueprint.Footprint.ToArray()) }))
                    throw new InvalidDataException("Duplicate cancelled blueprint.");
            }
            else if (!Register(world, blueprint))
                throw new InvalidDataException("Invalid construction blueprint snapshot.");
        }
    }

    public LocalConstructionSnapshot Snapshot() => new(siteId, entrance,
        walkable.OrderBy(cell => cell.Y).ThenBy(cell => cell.X).ToArray(), blueprints.Values.ToArray());

    public string? Preview(WorldState world, LocalBlueprint blueprint)
    {
        var offers=world.HexMap?.ConstructionOffers;
        // Existing saves may contain competing offers. Keep the original execution order for those orders.
        if(offers is null || offers.Any(o=>o.SiteId==siteId && o.Offer.Blueprint.Id==blueprint.Id))
            return Preview(world,blueprint,[]);
        return Preview(world,blueprint,offers.Where(o=>o.SiteId==siteId).Select(o=>o.Offer.Blueprint));
    }

    internal string? Preview(WorldState world, LocalBlueprint blueprint, IEnumerable<LocalBlueprint> planned)
    {
        if (blueprint.DefinitionId == DemoAttachedVillageRules.BuildingId && Status(world, blueprint.Id) is null &&
            world.HexMap is { } map && map.Sites.SingleOrDefault(site => site.Id == siteId)?.OrganizationId is { } organization &&
            DemoAttachedVillages.ValidatePlacement(map, organization, blueprint.Worksite) is { } placement)
            return placement;
        if (blueprint.DefinitionId == DemoCropRules.PlotId && Status(world, blueprint.Id) is null &&
            DemoCropActions.ValidateGround(world, blueprint.Worksite) is { } cropPlacement)
            return cropPlacement;
        var footprint = blueprint.Footprint.ToHashSet();
        if (string.IsNullOrWhiteSpace(blueprint.Id) || blueprints.ContainsKey(blueprint.Id) || footprint.Count == 0 ||
            footprint.Count != blueprint.Footprint.Count || !footprint.IsSubsetOf(walkable) ||
            footprint.Contains(entrance) || footprint.Contains(blueprint.Entry) ||
            !walkable.Contains(blueprint.Entry) || !footprint.Any(cell => Adjacent(cell, blueprint.Entry)))
            return "藍圖超出可用地格，或入口無效";
        var occupied = new HashSet<LocalCell>(footprint);
        var entries = new List<LocalCell> { blueprint.Entry };
        foreach (var existing in blueprints.Values.Where(b => Status(world, b.Id) != BuildingStatus.Cancelled).Concat(planned))
        {
            if (existing.Worksite == blueprint.Worksite ||
                existing.Footprint.Any(footprint.Contains)) return "已有藍圖或建築占用";
            occupied.UnionWith(existing.Footprint);
            entries.Add(existing.Entry);
        }
        var reached = new HashSet<LocalCell> { entrance };
        var pending = new Queue<LocalCell>();
        pending.Enqueue(entrance);
        while (pending.TryDequeue(out var current))
            foreach (var next in Neighbors(current))
                if (walkable.Contains(next) && !occupied.Contains(next) && reached.Add(next))
                    pending.Enqueue(next);
        return entries.All(reached.Contains) ? null : "建築將阻斷必要入口";
    }

    public ActionIntent Propose(WorldState world, LocalBlueprint blueprint, string actorId, DecisionSource source)
    {
        if (ValidateProposal(world, blueprint, actorId, source, out var intent) is { } error)
            throw new InvalidOperationException(error);
        return intent!;
    }

    public string? ValidateProposal(WorldState world, LocalBlueprint blueprint, string actorId, DecisionSource source,
        out ActionIntent? intent)
    {
        intent = null;
        if (Preview(world, blueprint) is { } error) return error;
        if (world.HexMap is not { } map || map.Sites.SingleOrDefault(s => s.Id == siteId) is not { } site ||
            map.BuildingDefinitions.SingleOrDefault(d => d.Id == blueprint.DefinitionId) is not { } definition ||
            !world.Characters.Any(actor => actor.Id == actorId))
            return "找不到施工據點、建築定義或角色";
        intent = new ActionIntent(blueprint.Id, actorId, blueprint.Worksite.ToString(), "spirit-stone",
            definition.Cost, 0, source, ActionKind.ConstructBuilding, MissionId: definition.Id,
            OrganizationId: site.OrganizationId);
        return ActionValidator.Validate(world, intent);
    }

    public ActionIntent? ChooseWork(WorldState world, string actorId, IEnumerable<LocalConstructionOffer> offers)
    {
        var actor = world.Characters.SingleOrDefault(c => c.Id == actorId);
        if (actor is null || actor.Id == world.ControlledCharacterId || actor.Health <= 0 || actor.SeverelyInjured ||
            CombatActions.Active(world, actorId) is not null) return null;
        ActionIntent? best = null;
        double bestScore = 0;
        if(world.HexMap is not { } map || map.Sites.SingleOrDefault(s=>s.Id==siteId) is not { } site) return null;
        bool mustTravel=map.Regional?.Frontier is not null && !SceneSites.IsAt(map,actor,site.Anchor);
        foreach (var offer in offers.OrderBy(offer => offer.Blueprint.Id, StringComparer.Ordinal))
        {
            if (!double.IsFinite(offer.ExpectedBenefit)) continue;
            string? error=ValidateProposal(world,offer.Blueprint,actorId,DecisionSource.Npc,out var intent);
            if(intent is null || error is not null && (!mustTravel || ActionValidator.ValidateForTravel(world,intent) is not null)) continue;
            var definition = world.HexMap!.BuildingDefinitions.Single(d => d.Id == offer.Blueprint.DefinitionId);
            double score = offer.ExpectedBenefit * actor.SectAffinity - definition.Ticks * actor.Caution;
            if(world.HexMap.Regional?.Frontier is not null && world.SettlementRules is not null &&
                world.Organizations.Any(o=>o.Id==actor.OrganizationId && o.LeaderId!=actor.Id))
                score+=(double)HexBuildingActions.QuotedWage(world,definition)*actor.WealthWeight;
            if(mustTravel)
            {
                var trip=new ActionIntent($"construction-trip:{actor.Id}:{world.NextSequence}",actor.Id,site.Anchor.ToString(),
                    "travel",1,0,DecisionSource.Npc,ActionKind.Travel);
                if(ActionValidator.Validate(world,trip) is not null) continue;
                score-=HexNavigation.Duration(world,actor,trip.TargetId)*actor.Caution;
                intent=trip;
            }
            if (!double.IsFinite(score) || score <= bestScore) continue;
            bestScore = score;
            best = intent with { DecisionDetail = FormattableString.Invariant($"{(mustTravel ? "返回宗門評估" : "承接")}工單 {offer.Blueprint.Id}，效用 {score:F2}") };
        }
        return best;
    }

    internal static ActionIntent? ChooseScheduledWork(WorldState world, CharacterState actor)
    {
        if (world.HexMap is not { ConstructionOffers: { Count: > 0 } offers, LocalSites: { } layouts } map ||
            !world.Organizations.Any(o => o.Id == actor.OrganizationId && (o.LeaderId == actor.Id ||
                map.Regional?.Frontier is not null && actor.Position is OrganizationPosition.Member or OrganizationPosition.Elder)))
            return null;
        foreach (var layout in layouts.OrderBy(site => site.SiteId, StringComparer.Ordinal))
        {
            if (!map.Sites.Any(site => site.Id == layout.SiteId && site.OrganizationId == actor.OrganizationId)) continue;
            var candidates = offers.Where(offer => offer.SiteId == layout.SiteId).Select(offer => offer.Offer);
            if (new LocalConstruction(world, layout).ChooseWork(world, actor.Id, candidates) is { } intent) return intent;
        }
        return null;
    }

    public bool Register(WorldState world, LocalBlueprint blueprint)
    {
        var map = world.HexMap;
        var site = map?.Sites.SingleOrDefault(s => s.Id == siteId);
        var building = map?.Buildings.SingleOrDefault(b => b.IntentId == blueprint.Id);
        if (building is null || site?.OrganizationId != building.OrganizationId || building.DefinitionId != blueprint.DefinitionId ||
            building.Coord != blueprint.Worksite || building.Status == BuildingStatus.Cancelled ||
            Preview(world, blueprint, []) is not null) return false;
        return blueprints.TryAdd(blueprint.Id, blueprint with { Footprint = Array.AsReadOnly(blueprint.Footprint.ToArray()) });
    }

    public ActionIntent RequestCancellation(WorldState world, string id, string intentId, string actorId, DecisionSource source)
    {
        var building = world.HexMap?.Buildings.SingleOrDefault(b => b.IntentId == id && blueprints.ContainsKey(id))
            ?? throw new InvalidOperationException("Unknown construction order.");
        var intent = new ActionIntent(intentId, actorId, building.Id, "spirit-stone", 1, 0, source,
            ActionKind.CancelBuilding, OrganizationId: building.OrganizationId);
        if (ActionValidator.Validate(world, intent) is { } error) throw new InvalidOperationException(error);
        return intent;
    }

    public bool CanUse(WorldState world, string id) => blueprints.ContainsKey(id) && Status(world, id) == BuildingStatus.Complete;

    private static bool Adjacent(LocalCell a, LocalCell b) =>
        Math.Abs((long)a.X - b.X) + Math.Abs((long)a.Y - b.Y) == 1;

    private static IEnumerable<LocalCell> Neighbors(LocalCell cell)
    {
        if (cell.X > int.MinValue) yield return new(cell.X - 1, cell.Y);
        if (cell.X < int.MaxValue) yield return new(cell.X + 1, cell.Y);
        if (cell.Y > int.MinValue) yield return new(cell.X, cell.Y - 1);
        if (cell.Y < int.MaxValue) yield return new(cell.X, cell.Y + 1);
    }
}
