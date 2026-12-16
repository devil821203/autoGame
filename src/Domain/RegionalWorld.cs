namespace Cultivation.Domain;

public sealed record RegionName(string Id,string Name);
public sealed record RegionalGenerationRules(ulong Seed,int Width,int Height,RegionName[] Regions,Dictionary<string,HexCoord> HomeSiteOverrides);
public sealed record WorldRegion(string Id,string Name,HexCoord Origin,int Width,int Height,HexCoord Town,HexCoord Resource,string MarketOwner,string ResourceOwner);
public sealed record RegionRoute(string Id,string FromRegion,string ToRegion,HexCoord From,HexCoord To,bool Open=true);
public sealed record FrontierRules(int ChunkSize, int ForestPercent, int DesertPercent,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? RoadTicks = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    RiverRules? Rivers = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    FrontierCoastRules? NorthCoast = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FrontierBiome[]? Biomes { get; init; }
}
public sealed record FrontierBiome(string Id, string Name, int ForestPercent, int DesertPercent, int LakePercent,
    Dictionary<DemoCombatElement, int> ElementWeights);
public sealed record FrontierCoastRules(int LandRows, int VariationRows);
public sealed record RiverRules(int Spacing, int CrossingTicks,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? CrossingStamina = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? MountainHeadwaters = null);
public sealed class RegionalFrontier
{
    public required FrontierRules Rules { get; init; }
    public SortedDictionary<string,string> Published { get; init; } = new(StringComparer.Ordinal);
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoFrontierCommerce? Commerce { get; set; }
}
public sealed class RegionalWorldState
{
    public int GeneratorVersion { get; set; }=1;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RegionalFrontier? Frontier { get; set; }
    public ulong Seed { get; set; }
    public RegionalGenerationRules Rules { get; set; }=null!;
    public List<WorldRegion> Regions { get; set; }=[];
    public List<RegionRoute> Routes { get; set; }=[];
    public long InitialResourceHerbs { get; set; }
    public Dictionary<string,long> InitialMarketStock { get; set; }=[];
}
public static class RegionGeometry
{
    public static bool HasRiverEdge(HexMapState map, HexCoord from, HexCoord to)
    {
        if (map.Regional is not { Frontier.Rules.Rivers: { } rules } topology || !from.IsAdjacentTo(to)) return false;
        if (map.RiverNetwork is { } rivers) return rivers.ContainsEdge(from, to);
        // Boundaries between bands form continuous polylines on shared hex edges.
        // The triangle wave shifts those bands without depending on chunk discovery.
        int spacing = rules.Spacing;
        int phase = (int)(topology.Seed % (uint)spacing);
        int offset = (int)((topology.Seed >> 16) % (uint)spacing);
        long Band(HexCoord cell)
        {
            long x = ((long)cell.Q + phase) % spacing;
            if (x < 0) x += spacing;
            long y = (long)cell.R + offset + Math.Min(x,spacing-x) / 2;
            return y >= 0 ? y / spacing : (y+1) / spacing - 1;
        }
        return Band(from) != Band(to);
    }
    public static bool HasRoad(HexMapState map, HexTile tile)
    {
        if (map.Regional is not { Frontier.Rules.RoadTicks: not null } topology || !HexNavigation.Passable(tile))
            return false;
        return HasRoad(topology, tile, At(map, tile.Coord));
    }

    internal static bool HasRoad(RegionalWorldState topology, HexTile tile, WorldRegion? region)
    {
        if (region is null) return false;
        // Town arterials extend straight into published terrain. Gate approaches follow the corridors carved at generation.
        if (tile.Coord.Q == region.Town.Q || tile.Coord.R == region.Town.R) return true;
        foreach (var route in topology.Routes)
        {
            HexCoord gate;
            if (route.FromRegion == region.Id) gate = route.From;
            else if (route.ToRegion == region.Id) gate = route.To;
            else continue;
            if (tile.Coord.Q == gate.Q && tile.Coord.R >= Math.Min(region.Town.R,gate.R) &&
                tile.Coord.R <= Math.Max(region.Town.R,gate.R)) return true;
        }
        return false;
    }
    public static WorldRegion? At(HexMapState map,HexCoord coord)
    {
        if (map.Regional is not { } topology) return null;
        WorldRegion? region = null;
        foreach (var candidate in topology.Regions)
        {
            if (coord.Q < candidate.Origin.Q || coord.Q >= (long)candidate.Origin.Q + candidate.Width ||
                coord.R < candidate.Origin.R || coord.R >= (long)candidate.Origin.R + candidate.Height) continue;
            if (region is not null) throw new InvalidOperationException("Overlapping regions at " + coord);
            region = candidate;
        }
        if (region is not null || topology.Frontier is not { } frontier) return region;
        var address = HexChunkAddress.FromCell(coord, frontier.Rules.ChunkSize, frontier.Rules.ChunkSize);
        return frontier.Published.TryGetValue(new HexCoord(address.ChunkQ,address.ChunkR).ToString(),out var id)
            ? topology.Regions.SingleOrDefault(r => r.Id == id) : null;
    }
    public static bool Allows(HexMapState map,HexCoord from,HexCoord to)
    {
        if(map.Regional is not {} topology)return true;
        return Allows(topology, from, to, At(map, from), At(map, to));
    }

    public static bool Allows(RegionalWorldState topology, HexCoord from, HexCoord to, WorldRegion? origin, WorldRegion? destination) =>
        origin is not null && destination is not null && (origin.Id == destination.Id ||
            topology.Routes.Any(route => route.Open && (route.From == from && route.To == to || route.To == from && route.From == to)));
    public static string PlaceId(HexMapState map,string region,string local)=>map.Regional is null?local:"region:"+region+":"+local;
    public static HexCoord? Resolve(HexMapState map, CharacterState actor, string target) =>
        Resolve(map, actor, target, null);

    internal static HexCoord? Resolve(HexMapState map, CharacterState actor, string target, Func<string, HexCoord?>? resolveLocal)
    {
        if(map.Regional is {} topology)
        {
            if(target is "town" or "grove" or "sect" or "alchemy" or "dungeon")
                target=actor.RegionId==topology.Regions[0].Id?target:PlaceId(map,actor.RegionId,target);
            var parts=target.Split(':');
            if(parts.Length==3&&parts[0]=="region"&&topology.Regions.SingleOrDefault(r=>r.Id==parts[1]) is {} region)
            {
                if(parts[2]=="town")return region.Town;
                if(parts[2]=="grove")return region.Resource;
                if(region.Id==topology.Regions[0].Id)
                    return resolveLocal is null ? HexNavigation.Resolve(map, parts[2]) : resolveLocal(parts[2]);
            }
        }
        return resolveLocal is null ? HexNavigation.Resolve(map, target) : resolveLocal(target);
    }
    public static string LocalPlace(HexMapState map,HexCoord at)
    {
        var tile=map.Tiles.Single(t=>t.Coord==at);var region=At(map,at);
        if(region is not null){if(at==region.Town)return "town";if(at==region.Resource)return "grove";}
        return tile.PlaceId??at.ToString();
    }
}
