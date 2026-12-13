namespace Cultivation.Domain;

public sealed record DemoWildlifeDangerRules(int Plains, int Desert, int ForestBonus, int MountainBonus,
    int DenStrength, int DenFalloffPerHex, int ClosedDenDecayPerDay)
{
    public const string ConfigurationPath = "world/playable-demo-wildlife.json";

    public void Validate()
    {
        if (Plains is < 0 or > 100 || Desert is < 0 or > 100 || ForestBonus is < 0 or > 100 ||
            MountainBonus is < 0 or > 100 || DenStrength is <= 0 or > 100 ||
            DenFalloffPerHex is <= 0 or > 100 || ClosedDenDecayPerDay is <= 0 or > 100)
            throw new InvalidDataException($"{ConfigurationPath}: invalid terrain or den danger values");
    }
}

public static class DemoWildlifeDanger
{
    public static int? At(WorldState world, HexTile tile)
    {
        if (world.HexMap?.DemoWildlifeDanger is not { } rules || world.Time is not { } time)
            return null;
        if (HexNavigation.IsWater(tile)) return 0;
        int terrain = (tile.Terrain == HexTerrain.Desert ? rules.Desert : rules.Plains) +
            (tile.Forest ? rules.ForestBonus : 0) + (tile.Mountain ? rules.MountainBonus : 0);
        int strongestDen = 0;
        foreach (var den in world.HexMap.NodeHistory ?? [])
        {
            if (den.Kind != HexWorldNodeKind.MonsterDen || den.CreatedAt > world.Clock.Tick) continue;
            long distance = den.Anchor.DistanceTo(tile.Coord);
            long contribution = rules.DenStrength - distance * rules.DenFalloffPerHex;
            if (contribution <= strongestDen) continue;
            if (den.ClosedAt is long closed && closed <= world.Clock.Tick)
            {
                if (distance == 0) continue;
                // A closure removes the source at its anchor. Ambient danger in
                // neighboring hexes drops with the shared calendar.
                long days = (world.Clock.Tick - closed) / time.Rules.TicksPerDay;
                if (days > contribution / rules.ClosedDenDecayPerDay) continue;
                contribution -= days * rules.ClosedDenDecayPerDay;
            }
            strongestDen = Math.Max(strongestDen, (int)contribution);
        }
        return Math.Min(100, terrain + strongestDen);
    }
}
