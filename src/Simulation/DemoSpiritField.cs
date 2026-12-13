using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoSpiritField
{
    public static SpiritFieldView? AtCurrentPosition(WorldState world, CharacterState actor)
    {
        return world.HexMap is { DemoSpiritField: not null } map && world.Time is not null
            ? At(world, HexNavigation.Position(map, actor)) : null;
    }

    public static SpiritFieldView? At(WorldState world, HexCoord cell) =>
        world.HexMap?.DemoSpiritField is { } field && world.Time is { } time
            ? SpiritualEnergy.ReadField(field, cell, world.Clock.Tick / time.Rules.TicksPerDay) : null;

    internal static bool CanMeditate(WorldState world, CharacterState actor) =>
        world.HexMap?.DemoSpiritField is not { } field || AtCurrentPosition(world, actor)?.Available >= field.Rules.MeditationCost;

    internal static bool PayMeditation(WorldState world, CharacterState actor, string actionId, out decimal growthMultiplier)
    {
        growthMultiplier = 1;
        if (world.HexMap is not { DemoSpiritField: { } field } map) return true;
        var point = HexNavigation.Position(map, actor);
        long day = world.Clock.Tick / world.Time!.Rules.TicksPerDay;
        var before = SpiritualEnergy.ReadField(field, point, day);
        if (before.Available < field.Rules.MeditationCost) return false;
        long remaining = Withdraw(field, point, day, before, field.Rules.MeditationCost, 0);
        growthMultiplier += (decimal)before.EffectiveLevel * field.Rules.ExperiencePercentPerLevel / 100;
        ActionExecutor.Emit(world, actionId, "MeditationSpiritEnergySpent",
            FormattableString.Invariant($"{actor.Id}|{point}|{field.Rules.MeditationCost}|{remaining}"));
        return true;
    }

    internal static long Withdraw(DemoSpiritFieldState field, HexCoord point, long day, SpiritFieldView before, long amount, long reserve)
    {
        if (before != SpiritualEnergy.ReadField(field, point, day))
            throw new InvalidOperationException("Spiritual energy changed before withdrawal");
        var settlement = SpiritualEnergy.Settle(before.Available, before.Capacity, 0, reserve, [amount]);
        if (settlement.Drawn[0] != amount) throw new InvalidOperationException("Spiritual energy changed before withdrawal");
        field.Cells[point.ToString()] = new(point, settlement.Remaining, day);
        return settlement.Remaining;
    }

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
                stored.Remaining > SpiritualEnergy.FieldCapacity(field.Rules, SpiritualEnergy.BaseLevel(stored.Cell, field.Veins)))
                throw new InvalidDataException("Invalid Demo spiritual energy stock");
    }
}
