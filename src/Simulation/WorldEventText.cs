using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class WorldEventText
{
    private static readonly ConditionalWeakTable<WorldState, DetailPool> Pools = new();

    internal static string ForDecision(WorldState world, string detail) =>
        detail.Length >= DetailPool.MinimumLength ? Pools.GetValue(world, static _ => new()).Get(detail) : detail;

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
        internal const int MinimumLength = 512;
        private const int MaximumLength = 16_384;
        private const int CharacterLimit = 16_000_000;
        private const int EntryLimit = 8_192;
        private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);
        private int characters;

        internal string Get(string detail)
        {
            if (detail.Length is < MinimumLength or > MaximumLength) return detail;
            // Snapshots may share the pool, but it only canonicalizes immutable string values.
            lock (values)
            {
                if (values.TryGetValue(detail, out var existing)) return existing;
                if (values.Count < EntryLimit && detail.Length <= CharacterLimit - characters)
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
