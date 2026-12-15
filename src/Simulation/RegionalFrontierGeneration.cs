using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class RegionalFrontierGeneration
{
    internal const string RulesPath = "world/playable-demo-frontier.json";
    private const ulong BiomeSeedChannel = 0x199A4CBCBBCF291Bul;

    internal static void Validate(RegionalWorldState topology)
    {
        if (topology.Frontier is not { } frontier) return;
        if (frontier.Rules?.RoadTicks is < 1 or > 1000)
            throw new InvalidDataException($"{RulesPath}: invalid RoadTicks");
        if (frontier.Rules?.Rivers is { } rivers &&
            (rivers.Spacing is < 4 or > 1024 || rivers.CrossingTicks is < 1 or > 1000 ||
             rivers.CrossingStamina is < 0 or > 100 || rivers.MountainHeadwaters is < 1 or > 64))
            throw new InvalidDataException($"{RulesPath}: invalid river spacing, route cost or headwater count");
        if (frontier.Rules is not { ChunkSize: >= 2 and <= 128 } rules ||
            topology.Rules.Width % rules.ChunkSize != 0 || topology.Rules.Height % rules.ChunkSize != 0 ||
            rules.ForestPercent is < 0 or > 100 || rules.DesertPercent is < 0 or > 100 ||
            rules.ForestPercent + rules.DesertPercent > 100 || frontier.Published is null)
            throw new InvalidDataException($"{RulesPath}: invalid ChunkSize, ForestPercent, DesertPercent or Published");
        if (rules.NorthCoast is { } coast &&
            (coast.LandRows < 1 || coast.VariationRows < 0 ||
             (long)coast.LandRows + coast.VariationRows >= rules.ChunkSize))
            throw new InvalidDataException($"{RulesPath}: NorthCoast land and variation must leave land and sea in the first northern chunk");
        if (rules.Biomes is { } biomes &&
            (biomes.Length == 0 || biomes.Any(biome => biome is null || string.IsNullOrWhiteSpace(biome.Id) ||
                string.IsNullOrWhiteSpace(biome.Name) || biome.ForestPercent is < 0 or > 100 ||
                biome.DesertPercent is < 0 or > 100 || biome.LakePercent is < 0 or > 100 ||
                biome.ForestPercent + biome.DesertPercent + biome.LakePercent > 100 ||
                biome.ElementWeights is null || biome.ElementWeights.Count != Enum.GetValues<DemoCombatElement>().Length ||
                biome.ElementWeights.Any(weight => !Enum.IsDefined(weight.Key) || weight.Value is < 0 or > 100) ||
                biome.ElementWeights.Values.Sum() != 100) ||
             biomes.Select(biome => biome.Id).Distinct(StringComparer.Ordinal).Count() != biomes.Length))
            throw new InvalidDataException($"{RulesPath}: invalid Biomes terrain percentages or element weights");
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
        var discovered = new List<(int Q, int R)>();
        foreach (var neighbor in position.Neighbors())
        {
            if (RegionGeometry.At(map, neighbor) is not null) continue;
            var address = HexChunkAddress.FromCell(neighbor, size, size);
            var chunk = (address.ChunkQ, address.ChunkR);
            if (!discovered.Contains(chunk)) discovered.Add(chunk);
        }
        if (discovered.Count == 0) return;

        var generator = new HexChunkGeneration(topology.Seed, topology.GeneratorVersion);
        var templates = discovered.ToDictionary(chunk => chunk, chunk => ChooseBiome(topology, chunk.Q, chunk.R));
        var draft = generator.PrepareExpansion(map.Tiles, discovered, size, size, (cell, sample) =>
        {
            if (rules.NorthCoast is { } coast && IsOcean(cell, topology.Seed, size, coast))
                return new HexTile(cell, HexTerrain.Ocean);
            int roll = (int)(sample % 100);
            var address = HexChunkAddress.FromCell(cell, size, size);
            var biome = templates[(address.ChunkQ, address.ChunkR)];
            int forestPercent = biome?.ForestPercent ?? rules.ForestPercent;
            int desertPercent = biome?.DesertPercent ?? rules.DesertPercent;
            bool forest = roll < forestPercent;
            if (biome is { LakePercent: > 0 } && roll >= 100 - biome.LakePercent &&
                address.LocalQ > 0 && address.LocalQ < size - 1 && address.LocalR > 0 && address.LocalR < size - 1)
                return new HexTile(cell, HexTerrain.Lake);
            return new HexTile(cell, !forest && roll < forestPercent + desertPercent
                ? HexTerrain.Desert : HexTerrain.Plains, Forest: forest);
        });
        var tilesByChunk = draft.Skip(map.Tiles.Count).ToLookup(tile =>
        {
            var address = HexChunkAddress.FromCell(tile.Coord, size, size);
            return (address.ChunkQ, address.ChunkR);
        });
        foreach (var chunk in discovered)
        {
            // Geographic ownership and existing tile order stay stable across saves.
            int band = Math.Clamp(chunk.Q * size, 0, topology.Regions.Count * topology.Rules.Width - 1) / topology.Rules.Width;
            frontier.Published.Add(new HexCoord(chunk.Q, chunk.R).ToString(), topology.Regions[band].Id);
            map.Tiles.AddRange(tilesByChunk[chunk]);
        }
    }

    public static FrontierBiome? PublishedBiome(HexMapState map, HexCoord cell)
    {
        if (map.Regional is not { Frontier: { } frontier } topology) return null;
        int size = frontier.Rules.ChunkSize;
        var address = HexChunkAddress.FromCell(cell, size, size);
        return frontier.Published.ContainsKey(new HexCoord(address.ChunkQ, address.ChunkR).ToString())
            ? ChooseBiome(topology, address.ChunkQ, address.ChunkR) : null;
    }

    internal static FrontierBiome? ChooseBiome(RegionalWorldState topology, int q, int r)
    {
        if (topology.Frontier?.Rules.Biomes is not { Length: > 0 } biomes) return null;
        var generator = new HexChunkGeneration(topology.Seed ^ BiomeSeedChannel, topology.GeneratorVersion);
        return biomes[(int)(generator.SampleCell(new(q, r)) % (ulong)biomes.Length)];
    }

    internal static bool IsOcean(HexCoord cell, ulong seed, int size, FrontierCoastRules coast)
    {
        // Use absolute coordinates, so neighboring chunks always publish the same coast.
        long phase = ((long)cell.Q + (long)(seed % (uint)size)) % size;
        if (phase < 0) phase += size;
        long variation = Math.Min(phase, size - phase) * 2 * coast.VariationRows / size;
        return cell.R < -coast.LandRows - variation;
    }
}
