namespace Cultivation.Domain;

public sealed record DemoWildlifeDangerRules(int Plains, int Desert, int ForestBonus, int MountainBonus,
    int DenStrength, int DenFalloffPerHex, int ClosedDenDecayPerDay,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoPredatorEncounterRules? HuntEncounter = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    int DangerPerSpiritLevel = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoDenGrowthRules? DenGrowth = null)
{
    public const string ConfigurationPath = "world/playable-demo-wildlife.json";

    public void Validate()
    {
        if (Plains is < 0 or > 100 || Desert is < 0 or > 100 || ForestBonus is < 0 or > 100 ||
            MountainBonus is < 0 or > 100 || DenStrength is <= 0 or > 100 ||
            DenFalloffPerHex is <= 0 or > 100 || ClosedDenDecayPerDay is <= 0 or > 100 ||
            DangerPerSpiritLevel is < 0 or > 100)
            throw new InvalidDataException($"{ConfigurationPath}: invalid terrain or den danger values");
        HuntEncounter?.Validate();
        if (DenGrowth is { } growth && (HuntEncounter is null ||
            growth.MinimumDanger is < 1 or > 100 || growth.MaximumActiveDensPerRegion is < 1 or > 10 ||
            growth.Ambient is { } ambient &&
            (ambient.MinimumDanger is < 1 or > 100 || ambient.CheckEveryDays is < 1 or > 120)))
            throw new InvalidDataException($"{ConfigurationPath}: invalid den growth values");
    }
}

public sealed record DemoDenGrowthRules(int MinimumDanger, int MaximumActiveDensPerRegion,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoAmbientDenRules? Ambient = null);

public sealed record DemoAmbientDenRules(int MinimumDanger, int CheckEveryDays);

public sealed record DemoPredatorEncounterRules(int MinimumDanger, int MaximumChancePercent, int WolfHealth,
    int WolfAttack, int WolfDefense,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    int DefeatedWolfDangerReduction = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? TravelMaximumChancePercent = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoSpiritWolfRules? SpiritWolf = null)
{
    internal void Validate()
    {
        if (MinimumDanger is < 1 or >= 100 || MaximumChancePercent is < 1 or > 100 ||
            WolfHealth is < 1 or > 100 || WolfAttack is < 0 or > 1000 || WolfDefense is < 0 or > 1000 ||
            DefeatedWolfDangerReduction is < 0 or > 100 || TravelMaximumChancePercent is < 1 or > 100)
            throw new InvalidDataException($"{DemoWildlifeDangerRules.ConfigurationPath}: invalid HuntEncounter values");
        if (SpiritWolf is { } spirit && (spirit.MaximumRank is < 1 or > 30 || spirit.HealthPerRank is < 1 or > 99 ||
            spirit.AttackPerRank is < 0 or > 1000 || spirit.DefensePerRank is < 0 or > 1000 ||
            WolfHealth + spirit.MaximumRank * spirit.HealthPerRank > 100 ||
            WolfAttack + spirit.MaximumRank * spirit.AttackPerRank > 1000 ||
            WolfDefense + spirit.MaximumRank * spirit.DefensePerRank > 1000 || spirit.GrowthIntervalDays is < 0 or > 120 ||
            spirit.RetreatHealthPercent is < 0 or > 50))
            throw new InvalidDataException($"{DemoWildlifeDangerRules.ConfigurationPath}: invalid ranked spirit wolves");
    }

    public int Chance(int danger, bool travel = false) =>
        Math.Max(0, danger - MinimumDanger) * (travel ? TravelMaximumChancePercent ?? 0 : MaximumChancePercent) / (100 - MinimumDanger);

    public static string PopulationId(HexCoord cell) => "hunt-wolves:" + cell;
}

public sealed record DemoSpiritWolfRules(int MaximumRank, int HealthPerRank, int AttackPerRank, int DefensePerRank,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    int GrowthIntervalDays = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    int RetreatHealthPercent = 0);

public static class DemoWildlifeDanger
{
    public static int AmbientAt(HexMapState map, HexTile tile, DemoWildlifeDangerRules rules, long day)
    {
        if (HexNavigation.IsWater(tile)) return 0;
        int terrain = (tile.Terrain == HexTerrain.Desert ? rules.Desert : rules.Plains) +
            (tile.Forest ? rules.ForestBonus : 0) + (tile.Mountain ? rules.MountainBonus : 0);
        int spirit = rules.DangerPerSpiritLevel > 0 && map.DemoSpiritField is { } field
            ? SpiritualEnergy.ReadField(field, tile.Coord, day).EffectiveLevel * rules.DangerPerSpiritLevel
            : 0;
        return Math.Min(100, terrain + spirit);
    }

    public static int? At(WorldState world, HexTile tile)
    {
        if (world.HexMap?.DemoWildlifeDanger is not { } rules || world.Time is not { } time)
            return null;
        if (HexNavigation.IsWater(tile)) return 0;
        long day = world.Clock.Tick / time.Rules.TicksPerDay;
        int ambient = AmbientAt(world.HexMap, tile, rules, day);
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
        int danger = Math.Min(100, ambient + strongestDen);
        if (rules.HuntEncounter is { DefeatedWolfDangerReduction: > 0 } encounters &&
            world.HexMap.Ecology is { } ecology && ecology.Populations.Any(group => group.Count == 0 && group.Cell == tile.Coord &&
                group.Species == "wolf" && group.Capacity == 1 && group.Id == DemoPredatorEncounterRules.PopulationId(tile.Coord)))
            danger = Math.Max(0, danger - encounters.DefeatedWolfDangerReduction);
        return danger;
    }
}
