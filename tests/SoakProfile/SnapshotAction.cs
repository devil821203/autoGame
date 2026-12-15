using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Cultivation.Persistence;

internal sealed class SnapshotAction
{
    private enum Section { Other, Events, Ledger, Processed }
    private readonly Match[] matches;
    private readonly Dictionary<int, Match[]> matchesByLength;
    private readonly List<RowRange> ranges = [];
    private readonly HashSet<Section> sections = [];
    private Section section;
    private long rowStart;
    private bool actionValue;
    private Match? rowMatch;

    private SnapshotAction(string[] actionIds)
    {
        matches = actionIds.Select(id => new Match(id, Encoding.UTF8.GetBytes(id))).ToArray();
        matchesByLength = matches.GroupBy(match => match.Utf8.Length)
            .ToDictionary(group => group.Key, group => group.ToArray());
    }

    internal static void Run(string path, string[] actionIds, bool single)
    {
        foreach (string id in actionIds) ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (actionIds.Distinct(StringComparer.Ordinal).Count() != actionIds.Length)
            throw new ArgumentException("Action IDs must be distinct.");
        var audit = new SnapshotAction(actionIds);
        long began = Stopwatch.GetTimestamp();
        var verified = SqliteWorldStore.InspectSegmentedPayload(path, stream => SnapshotJsonTokens.Read(stream, audit.Inspect));
        if (audit.sections.Count != 3) throw new InvalidDataException("A required snapshot history array is missing.");
        if (audit.ranges.Count > 0)
        {
            var extracted = SqliteWorldStore.InspectSegmentedPayload(path, audit.Extract);
            if (verified != extracted) throw new InvalidDataException("Snapshot changed during action inspection.");
        }
        using var process = Process.GetCurrentProcess();
        double milliseconds = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
        long peak = process.PeakWorkingSet64;
        if (single)
        {
            var match = audit.matches[0];
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                match.ActionId, verified.PayloadBytes, verified.Sha256, match.ProcessedCount, match.Events, match.Ledger,
                Milliseconds = milliseconds, PeakWorkingSetBytes = peak
            }));
            return;
        }
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            verified.PayloadBytes, verified.Sha256,
            Actions = audit.matches.Select(match => new { match.ActionId, match.ProcessedCount, match.Events, match.Ledger }),
            Milliseconds = milliseconds, PeakWorkingSetBytes = peak
        }));
    }

    private Match? Find(ref Utf8JsonReader reader)
    {
        if (matches.Length == 1) return reader.ValueTextEquals(matches[0].Utf8) ? matches[0] : null;
        var candidates = reader.ValueIsEscaped || reader.HasValueSequence ? matches : matchesByLength.GetValueOrDefault(reader.ValueSpan.Length);
        if (candidates is null) return null;
        foreach (var match in candidates)
            if (reader.ValueTextEquals(match.Utf8)) return match;
        return null;
    }

    private void Inspect(ref Utf8JsonReader reader, long offset)
    {
        var token = reader.TokenType;
        int depth = reader.CurrentDepth;
        if (depth == 1 && token == JsonTokenType.PropertyName)
        {
            section = reader.ValueTextEquals("Events"u8) ? Section.Events
                : reader.ValueTextEquals("Ledger"u8) ? Section.Ledger
                : reader.ValueTextEquals("ProcessedIntentIds"u8) ? Section.Processed : Section.Other;
            return;
        }
        if (section == Section.Other) return;
        if (depth == 1 && token == JsonTokenType.StartArray && !sections.Add(section))
            throw new InvalidDataException("Duplicate snapshot history array.");
        if (section == Section.Processed)
        {
            if (depth == 2 && token == JsonTokenType.String && Find(ref reader) is { } match) match.ProcessedCount++;
            return;
        }
        if (depth == 2 && token == JsonTokenType.StartObject)
        {
            rowStart = offset + reader.TokenStartIndex;
            rowMatch = null;
            return;
        }
        if (depth == 2 && token == JsonTokenType.EndObject && rowMatch is not null)
            ranges.Add(new(rowStart, checked((int)(offset + reader.BytesConsumed - rowStart)), section, rowMatch));
        if (actionValue && token == JsonTokenType.String) rowMatch = Find(ref reader);
        actionValue = depth == 3 && token == JsonTokenType.PropertyName && reader.ValueTextEquals("ActionId"u8);
    }

    private void Extract(Stream stream)
    {
        byte[] buffer = new byte[256 * 1024];
        long offset = 0;
        foreach (var range in ranges)
        {
            while (offset < range.Offset)
            {
                int count = (int)Math.Min(buffer.Length, range.Offset - offset);
                stream.ReadExactly(buffer.AsSpan(0, count));
                offset += count;
            }
            if (range.Length > buffer.Length) Array.Resize(ref buffer, range.Length);
            stream.ReadExactly(buffer.AsSpan(0, range.Length));
            var row = JsonSerializer.Deserialize<JsonElement>(buffer.AsSpan(0, range.Length));
            (range.Section == Section.Events ? range.Match.Events : range.Match.Ledger).Add(row);
            offset += range.Length;
        }
        stream.CopyTo(Stream.Null);
    }

    private sealed record Match(string ActionId, byte[] Utf8)
    {
        public long ProcessedCount { get; set; }
        public List<JsonElement> Events { get; } = [];
        public List<JsonElement> Ledger { get; } = [];
    }

    private readonly record struct RowRange(long Offset, int Length, Section Section, Match Match);
}
