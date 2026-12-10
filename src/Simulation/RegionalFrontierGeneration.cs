using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class RegionalFrontierGeneration
{
    internal const string RulesPath = "world/playable-demo-frontier.json";

    internal static void Validate(RegionalWorldState topology)
    {
        if (topology.Frontier is not { } frontier) return;
        if (frontier.Rules?.RoadTicks is < 1 or > 1000)
            throw new InvalidDataException($"{RulesPath}: invalid RoadTicks");
        if (frontier.Rules?.Rivers is { } rivers &&
            (rivers.Spacing is < 4 or > 1024 || rivers.CrossingTicks is < 1 or > 1000))
            throw new InvalidDataException($"{RulesPath}: invalid Rivers.Spacing or Rivers.CrossingTicks");
        if (frontier.Rules is not { ChunkSize: >= 2 and <= 128 } rules ||
            topology.Rules.Width % rules.ChunkSize != 0 || topology.Rules.Height % rules.ChunkSize != 0 ||
            rules.ForestPercent is < 0 or > 100 || rules.DesertPercent is < 0 or > 100 ||
            rules.ForestPercent + rules.DesertPercent > 100 || frontier.Published is null)
            throw new InvalidDataException($"{RulesPath}: invalid ChunkSize, ForestPercent, DesertPercent or Published");
        foreach (var (key, regionId) in frontier.Published)
        {
            var parts = key.Split(':');
            if (parts.Length != 3 || parts[0] != "hex" || !int.TryParse(parts[1],out int q) ||
                !int.TryParse(parts[2],out int r) || new HexCoord(q,r).ToString() != key)
                throw new InvalidDataException("Invalid frontier chunk address");
            long left = (long)q * rules.ChunkSize, top = (long)r * rules.ChunkSize;
            long width = (long)topology.Rules.Regions.Length * topology.Rules.Width;
            if (left < int.MinValue || top < int.MinValue || left + rules.ChunkSize - 1 > int.MaxValue ||
                top + rules.ChunkSize - 1 > int.MaxValue ||
                (left >= 0 && left < width && top >= 0 && top < topology.Rules.Height))
                throw new InvalidDataException("Frontier chunk overlaps the initial world or exceeds supported coordinates");
            int band = (int)(Math.Clamp(left,0,width-1) / topology.Rules.Width);
            if (regionId != topology.Rules.Regions[band].Id)
                throw new InvalidDataException("Frontier chunk has the wrong geographic region");
        }
    }

    internal static void Observe(HexMapState map, HexCoord position)
    {
        if (map.Regional is not { Frontier: { } frontier } topology) return;
        var rules = frontier.Rules;
        int size = rules.ChunkSize;
        foreach (var neighbor in position.Neighbors())
        {
            if (RegionGeometry.At(map,neighbor) is not null) continue;
            var address = HexChunkAddress.FromCell(neighbor,size,size);
            var generator = new HexChunkGeneration(topology.Seed,topology.GeneratorVersion);
            var draft = generator.PrepareExpansion(map.Tiles,address.ChunkQ,address.ChunkR,size,size,(cell,sample) =>
            {
                int roll = (int)(sample % 100);
                bool forest = roll < rules.ForestPercent;
                return new HexTile(cell, !forest && roll < rules.ForestPercent + rules.DesertPercent
                    ? HexTerrain.Desert : HexTerrain.Plains, Forest: forest);
            });
            // Extend the geographic band of the nearest original region, independently of discovery order.
            int band = Math.Clamp(neighbor.Q,0,topology.Regions.Count * topology.Rules.Width - 1) / topology.Rules.Width;
            frontier.Published.Add(new HexCoord(address.ChunkQ,address.ChunkR).ToString(),topology.Regions[band].Id);
            map.Tiles.AddRange(draft.Skip(map.Tiles.Count));
        }
    }
}
