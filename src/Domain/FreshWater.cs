namespace Cultivation.Domain;

public enum FreshWaterLevel { Scarce, Ordinary, Abundant }

public static class FreshWater
{
    public static FreshWaterLevel At(HexMapState map, HexCoord cell)
    {
        // A single query only needs a two-ring neighborhood. Existing river
        // reaches lie on shared edges; both incident land cells touch the river.
        var nearby = map.Tiles.Where(tile => cell.DistanceTo(tile.Coord) <= 2)
            .ToDictionary(tile => tile.Coord);
        if (!nearby.TryGetValue(cell, out var target)) return FreshWaterLevel.Scarce;
        if (target.Terrain == HexTerrain.Ocean) return FreshWaterLevel.Scarce;
        if (target.Terrain == HexTerrain.Lake || HasRiver(target))
            return FreshWaterLevel.Abundant;

        bool IsAdjacent(HexTile tile) => cell.IsAdjacentTo(tile.Coord);
        if (nearby.Values.Any(tile => tile.Terrain == HexTerrain.Lake && IsAdjacent(tile)))
            return FreshWaterLevel.Abundant;
        return nearby.Values.Any(tile => tile.Terrain == HexTerrain.Lake ||
            IsAdjacent(tile) && (tile.Terrain == HexTerrain.Ocean || HasRiver(tile)))
            ? FreshWaterLevel.Ordinary : FreshWaterLevel.Scarce;

        bool HasRiver(HexTile tile) => !HexNavigation.IsWater(tile) &&
            tile.Coord.Neighbors().Any(next => nearby.TryGetValue(next, out var other) &&
                !HexNavigation.IsWater(other) &&
                RegionGeometry.HasRiverEdge(map, tile.Coord, next));
    }
}
