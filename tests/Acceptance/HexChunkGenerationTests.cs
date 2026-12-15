using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

internal static class HexChunkGenerationTests
{
    internal static IEnumerable<(string Name, Action Body)> Cases =>
    [
        ("QT-F01 frontier biome selection follows saved seed and leaves existing coast and terrain in place", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Frontier templates", 73419, role, config);
            var map = world.HexMap!;
            var topology = map.Regional!;
            var rules = topology.Frontier!.Rules;
            var oldTiles = map.Tiles.ToArray();
            ulong rng = world.RandomState;
            var probes = new[] { new HexCoord(0, 8), new HexCoord(0, 26), new HexCoord(0, 45) };
            var firstTile = new HexCoord(-1, probes[0].R);
            var firstChunk = HexChunkAddress.FromCell(firstTile, rules.ChunkSize, rules.ChunkSize);
            var firstRegion = RegionalFrontierGeneration.DescribeChunk(topology, firstChunk.ChunkQ, firstChunk.ChunkR);
            Check(firstRegion is not null && RegionGeometry.At(map, firstTile) is null &&
                RegionalFrontierGeneration.PublishedBiome(map, firstTile) is null &&
                RegionalFrontierGeneration.DescribeChunk(topology, 0, 0) is null &&
                RegionalFrontierGeneration.DescribeChunk(topology, int.MaxValue, 0) is null,
                "Logical frontier metadata leaked to the map or admitted an unsupported chunk");
            var restored = WorldCodec.Deserialize(WorldCodec.Serialize(world));
            foreach (var probe in probes) RegionalFrontierGeneration.Observe(map, probe);
            foreach (var probe in probes.Reverse()) RegionalFrontierGeneration.Observe(restored.HexMap!, probe);
            var newCells = map.Tiles.Skip(oldTiles.Length).ToArray();
            Check(newCells.Length > 0 && oldTiles.SequenceEqual(map.Tiles.Take(oldTiles.Length)) && world.RandomState == rng,
                "A template rewrote old tiles or consumed the simulation RNG");
            Check(Order(map.Tiles).SequenceEqual(Order(restored.HexMap!.Tiles)), "Template assignment depended on exploration order");
            Check(newCells.All(tile =>
            {
                var biome = RegionalFrontierGeneration.PublishedBiome(map, tile.Coord);
                return biome is not null &&
                    biome.Id == RegionalFrontierGeneration.PublishedBiome(restored.HexMap!, tile.Coord)?.Id;
            }), "A published terrain template did not reproduce after restoring the world");
            var chosen = Enumerable.Range(-32, 32).Select(q => RegionalFrontierGeneration.DescribeChunk(topology, q, 0)!.Biome!.Id).ToHashSet();
            Check(chosen.SetEquals(rules.Biomes!.Select(template => template.Id)) &&
                RegionalFrontierGeneration.PublishedBiome(map, new HexCoord(-100, 8)) is null,
                "Template selection omitted a known biome or exposed an unpublished cell");
            var replay = RegionalFrontierGeneration.DescribeChunk(restored.HexMap.Regional!, firstChunk.ChunkQ, firstChunk.ChunkR);
            Check(replay is not null && firstRegion!.Id == replay.Id && firstRegion.Seed == replay.Seed &&
                topology.Frontier.Published[firstRegion.Id] == replay.HostingRegionId &&
                RegionalFrontierGeneration.PublishedBiome(map, firstTile)?.Id == firstRegion.Biome?.Id,
                "Publishing or restoring chose a different identity for an already planned area");
            Check(newCells.Where(tile => tile.Terrain == HexTerrain.Lake).All(tile =>
            {
                var address = HexChunkAddress.FromCell(tile.Coord, rules.ChunkSize, rules.ChunkSize);
                return address.LocalQ > 0 && address.LocalQ < rules.ChunkSize - 1 &&
                    address.LocalR > 0 && address.LocalR < rules.ChunkSize - 1;
            }), "Interior lakes blocked a chunk boundary.");
            WorldIntegrity.Validate(world);
        }),
        ("W2 chunk terrain is independent of generation order across zero", () =>
        {
            var generator = new HexChunkGeneration(12345, 1);
            var west = generator.PrepareExpansion([], -1, 0, 4, 3, Terrain);
            var east = generator.PrepareExpansion([], 0, 0, 4, 3, Terrain);
            var westThenEast = generator.PrepareExpansion(west, 0, 0, 4, 3, Terrain);
            var eastThenWest = generator.PrepareExpansion(east, -1, 0, 4, 3, Terrain);
            Check(westThenEast.Count == 24 && westThenEast.Select(tile => tile.Coord).Distinct().Count() == 24,
                "Generated chunks left gaps or duplicate coordinates");
            Check(Order(westThenEast).SequenceEqual(Order(eastThenWest)), "Generation depends on insertion order");
            var reloaded = new HexChunkGeneration(12345, 1);
            Check(reloaded.PrepareExpansion([], -1, 0, 4, 3, Terrain).SequenceEqual(west), "Seed could not regenerate terrain");
        }),
        ("W2 shared boundary samples are symmetric and keyed by seed and version", () =>
        {
            var west = new HexCoord(-1, 1);
            var east = new HexCoord(0, 1);
            var generator = new HexChunkGeneration(12345, 1);
            ulong edge = generator.SampleEdge(west, east);
            Check(edge == generator.SampleEdge(east, west), "Opposite sides produced different edge samples");
            Check(edge != new HexChunkGeneration(12346, 1).SampleEdge(west, east) &&
                edge != new HexChunkGeneration(12345, 2).SampleEdge(west, east) &&
                edge != generator.SampleCell(west), "Missing seed, version or channel separation");
            Reject<ArgumentException>(() => generator.SampleEdge(west, new HexCoord(1, 1)));
        }),
        ("W2 an invalid or overlapping draft leaves existing cells untouched", () =>
        {
            var generator = new HexChunkGeneration(12345, 1);
            var home = new HexTile(new(-1, 0), Settlement: "柳溪村", LocalOrganizationId: "sect");
            var tiles = new List<HexTile> { home };
            Reject<InvalidOperationException>(() => generator.PrepareExpansion(tiles, -1, 0, 4, 3, Terrain));
            Reject<InvalidDataException>(() => generator.PrepareExpansion(tiles, 0, 0, 4, 3,
                (cell, sample) => cell == new HexCoord(1, 0) ? new(cell, PlaceId: "unexpected") : Terrain(cell, sample)));
            Check(tiles.SequenceEqual(new[] { home }), "Failed preparation changed existing state");
            var draft = generator.PrepareExpansion(tiles, 0, 0, 4, 3, Terrain);
            Check(draft.Count == 13 && ReferenceEquals(draft[0], home) && tiles.Count == 1, "Existing tile was overwritten");
            Reject<OverflowException>(() => generator.PrepareExpansion(tiles, int.MaxValue, 0, 2, 3, Terrain));
        }),
        ("W2 multi-chunk drafts are stable and fail as a batch", () =>
        {
            var generator = new HexChunkGeneration(12345, 1);
            var original = new List<HexTile> { new(new(8, 0), Settlement: "柳溪村") };
            var first = generator.PrepareExpansion(original, [(-1, 0), (0, 0)], 4, 3, Terrain);
            var reversed = generator.PrepareExpansion(original, [(0, 0), (-1, 0)], 4, 3, Terrain);
            Check(first.Count == 25 && first.SequenceEqual(reversed), "Batch output depends on input order");
            Reject<ArgumentException>(() => generator.PrepareExpansion(original, [(0, 0), (0, 0)], 4, 3, Terrain));
            Reject<InvalidOperationException>(() => generator.PrepareExpansion(original, [(0, 0), (2, 0)], 4, 3,
                (_, _) => throw new Exception("Terrain ran before the entire batch was checked")));
            Reject<InvalidDataException>(() => generator.PrepareExpansion(original, [(-1, 0), (0, 0)], 4, 3,
                (cell, sample) => cell == new HexCoord(3, 2) ? new(cell, PlaceId: "unexpected") : Terrain(cell, sample)));
            Check(original.Count == 1 && original[0].Settlement == "柳溪村", "Late failure leaked an earlier chunk");
        }),
        ("W2 independent expansion preserves world data and runs without a scene", () =>
        {
            const ulong seed = 12345;
            const int width = 4;
            const int height = 3;
            var world = HexWorldScenario.Create(seed: seed);
            var map = world.HexMap!;
            var originalTiles = map.Tiles;
            var originalWorld = WorldCodec.Digest(world);
            var generator = new HexChunkGeneration(seed, 1);
            var expanded = generator.PrepareExpansion(originalTiles, -1, 0, width, height, Terrain);
            Check(WorldCodec.Digest(world) == originalWorld, "Expansion preparation changed the world");
            map.Tiles = expanded.ToList();
            WorldIntegrity.Validate(world);
            var engine = new SimulationEngine(world);
            long startingTick = engine.Snapshot().Clock.Tick;
            engine.Step();
            var advanced = engine.Snapshot();
            Check(advanced.Clock.Tick > startingTick, "World did not advance without a scene");
            Check(advanced.HexMap!.Tiles.SequenceEqual(expanded), "Headless progression lost generated tiles");
            map.Tiles = originalTiles;
            Check(WorldCodec.Digest(world) == originalWorld, "Publishing tiles changed existing world data");
        })
    ];

    // Synthetic terrain for verification. It is never loaded as a gameplay rule.
    private static HexTile Terrain(HexCoord cell, ulong sample) => new(cell, Forest: (sample & 1) != 0);

    private static IOrderedEnumerable<HexTile> Order(IEnumerable<HexTile> tiles) =>
        tiles.OrderBy(tile => tile.Coord.R).ThenBy(tile => tile.Coord.Q);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Reject<TException>(Action action) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }
}
