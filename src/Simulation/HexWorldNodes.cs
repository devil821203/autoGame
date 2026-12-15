using Cultivation.Domain;

namespace Cultivation.Simulation;

public sealed class HexWorldNodes
{
    private readonly Dictionary<string, HexWorldNode> nodes = new(StringComparer.Ordinal);
    private readonly HashSet<string> events = new(StringComparer.Ordinal);

    public HexWorldNodes(IEnumerable<HexWorldNode>? history = null)
    {
        foreach (var node in history ?? [])
        {
            if (string.IsNullOrWhiteSpace(node.Id) || !Enum.IsDefined(node.Kind) ||
                string.IsNullOrWhiteSpace(node.CreationEvent) || node.CreatedAt < 0 ||
                (node.ClosedAt is null) != (node.ClosureEvent is null) ||
                node.ClosedAt < node.CreatedAt || !nodes.TryAdd(node.Id, node) ||
                !events.Add(node.CreationEvent) ||
                node.ClosureEvent is { } closure && (string.IsNullOrWhiteSpace(closure) || !events.Add(closure)))
                throw new InvalidDataException("Invalid node history.");
        }
    }

    public List<HexWorldNode> Snapshot() => nodes.Values.OrderBy(node => node.Id, StringComparer.Ordinal).ToList();

    public HexWorldNode? Find(string id) => nodes.GetValueOrDefault(id);

    public bool EstablishDen(WorldState world, MonsterPopulation population, string id, string eventId) =>
        population.Count > 0 && Establish(world, new(id, HexWorldNodeKind.MonsterDen, population.Cell,
            population.Id, null, world.Clock.Tick, eventId));

    public bool RegisterSite(WorldState world, string siteId, string eventId)
    {
        var site = world.HexMap?.Sites.SingleOrDefault(s => s.Id == siteId);
        if (site?.OrganizationId is not { } owner || !world.Organizations.Any(o => o.Id == owner)) return false;
        return Establish(world, new(siteId, HexWorldNodeKind.OrganizationSite, site.Anchor,
            site.Id, owner, world.Clock.Tick, eventId));
    }

    public bool EstablishOrganizationSite(WorldState world, SceneSite site, string eventId, string actorId)
    {
        if (world.HexMap is not { } map || site.OrganizationId is not { } owner ||
            !world.Organizations.Any(o => o.Id == owner && o.LeaderId == actorId) ||
            !world.Characters.Any(c => c.Id == actorId && c.OrganizationId == owner && c.Health > 0 &&
                HexNavigation.Position(map, c) == site.Anchor) ||
            !map.Tiles.Any(t => t.Coord == site.Anchor && t.LocalOrganizationId == owner && HexNavigation.Passable(t)) ||
            map.Sites.Any(s => s.Id == site.Id || s.Anchor == site.Anchor && s.OrganizationId is not null))
            return false;
        // This command creates a standalone site. Settlement facilities use OrganizationSiteActions.
        if (world.DemoAttributes is not null &&
            !SceneSites.AllowsIndependentCenter(site.Anchor, map.Sites.Select(existing => existing.Anchor)))
            return false;
        var node = new HexWorldNode(site.Id, HexWorldNodeKind.OrganizationSite, site.Anchor,
            site.Id, owner, world.Clock.Tick, eventId);
        var draft = WorldCodec.Clone(world);
        draft.HexMap!.Sites.Add(site);
        draft.HexMap.NodeHistory = [.. Snapshot(), node];
        try { WorldIntegrity.Validate(draft); }
        catch (InvalidDataException) { return false; }
        if (!Establish(world, node)) return false;
        map.Sites.Add(site with { Slots = [.. site.Slots] });
        return true;
    }

