using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

internal static class WorldComparison
{
    internal static void CompareDecisionDetails(string detailed, string compact)
    {
        var store = new SqliteWorldStore();
        var before = store.Load(detailed);
        var after = store.Load(compact);
        if (before.Time?.SummarizeDecisionDetails != false || after.Time?.SummarizeDecisionDetails != true)
            throw new InvalidDataException("Expected detailed and compact checkpoints in that order.");
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(type =>
        {
            if (type.Type == typeof(ActionIntent) || type.Type == typeof(DecisionTrace) || type.Type == typeof(WorldTimeState))
            {
                string diagnostic = type.Type == typeof(ActionIntent) ? nameof(ActionIntent.DecisionDetail) :
                    type.Type == typeof(DecisionTrace) ? nameof(DecisionTrace.Detail) : nameof(WorldTimeState.SummarizeDecisionDetails);
                type.Properties.Single(property => property.Name == diagnostic).ShouldSerialize = static (_, _) => false;
            }
            if (type.Type == typeof(WorldEvent))
                type.Properties.Single(property => property.Name == nameof(WorldEvent.Detail)).Get = value =>
                    value is WorldEvent { Kind: "Decision" } ? "" : ((WorldEvent)value).Detail;
        });
        var options = new JsonSerializerOptions { TypeInfoResolver = resolver };
        var fullDigest = Fingerprint(before, options);
        var compactDigest = Fingerprint(after, options);
        bool equal = fullDigest == compactDigest;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Equal = equal, FullDigest = fullDigest, CompactDigest = compactDigest,
            Seed = before.HexMap?.Regional?.Seed, Seconds = before.Time.DiscreteEvents?.WorldTime,
            Events = before.Events.Count, LedgerRows = before.Ledger.Count, Decisions = before.Time.EventDecisions?.Evaluations,
            DetailedBytes = new FileInfo(detailed).Length, CompactBytes = new FileInfo(compact).Length,
            ChangedRootFields = equal ? [] : Changed(before, after, typeof(WorldState), options),
            ChangedTimeFields = equal ? [] : Changed(before.Time, after.Time, typeof(WorldTimeState), options)
        }));
        if (!equal) throw new InvalidDataException("Decision summary mode changed fields beyond the measured diagnostics.");
    }

    internal static void Run(string reference, string candidate)
    {
        var store = new SqliteWorldStore();
        var before = store.Load(reference);
        var after = store.Load(candidate);
        string expected = WorldCodec.Digest(before);
        string actual = WorldCodec.Digest(after);
        var referenceContent = before.Time?.Content;
        var candidateContent = after.Time?.Content;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Seed = before.HexMap?.Regional?.Seed,
            CandidateSeed = after.HexMap?.Regional?.Seed,
            ReferenceSeconds = before.Time?.DiscreteEvents?.WorldTime,
            CandidateSeconds = after.Time?.DiscreteEvents?.WorldTime,
            ReferenceDigest = expected, CandidateDigest = actual, Equal = expected == actual,
            ReferenceContent = referenceContent is null ? null : ContentProfile.Fingerprint(referenceContent),
            CandidateContent = candidateContent is null ? null : ContentProfile.Fingerprint(candidateContent),
            ChangedContentFiles = referenceContent is null || candidateContent is null ? null :
                referenceContent.FileHashes.Keys.Union(candidateContent.FileHashes.Keys, StringComparer.Ordinal)
                    .Select(path => new { Path = path, Reference = referenceContent.FileHashes.GetValueOrDefault(path),
                        Candidate = candidateContent.FileHashes.GetValueOrDefault(path) })
                    .Where(file => file.Reference != file.Candidate).ToArray(),
            ChangedRootFields = expected == actual ? [] : Changed(before, after, typeof(WorldState)),
            ChangedTimeFields = expected == actual || before.Time is null || after.Time is null
                ? [] : Changed(before.Time, after.Time, typeof(WorldTimeState))
        }));
    }

    private static string[] Changed(object before, object after, Type type, JsonSerializerOptions? options = null) => type.GetProperties()
        .Where(property => property.GetCustomAttribute<JsonIgnoreAttribute>() is null &&
            Fingerprint(property.GetValue(before), options) != Fingerprint(property.GetValue(after), options))
        .Select(property => property.Name).ToArray();

    private static string Fingerprint(object? value, JsonSerializerOptions? options = null)
    {
        using var hasher = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, hasher, CryptoStreamMode.Write);
        JsonSerializer.Serialize(stream, value, options);
        stream.FlushFinalBlock();
        return Convert.ToHexString(hasher.Hash!);
    }
}
