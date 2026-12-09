using Cultivation.Domain;
using Cultivation.Simulation;

internal static class HexEnvironmentTests
{
    // Synthetic quantities for acceptance only.
    private static HexEnvironment Create() => new(2, 3,
    [
        new("herb", HexResourceHabitat.Plains, 10, 4, false),
        new("wood", HexResourceHabitat.Forest, 10, 3, false),
        new("ore", HexResourceHabitat.Mountain, 8, 0, true),
        new("water-resource", HexResourceHabitat.Water, 10, 3, false)
    ]);

    internal static IEnumerable<(string Name, Action Body)> Cases =>
    [
        ("W3 different habitats support different resources and finite ore never regenerates", () =>
        {
            var environment = Create();
            var plains = new HexTile(new(0, 0));
            var mountain = new HexTile(new(1, 0), Mountain: true);
            Check(environment.Resources(plains).SequenceEqual(new[] { "herb" }), "Wrong plains resources");
            Check(environment.Resources(mountain).SequenceEqual(new[] { "ore" }), "Wrong mountain resources");
            Check(environment.RegenerationAmount(plains, "herb", 4, 5) == 1, "Regeneration ignored reserved stock");
            Check(environment.RegenerationAmount(plains, "herb", 11, 2) == 0, "Regeneration exceeded capacity");
            Check(environment.RegenerationAmount(mountain, "ore", 0, 0) == 0, "Depleted ore regenerated");
            Check(environment.RegenerationAmount(mountain, "herb", 0, 0) == 0, "Unsuitable terrain regenerated herbs");
        }),
        ("W3 vegetation and water update suitability, movement cost and route availability", () =>
        {
            var environment = Create();
            var start = new HexTile(new(0, 0));
            var crossing = new HexTile(new(1, 0), PlaceId: "crossing");
            var end = new HexTile(new(2, 0));
            var map = new HexMapState { Tiles = [start, crossing, end] };
            Check(HexNavigation.Path(map, start.Coord, end.Coord) is not null, "Fixture route missing");
            var forest = environment.Update(map, crossing, crossing, 2, 0);
            Check(forest.MovementCostChanged && !forest.PassabilityChanged &&
                forest.AddedResources.SequenceEqual(new[] { "wood" }) &&
                forest.RemovedResources.SequenceEqual(new[] { "herb" }), "Vegetation update missing");
            var flood = environment.Update(map, forest.EffectiveTile, crossing, 2, 3);
            map.Tiles[1] = flood.EffectiveTile;
            Check(flood.PassabilityChanged && flood.AddedResources.SequenceEqual(new[] { "water-resource" }) &&
                flood.RemovedResources.SequenceEqual(new[] { "wood" }) &&
                HexNavigation.Path(map, start.Coord, end.Coord) is null, "Flooding did not invalidate route");
            var dry = environment.Update(map, flood.EffectiveTile, crossing, 0, 0);
            map.Tiles[1] = dry.EffectiveTile;
            Check(dry.PassabilityChanged && dry.EffectiveTile == crossing &&
                HexNavigation.Path(map, start.Coord, end.Coord) is not null, "Dry crossing did not restore route");
        }),
    ];

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
