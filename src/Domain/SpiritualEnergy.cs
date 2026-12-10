namespace Cultivation.Domain;

public readonly record struct SpiritVein(HexCoord Center, int Grade);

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
