using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

internal static class HexChunkGenerationTests
{
    internal static IEnumerable<(string Name, Action Body)> Cases =>
    [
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
