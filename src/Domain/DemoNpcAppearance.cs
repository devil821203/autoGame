using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Cultivation.Domain;

public sealed record DemoAppearanceVariant(string Id, string Name, string BaseAppearanceId, int Version, string[] PartIds);
public sealed record DemoAppearanceSelection(string BaseAppearanceId, int Version, ImmutableArray<string> PartIds);

public static class DemoNpcAppearance
{
    public const string ConfigurationPath = "characters/playable-demo-npc-appearances.json";
    public const string VariantConfigurationPath = "characters/playable-demo-appearance-variants.json";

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

    public static CharacterState WithAppearance(WorldState world, CharacterState actor, string? id)
    {
        var variant = id is null ? null : world.DemoAppearanceVariants?.SingleOrDefault(choice => choice.Id == id);
        return actor with
        {
            DemoAppearanceId = id,
            DemoAppearanceParts = variant is null ? null : new(variant.BaseAppearanceId, variant.Version, variant.PartIds.ToImmutableArray())
        };
    }

    public static Dictionary<string, DemoAppearanceVariant> ValidateVariants(DemoAppearanceVariant[] variants)
    {
        var index = new Dictionary<string, DemoAppearanceVariant>(StringComparer.Ordinal);
        foreach (var variant in variants)
        {
            if (variant is null || !IsAppearanceId(variant.Id) || !IsAppearanceId(variant.BaseAppearanceId) ||
                string.IsNullOrWhiteSpace(variant.Name) || variant.Version < 1 || variant.PartIds is not { Length: > 0 } ||
                variant.PartIds.Any(id => !IsAppearanceId(id)) ||
                variant.PartIds.Distinct(StringComparer.Ordinal).Count() != variant.PartIds.Length ||
                !index.TryAdd(variant.Id, variant))
                throw new InvalidDataException($"{VariantConfigurationPath}: invalid or duplicate appearance outfit.");
        }
        if (index.Values.Any(variant => index.ContainsKey(variant.BaseAppearanceId)))
            throw new InvalidDataException($"{VariantConfigurationPath}: an outfit must reference a base appearance.");
        return index;
    }
}
