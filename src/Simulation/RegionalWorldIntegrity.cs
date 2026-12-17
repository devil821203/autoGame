using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class RegionalWorldIntegrity
{
    public static void ValidateRules(RegionalGenerationRules r)
    {
        if(r is null||r.Width<2||r.Height<2||r.Height>128||r.Regions is not {Length:>0}||(long)r.Regions.Length*r.Width>128||(long)r.Regions.Length*r.Width*r.Height>16384||
            r.Regions.Any(n=>n is null||string.IsNullOrWhiteSpace(n.Id)||n.Id.Contains(':')||string.IsNullOrWhiteSpace(n.Name))||r.Regions[0].Id!="valley"||r.Regions.Select(n=>n.Id).Distinct().Count()!=r.Regions.Length||r.HomeSiteOverrides is null||
            r.HomeSiteOverrides.Any(p=>p.Value.Q<0||p.Value.Q>=r.Width||p.Value.R<0||p.Value.R>=r.Height))throw new InvalidDataException("world/regions-demo.json: invalid dimensions/regions/site overrides");
    }
    public static void Validate(WorldState w)
    {
        if(w.HexMap?.Regional is not {} t)return;
        ValidateRules(t.Rules);var map=w.HexMap;
        RegionalFrontierGeneration.Validate(t);
        long expectedTiles = (long)t.Rules.Width * t.Rules.Height * t.Rules.Regions.Length;
        if (t.Frontier is { } frontier)
            expectedTiles += (long)frontier.Published.Count * frontier.Rules.ChunkSize * frontier.Rules.ChunkSize;
        if(w.Time?.Content is null||t.GeneratorVersion!=1||t.Regions is null||t.Routes is null||t.Regions.Count!=t.Rules.Regions.Length||t.InitialResourceHerbs<=0||t.InitialMarketStock is null||t.InitialMarketStock.Any(p=>p.Value<=0||!w.Items.Any(i=>i.Id==p.Key))||
            t.Regions.Any(r=>r is null)||t.Routes.Any(r=>r is null)||map.Tiles.Count!=expectedTiles||t.Routes.Count!=t.Regions.Count-1||t.Routes.Select(r=>r.Id).Distinct().Count()!=t.Routes.Count)
            throw new InvalidDataException("Invalid generated region snapshot");
        var cells = new Dictionary<HexCoord, (WorldRegion Region, HexTile Tile)>(map.Tiles.Count);
        foreach (var tile in map.Tiles)
        {
            if (RegionGeometry.At(map, tile.Coord) is not { } region || !cells.TryAdd(tile.Coord, (region, tile)))
                throw new InvalidDataException("Invalid generated region snapshot");
        }
        var visited = new HashSet<HexCoord>();
        var pending = new Queue<HexCoord>();
        bool CanReach(HexCoord start,IEnumerable<HexCoord> destinations)
        {
            var goals=destinations.ToHashSet();
            goals.Remove(start);
            visited.Clear();
            pending.Clear();
            visited.Add(start);
            pending.Enqueue(start);
            while(goals.Count>0 && pending.TryDequeue(out var cell))
            {
                var region = cells[cell].Region;
                foreach(var next in cell.Neighbors())
                {
                    if (!cells.TryGetValue(next, out var destination) || !HexNavigation.Passable(destination.Tile) ||
                        visited.Contains(next) || !RegionGeometry.Allows(t, cell, next, region, destination.Region)) continue;
                    visited.Add(next);
                    goals.Remove(next);
                    pending.Enqueue(next);
                }
            }
            return goals.Count==0;
        }
        ILookup<(string Owner, string Resource), LedgerEntry>? genesisByAsset = null;
        for(int index=0;index<t.Regions.Count;index++)
        {
            var r=t.Regions[index];var configured=t.Rules.Regions[index];
            if(r.Id!=configured.Id||r.Name!=configured.Name||r.Origin!=new HexCoord(index*t.Rules.Width,0)||r.Width!=t.Rules.Width||r.Height!=t.Rules.Height||r.Town==r.Resource||
                !cells.TryGetValue(r.Town, out var town) || town.Region.Id != r.Id || town.Tile.Settlement is null || !HexNavigation.Passable(town.Tile) ||
                !cells.TryGetValue(r.Resource, out var resource) || resource.Region.Id != r.Id || !resource.Tile.Forest || !HexNavigation.Passable(resource.Tile) ||
                !w.Organizations.Any(o=>o.Id==r.MarketOwner&&o.RegionId==r.Id)||!w.Organizations.Any(o=>o.Id==r.ResourceOwner&&o.RegionId==r.Id)||
                !map.Sites.Any(s=>s.Anchor==r.Town&&s.Kind is SiteKind.Village or SiteKind.Town or SiteKind.City)||!CanReach(r.Town,[r.Resource]))
                throw new InvalidDataException("Region lacks valid identity, settlement, resource or local access");
            if(index>0)
            {
                genesisByAsset ??= w.Ledger.Where(entry => entry.From == "$genesis")
                    .ToLookup(entry => (entry.To, entry.ResourceId));
                if (genesisByAsset[(r.ResourceOwner, "herb")].Sum(entry => entry.Quantity) != t.InitialResourceHerbs ||
                    t.InitialMarketStock.Any(stock => genesisByAsset[(r.MarketOwner, stock.Key)]
                        .Sum(entry => entry.Quantity) != stock.Value))
                    throw new InvalidDataException("Regional initial assets lack config-template provenance");
            }
        }
        foreach (var route in t.Routes)
            if (!route.From.IsAdjacentTo(route.To) ||
                !cells.TryGetValue(route.From, out var from) || from.Region.Id != route.FromRegion || !HexNavigation.Passable(from.Tile) ||
                !cells.TryGetValue(route.To, out var to) || to.Region.Id != route.ToRegion || !HexNavigation.Passable(to.Tile))
                throw new InvalidDataException("Invalid regional route");
        foreach (var actor in w.Characters)
            if (cells.GetValueOrDefault(HexNavigation.Position(map, actor)).Region?.Id != actor.RegionId)
                throw new InvalidDataException("Character region/hex disagree");
        if(w.Clock.Tick==0&&t.Routes.All(r=>r.Open)&&!CanReach(t.Regions[0].Town,t.Regions.Select(r=>r.Town)))throw new InvalidDataException("Initial regions not connected");
    }
}
