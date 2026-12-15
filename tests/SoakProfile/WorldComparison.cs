using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

internal static class WorldComparison
{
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

    private static string[] Changed(object before, object after, Type type) => type.GetProperties()
        .Where(property => property.GetCustomAttribute<JsonIgnoreAttribute>() is null &&
            Fingerprint(property.GetValue(before)) != Fingerprint(property.GetValue(after)))
        .Select(property => property.Name).ToArray();

    private static string Fingerprint(object? value)
    {
        using var hasher = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, hasher, CryptoStreamMode.Write);
        JsonSerializer.Serialize(stream, value);
        stream.FlushFinalBlock();
        return Convert.ToHexString(hasher.Hash!);
    }
}
