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
        var details = new PooledStringConverter(pool.Get);
        var tags = new PooledStringConverter(new TextPool(2_048, 128_000).Get);
        var accounts = new PooledStringConverter(new TextPool(8_192, 512_000).Get);
        var actors = new PooledStringConverter(new TextPool(4_096, 128_000).Get);
        var actionIds = new PooledStringConverter(new RecentActionIds().Get);
        string? lastDictionaryKey = null;
        var indexedActionIds = new PooledStringConverter(id =>
            string.Equals(lastDictionaryKey, id, StringComparison.Ordinal) ? lastDictionaryKey! : id);
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == typeof(WorldEvent))
            {
                foreach (var property in info.Properties)
                {
                    if (property.Name == nameof(WorldEvent.Detail)) property.CustomConverter = details;
                    if (property.Name == nameof(WorldEvent.Kind)) property.CustomConverter = tags;
                    if (property.Name == nameof(WorldEvent.ActionId)) property.CustomConverter = actionIds;
                }
            }
            if (info.Type == typeof(LedgerEntry))
            {
                foreach (var property in info.Properties)
                {
                    if (property.Name is nameof(LedgerEntry.ResourceId) or nameof(LedgerEntry.Reason))
                        property.CustomConverter = tags;
                    if (property.Name is nameof(LedgerEntry.From) or nameof(LedgerEntry.To))
                        property.CustomConverter = accounts;
                    if (property.Name == nameof(LedgerEntry.ActionId)) property.CustomConverter = actionIds;
                }
            }
            if (info.Type == typeof(ActionInstance))
            {
                foreach (var property in info.Properties)
                {
                    if (property.Name == nameof(ActionInstance.Id)) property.CustomConverter = indexedActionIds;
                    if (property.Name is nameof(ActionInstance.ActorId) or nameof(ActionInstance.WorkerId))
                        property.CustomConverter = actors;
                    if (property.Name == nameof(ActionInstance.ResourceId)) property.CustomConverter = tags;
                }
            }
            if (info.Type == typeof(ActionTransition))
                info.Properties.Single(property => property.Name == nameof(ActionTransition.Reason)).CustomConverter = tags;
            if (info.Type == typeof(ActionPointCharge))
            {
                foreach (var property in info.Properties)
                {
                    if (property.Name == nameof(ActionPointCharge.ActorId)) property.CustomConverter = actors;
                    if (property.Name == nameof(ActionPointCharge.ActionId)) property.CustomConverter = actionIds;
                }
            }
        });
        var options = new JsonSerializerOptions { TypeInfoResolver = resolver };
        // The action map's key precedes the same ID in its value. Keep the framework's streaming dictionary reader.
        options.Converters.Add(new PooledStringConverter(key => lastDictionaryKey = key, keysOnly: true));
        var world = JsonSerializer.Deserialize<WorldState>(payload, options)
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

    private sealed class RecentActionIds
    {
        private readonly string?[] slots = new string[4_096];

        internal string Get(string id)
        {
            // Adjacent history rows often belong to the same action. Collisions only affect reuse.
            if (id.Length > 256) return id;
            int slot = StringComparer.Ordinal.GetHashCode(id) & (slots.Length - 1);
            if (string.Equals(slots[slot], id, StringComparison.Ordinal))
                return slots[slot]!;
            slots[slot] = id;
            return id;
        }
    }

    private sealed class PooledStringConverter(Func<string, string> share, bool keysOnly = false) : JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            string? value = reader.GetString();
            return keysOnly || value is null ? value : share(value);
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);

        public override string ReadAsPropertyName(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            share(reader.GetString()!);

        public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WritePropertyName(value);
    }
}
