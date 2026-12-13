namespace Cultivation.Domain;

public sealed record HexRiverReach(HexCoord From, HexCoord To);

public sealed class HexRiverNetwork
{
    private IReadOnlyDictionary<HexCoord, HexCoord>? downstream;

    public HexRiverNetwork(IReadOnlyList<HexRiverReach> reaches) => Reaches = Array.AsReadOnly(reaches.ToArray());

    public IReadOnlyList<HexRiverReach> Reaches { get; }

    internal bool ContainsEdge(HexCoord from, HexCoord to)
    {
        var courses = downstream ??= Reaches.ToDictionary(reach => reach.From, reach => reach.To);
        return courses.TryGetValue(from, out var end) && end == to || courses.TryGetValue(to, out end) && end == from;
    }
}
