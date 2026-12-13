namespace Cultivation.Domain;

public readonly record struct SpiritVein(HexCoord Center, int Grade);
public sealed record DemoSpiritFieldRules(int VeinGrade, int AmbientCapacity, int CapacityPerLevel, int RecoveryPerDay,
    int MeditationCost, int ExperiencePercentPerLevel)
{
    public const string ConfigurationPath = "world/playable-demo-spirit-field.json";

    public void Validate()
    {
        if (VeinGrade is < 1 or > 30 || AmbientCapacity is < 1 or > 100_000 || CapacityPerLevel is < 1 or > 1000 ||
            RecoveryPerDay is < 1 or > 100_000 || MeditationCost < 1 || MeditationCost > AmbientCapacity ||
            ExperiencePercentPerLevel is < 0 or > 100)
            throw new InvalidDataException($"{ConfigurationPath}: invalid vein grade, capacity, recovery or meditation cost");
    }
}

public sealed record SpiritCellStock(HexCoord Cell, long Remaining, long Day);
public sealed class DemoSpiritFieldState
{
    public required DemoSpiritFieldRules Rules { get; init; }
    public required SpiritVein[] Veins { get; init; }
    public Dictionary<string, SpiritCellStock> Cells { get; init; } = new(StringComparer.Ordinal);
}

public static class SpiritualEnergy
{
    public static int BaseLevel(HexCoord cell, IEnumerable<SpiritVein> veins)
    {
        int highest = 0;
        foreach (var vein in veins)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(vein.Grade);
            long level = vein.Grade - cell.DistanceTo(vein.Center);
            if (level > highest) highest = (int)level;
        }
        return highest;
    }

    // Requests use the supplied equipment order. All devices draw from the same cell.
    public static (long Remaining, long[] Drawn) Settle(long stock, long capacity,
        long recovery, long reserve, IReadOnlyList<long> requests)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        ArgumentOutOfRangeException.ThrowIfNegative(recovery);
        if (stock < 0 || stock > capacity) throw new ArgumentOutOfRangeException(nameof(stock));
        if (reserve < 0 || reserve > capacity) throw new ArgumentOutOfRangeException(nameof(reserve));
        long available = stock + Math.Min(recovery, capacity - stock);
        var drawn = new long[requests.Count];
        for (int i = 0; i < requests.Count; i++)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(requests[i]);
            drawn[i] = Math.Min(requests[i], Math.Max(0, available - reserve));
            available -= drawn[i];
        }
        return (available, drawn);
    }
}
