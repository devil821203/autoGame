using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Cultivation.Domain;

public static class DemoNpcAppearance
{
    public const string ConfigurationPath = "characters/playable-demo-npc-appearances.json";

    public static bool IsAppearanceId(string? id) => id is { Length: >= 1 and <= 64 } &&
        id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-');

    public static string? Select(WorldState world, string actorId)
    {
        if (world.DemoNpcAppearancePool is not { Length: > 0 } pool || world.HexMap?.Regional is not { } regional)
            return null;
        string key = FormattableString.Invariant($"demo-appearance:1:{regional.Seed}:{actorId}");
        uint choice = BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return pool[(int)(choice % (uint)pool.Length)];
    }
}
