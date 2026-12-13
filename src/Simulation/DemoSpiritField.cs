using Cultivation.Domain;

namespace Cultivation.Simulation;

public sealed record SpiritFieldView(int EffectiveLevel, long Available, long Capacity);

public static class DemoSpiritField
{
    public static SpiritFieldView? AtCurrentPosition(WorldState world, CharacterState actor)
    {
        if (world.HexMap is not { DemoSpiritField: { } field } map || world.Time is not { } time) return null;
        return Read(field, HexNavigation.Position(map, actor), world.Clock.Tick / time.Rules.TicksPerDay);
    }

    internal static bool CanMeditate(WorldState world, CharacterState actor) =>
        world.HexMap?.DemoSpiritField is not { } field || AtCurrentPosition(world, actor)?.Available >= field.Rules.MeditationCost;

    internal static bool PayMeditation(WorldState world, CharacterState actor, string actionId, out decimal growthMultiplier)
    {
        growthMultiplier = 1;
        if (world.HexMap is not { DemoSpiritField: { } field } map) return true;
        var point = HexNavigation.Position(map, actor);
        long day = world.Clock.Tick / world.Time!.Rules.TicksPerDay;
        var before = Read(field, point, day);
        if (before.Available < field.Rules.MeditationCost) return false;
        long remaining = Withdraw(field, point, day, before, field.Rules.MeditationCost, 0);
        growthMultiplier += (decimal)before.EffectiveLevel * field.Rules.ExperiencePercentPerLevel / 100;
        ActionExecutor.Emit(world, actionId, "MeditationSpiritEnergySpent",
            FormattableString.Invariant($"{actor.Id}|{point}|{field.Rules.MeditationCost}|{remaining}"));
        return true;
    }

    internal static SpiritFieldView Read(DemoSpiritFieldState field, HexCoord point, long day)
    {
        int level = SpiritualEnergy.BaseLevel(point, field.Veins);
        long capacity = Capacity(field.Rules, level);
        var prior = field.Cells.GetValueOrDefault(point.ToString());
        long remaining = prior?.Remaining ?? capacity;
        long recovery = prior is null ? 0 : Math.Min(capacity, day - prior.Day) * field.Rules.RecoveryPerDay;
        long available = remaining + Math.Min(recovery, capacity - remaining);
        int effective = (int)((level * available + capacity - 1) / capacity);
        return new(effective, available, capacity);
    }

    internal static long Withdraw(DemoSpiritFieldState field, HexCoord point, long day, SpiritFieldView before, long amount, long reserve)
    {
        if (before != Read(field, point, day)) throw new InvalidOperationException("Spiritual energy changed before withdrawal");
        var settlement = SpiritualEnergy.Settle(before.Available, before.Capacity, 0, reserve, [amount]);
        if (settlement.Drawn[0] != amount) throw new InvalidOperationException("Spiritual energy changed before withdrawal");
        field.Cells[point.ToString()] = new(point, settlement.Remaining, day);
        return settlement.Remaining;
    }

    private static long Capacity(DemoSpiritFieldRules rules, int level) =>
        rules.AmbientCapacity + (long)rules.CapacityPerLevel * level;

    internal static void Validate(WorldState world, IReadOnlyDictionary<HexCoord, HexTile> tiles)
    {
        if (world.HexMap?.DemoSpiritField is not { } field) return;
        if (field.Rules is null) throw new InvalidDataException("Missing Demo spirit field rules");
        field.Rules.Validate();
        if (world.Time is not { Rules.TicksPerDay: > 0 } time || field.Veins is null || field.Cells is null ||
            field.Veins.Select(vein => vein.Center).Distinct().Count() != field.Veins.Length ||
            field.Veins.Any(vein => vein.Grade != field.Rules.VeinGrade || !tiles.ContainsKey(vein.Center)))
            throw new InvalidDataException("Invalid Demo spirit field calendar or veins");
        long day = world.Clock.Tick / time.Rules.TicksPerDay;
        foreach (var (key, stored) in field.Cells)
            if (stored is null || key != stored.Cell.ToString() || !tiles.ContainsKey(stored.Cell) || stored.Day < 0 ||
                stored.Day > day || stored.Remaining < 0 ||
                stored.Remaining > Capacity(field.Rules, SpiritualEnergy.BaseLevel(stored.Cell, field.Veins)))
                throw new InvalidDataException("Invalid Demo spiritual energy stock");
    }
}
