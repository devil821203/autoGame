using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Cultivation.Persistence;

internal sealed class SnapshotAction(string actionId)
{
    private enum Section { Other, Events, Ledger, Processed }
    private readonly byte[] sought = Encoding.UTF8.GetBytes(actionId);
    private readonly List<RowRange> ranges = [];
    private readonly HashSet<Section> sections = [];
    private Section section;
    private long rowStart;
    private bool actionValue;
    private bool rowMatches;
    private long processedCount;

    internal static void Run(string path, string actionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);
        var audit = new SnapshotAction(actionId);
        long began = Stopwatch.GetTimestamp();
        var verified = SqliteWorldStore.InspectSegmentedPayload(path, stream => SnapshotJsonTokens.Read(stream, audit.Inspect));
        if (audit.sections.Count != 3) throw new InvalidDataException("A required snapshot history array is missing.");
        var events = new List<JsonElement>();
        var ledger = new List<JsonElement>();
        if (audit.ranges.Count > 0)
        {
            var extracted = SqliteWorldStore.InspectSegmentedPayload(path, stream => audit.Extract(stream, events, ledger));
            if (verified != extracted) throw new InvalidDataException("Snapshot changed during action inspection.");
        }
        using var process = Process.GetCurrentProcess();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            ActionId = actionId, verified.PayloadBytes, verified.Sha256, audit.processedCount,
            Events = events, Ledger = ledger, Milliseconds = Stopwatch.GetElapsedTime(began).TotalMilliseconds,
            PeakWorkingSetBytes = process.PeakWorkingSet64
        }));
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
            if (depth == 2 && token == JsonTokenType.String && reader.ValueTextEquals(sought)) processedCount++;
            return;
        }
        if (depth == 2 && token == JsonTokenType.StartObject)
        {
            rowStart = offset + reader.TokenStartIndex;
            rowMatches = false;
            return;
        }
        if (depth == 2 && token == JsonTokenType.EndObject && rowMatches)
            ranges.Add(new(rowStart, checked((int)(offset + reader.BytesConsumed - rowStart)), section));
        if (actionValue && token == JsonTokenType.String && reader.ValueTextEquals(sought)) rowMatches = true;
        actionValue = depth == 3 && token == JsonTokenType.PropertyName && reader.ValueTextEquals("ActionId"u8);
    }

    private void Extract(Stream stream, List<JsonElement> events, List<JsonElement> ledger)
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
            (range.Section == Section.Events ? events : ledger).Add(row);
            offset += range.Length;
        }
        stream.CopyTo(Stream.Null);
    }

    private readonly record struct RowRange(long Offset, int Length, Section Section);
}
