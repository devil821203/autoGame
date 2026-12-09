using System.Buffers.Binary;
using System.Security.Cryptography;
using Cultivation.Domain;

namespace Cultivation.Simulation;

// Produces a detached terrain draft. World publication is a separate operation.
public sealed class HexChunkGeneration(ulong seed, int generatorVersion)
{
    public ulong SampleCell(HexCoord cell) => Sample(0, cell, default);

    public ulong SampleEdge(HexCoord from, HexCoord to)
    {
        if (!from.IsAdjacentTo(to))
            throw new ArgumentException("A terrain edge must join adjacent cells.", nameof(to));

        if (from.Q > to.Q || (from.Q == to.Q && from.R > to.R))
            (from, to) = (to, from);
        return Sample(1, from, to);
    }

    public IReadOnlyList<HexTile> PrepareExpansion(
        IReadOnlyList<HexTile> existing, int chunkQ, int chunkR, int width, int height,
        Func<HexCoord, ulong, HexTile> terrain) =>
        PrepareExpansion(existing, [(chunkQ, chunkR)], width, height, terrain);

    public IReadOnlyList<HexTile> PrepareExpansion(
        IReadOnlyList<HexTile> existing, IReadOnlyCollection<(int Q, int R)> chunks, int width, int height,
        Func<HexCoord, ulong, HexTile> terrain)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(chunks);
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(generatorVersion);
        if (chunks.Count == 0) throw new ArgumentException("At least one chunk must be selected.", nameof(chunks));

        var requested = chunks.ToHashSet();
        if (requested.Count != chunks.Count) throw new ArgumentException("Duplicate chunk in expansion.", nameof(chunks));
        var origins = requested.OrderBy(chunk => chunk.R).ThenBy(chunk => chunk.Q)
            .Select(chunk => new HexCoord(checked(chunk.Q * width), checked(chunk.R * height))).ToArray();
        foreach (var origin in origins)
        {
            _ = checked(origin.Q + (width - 1));
            _ = checked(origin.R + (height - 1));
        }
        foreach (var tile in existing)
        {
            var address = HexChunkAddress.FromCell(tile.Coord, width, height);
            if (requested.Contains((address.ChunkQ, address.ChunkR)))
                throw new InvalidOperationException("A chunk draft must not overwrite an existing cell.");
        }

        var draft = new List<HexTile>(checked(existing.Count + requested.Count * width * height));
        draft.AddRange(existing);
        foreach (var origin in origins)
        for (int r = 0; r < height; r++)
        for (int q = 0; q < width; q++)
        {
            var coordinate = new HexCoord(origin.Q + q, origin.R + r);
            var tile = terrain(coordinate, SampleCell(coordinate));
            if (tile is null || tile.Coord != coordinate || !Enum.IsDefined(tile.Terrain) ||
                tile.PlaceId is not null || tile.Settlement is not null || tile.LocalOrganizationId is not null)
                throw new InvalidDataException($"Invalid base terrain at {coordinate}.");
            draft.Add(tile);
        }
        return draft.AsReadOnly();
    }

    private ulong Sample(byte channel, HexCoord first, HexCoord second)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(generatorVersion);
        Span<byte> key = stackalloc byte[29];
        BinaryPrimitives.WriteUInt64LittleEndian(key, seed);
        BinaryPrimitives.WriteInt32LittleEndian(key[8..], generatorVersion);
        key[12] = channel;
        BinaryPrimitives.WriteInt32LittleEndian(key[13..], first.Q);
        BinaryPrimitives.WriteInt32LittleEndian(key[17..], first.R);
        BinaryPrimitives.WriteInt32LittleEndian(key[21..], second.Q);
        BinaryPrimitives.WriteInt32LittleEndian(key[25..], second.R);
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(key, digest);
        return BinaryPrimitives.ReadUInt64LittleEndian(digest);
    }
}
