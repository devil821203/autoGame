using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class WorldEventText
{
    private static readonly ConditionalWeakTable<WorldState, DetailPool> Pools = new();

    internal static string ForRepeatedEvent(WorldState world, string detail) =>
        DetailPool.CanShare(detail) ? Pools.GetValue(world, static _ => new()).Get(detail) : detail;

    internal static void Share(WorldState source, WorldState clone)
    {
        if (Pools.TryGetValue(source, out var pool)) Pools.Add(clone, pool);
    }

    internal static WorldState Read(Stream payload)
    {
        var pool = new DetailPool();
        var converter = new DetailConverter(pool);
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == typeof(WorldEvent))
                info.Properties.Single(property => property.Name == nameof(WorldEvent.Detail)).CustomConverter = converter;
        });
        var world = JsonSerializer.Deserialize<WorldState>(payload, new JsonSerializerOptions { TypeInfoResolver = resolver })
            ?? throw new InvalidDataException("Empty world.");
        Pools.Add(world, pool);
        return world;
    }

    private sealed class DetailPool
    {
        private const int MinimumLength = 16;
        private const int LongDetailLength = 512;
        private const int MaximumLength = 16_384;
        private readonly TextPool shortDetails = new(1_024, 128_000);
        private readonly TextPool longDetails = new(8_192, 16_000_000);

        internal static bool CanShare(string detail) => detail.Length is >= MinimumLength and <= MaximumLength;

        internal string Get(string detail)
        {
            if (!CanShare(detail)) return detail;
            // Keep short phase messages from filling the space for long decision reports.
            return (detail.Length < LongDetailLength ? shortDetails : longDetails).Get(detail);
        }
    }

    private sealed class TextPool(int entryLimit, int characterLimit)
    {
        private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);
        private int characters;

        internal string Get(string detail)
        {
            // Snapshots may share the pool, but it only canonicalizes immutable string values.
            lock (values)
            {
                if (values.TryGetValue(detail, out var existing)) return existing;
                if (values.Count < entryLimit && detail.Length <= characterLimit - characters)
                {
                    values.Add(detail, detail);
                    characters += detail.Length;
                }
                return detail;
            }
        }
    }

    private sealed class DetailConverter(DetailPool pool) : JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.GetString() is { } detail ? pool.Get(detail) : null;

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }
}
