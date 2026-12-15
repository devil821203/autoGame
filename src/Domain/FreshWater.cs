namespace Cultivation.Domain;

public enum FreshWaterLevel { Scarce, Ordinary, Abundant }

public static class FreshWater
{
    public static FreshWaterLevel At(HexMapState map, HexCoord cell)
    {
        var nearby = map.Tiles.Where(tile => cell.DistanceTo(tile.Coord) <= 2)
            .ToDictionary(tile => tile.Coord);
        return At(map, cell, nearby);
    }

    public static FreshWaterLevel At(HexMapState map, HexCoord cell, IReadOnlyDictionary<HexCoord, HexTile> tiles)
    {
        if (!tiles.TryGetValue(cell, out var target) || target.Terrain == HexTerrain.Ocean)
            return FreshWaterLevel.Scarce;
        if (target.Terrain == HexTerrain.Lake || HasRiver(target))
            return FreshWaterLevel.Abundant;

        bool ordinary = false;
        for (int index = 0; index < HexCoord.NeighborCount; index++)
        {
            if (!cell.TryNeighbor(index, out var neighbor)) continue;
            if (tiles.TryGetValue(neighbor, out var tile))
            {
                if (tile.Terrain == HexTerrain.Lake) return FreshWaterLevel.Abundant;
                ordinary |= tile.Terrain == HexTerrain.Ocean || HasRiver(tile);
            }
            if (ordinary) continue;
            for (int outer = 0; outer < HexCoord.NeighborCount && !ordinary; outer++)
                if (neighbor.TryNeighbor(outer, out var edge) && edge.DistanceTo(cell) == 2 &&
                    tiles.TryGetValue(edge, out var lake) && lake.Terrain == HexTerrain.Lake)
                    ordinary = true;
        }
        return ordinary ? FreshWaterLevel.Ordinary : FreshWaterLevel.Scarce;

        bool HasRiver(HexTile tile)
        {
            if (HexNavigation.IsWater(tile)) return false;
            for (int index = 0; index < HexCoord.NeighborCount; index++)
                if (tile.Coord.TryNeighbor(index, out var next) && tiles.TryGetValue(next, out var other) &&
                    !HexNavigation.IsWater(other) && RegionGeometry.HasRiverEdge(map, tile.Coord, next))
                    return true;
            return false;
        }
    }
}