    private bool Establish(WorldState world, HexWorldNode node)
    {
        if (string.IsNullOrWhiteSpace(node.Id) || string.IsNullOrWhiteSpace(node.CreationEvent) ||
            events.Contains(node.CreationEvent) || nodes.ContainsKey(node.Id) ||
            world.HexMap?.Tiles.Any(t => t.Coord == node.Anchor) != true ||
            nodes.Values.Any(n => n.Anchor == node.Anchor && n.Kind == node.Kind && n.ClosedAt is null)) return false;
        nodes.Add(node.Id, node);
        events.Add(node.CreationEvent);
        if (world.HexMap?.NodeHistory is not null) world.HexMap.NodeHistory = Snapshot();
        return true;
    }

    public bool Close(WorldState world, string id, string eventId)
    {
        if (!nodes.TryGetValue(id, out var node) || node.Kind != HexWorldNodeKind.MonsterDen ||
            !CanRecordClosure(world, node, eventId))
            return false;
        RecordClosure(world, node, eventId);
        return true;
    }

    public string? CloseOrganizationSite(WorldState world, string id, string eventId, string actorId)
    {
        if (!nodes.TryGetValue(id, out var node) || node.Kind != HexWorldNodeKind.OrganizationSite ||
            !CanRecordClosure(world, node, eventId) || world.HexMap is not { } map)
            return "Site has no active lifecycle or the event was already processed.";
        var site = map.Sites.SingleOrDefault(s => s.Id == node.SourceId);
        var owner = world.Organizations.SingleOrDefault(o => o.Id == node.OwnerId);
        var actor = world.Characters.SingleOrDefault(c => c.Id == actorId);
        if (site is null || site.Anchor != node.Anchor || owner is null || site.OrganizationId != owner.Id ||
            actor is null || owner.LeaderId != actor.Id || actor.OrganizationId != owner.Id || actor.Health <= 0)
            return "Only the current organization leader can close this site.";
        if (world.Characters.Any(c => HexNavigation.Position(map, c) == node.Anchor))
            return "Evacuate characters from the site.";
        if (map.Journeys.Any(j => j.Remaining.Count > 0 && j.Remaining[^1] == node.Anchor))
            return "Resolve journeys to the site.";
        if (world.Missions.Any(m => m.OrganizationId == owner.Id && m.Status == MissionStatus.Active))
            return "Complete or cancel the organization's active missions.";
        if (map.Buildings.Any(b => b.Coord == node.Anchor && b.OrganizationId == owner.Id &&
                b.Status is BuildingStatus.Constructing or BuildingStatus.Suspended) ||
            world.Time?.ActionRuntime?.Reservations.Values.Any(r => r.OwnerId == owner.Id && r.Remaining > 0) == true)
            return "Settle pending construction or inventory reservations.";

        var draft = WorldCodec.Clone(world);
        draft.HexMap!.Sites.RemoveAll(s => s.Id == site.Id);
        if (draft.HexMap.NodeHistory is { } history)
        {
            int nodeIndex = history.FindIndex(entry => entry.Id == id);
            if (nodeIndex < 0) return "The site lifecycle is missing from the world.";
            history[nodeIndex] = node with { ClosedAt = world.Clock.Tick, ClosureEvent = eventId };
        }
        try { WorldIntegrity.Validate(draft); }
        catch (InvalidDataException)
        {
            return "The site still has world references.";
        }
        map.Sites.Remove(site);
        RecordClosure(world, node, eventId);
        return null;
    }

    private bool CanRecordClosure(WorldState world, HexWorldNode node, string eventId) =>
        node.ClosedAt is null && !string.IsNullOrWhiteSpace(eventId) && !events.Contains(eventId) &&
        world.Clock.Tick >= node.CreatedAt;

    private void RecordClosure(WorldState world, HexWorldNode node, string eventId)
    {
        nodes[node.Id] = node with { ClosedAt = world.Clock.Tick, ClosureEvent = eventId };
        events.Add(eventId);
        if (world.HexMap?.NodeHistory is not null) world.HexMap.NodeHistory = Snapshot();
    }
}
