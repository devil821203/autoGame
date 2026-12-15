using System.Diagnostics;
using System.Text.Json;
using Cultivation.Persistence;

internal sealed class SnapshotCapacity
{
    private readonly Dictionary<string, Component> components = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Component> eventKinds = new(StringComparer.Ordinal);
    private string? component;
    private string? timeSection;
    private long componentStart;
    private long sectionStart;
    private long eventStart;
    private string? eventKind;
    private bool eventKindValue;

    internal static void Run(string path)
    {
        var audit = new SnapshotCapacity();
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        long began = Stopwatch.GetTimestamp();
        var payload = SqliteWorldStore.InspectSegmentedPayload(path, source => SnapshotJsonTokens.Read(source, audit.ReadToken));
        double elapsed = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
        process.Refresh();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            FileBytes = new FileInfo(path).Length, payload.PayloadBytes, payload.Sha256,
            FramingBytes = payload.PayloadBytes - audit.components.Where(entry => !entry.Key.StartsWith("Time.", StringComparison.Ordinal))
                .Sum(entry => entry.Value.Bytes),
            Milliseconds = elapsed, CpuMilliseconds = (process.TotalProcessorTime - cpu).TotalMilliseconds,
            PeakWorkingSetBytes = process.PeakWorkingSet64,
            Components = audit.components.OrderByDescending(entry => entry.Value.Bytes),
            HistoryEventsByKind = audit.eventKinds.OrderByDescending(entry => entry.Value.Bytes)
        }));
    }

    private void ReadToken(ref Utf8JsonReader reader, long offset)
    {
        int depth = reader.CurrentDepth;
        var token = reader.TokenType;
        long start = offset + reader.TokenStartIndex;
        long end = offset + reader.BytesConsumed;
        if (token == JsonTokenType.PropertyName)
        {
            if (depth == 1)
            {
                component = reader.GetString()!;
                componentStart = start;
            }
            if (depth == 2 && component == "Time")
            {
                timeSection = "Time." + reader.GetString();
                sectionStart = start;
            }
            eventKindValue = component == "Events" && depth == 3 && reader.ValueTextEquals("Kind"u8);
            return;
        }
        if (component == "Events")
        {
            if (depth == 2 && token == JsonTokenType.StartObject) eventStart = start;
            if (eventKindValue && token == JsonTokenType.String) eventKind = reader.GetString();
            eventKindValue = false;
            if (depth == 2 && token == JsonTokenType.EndObject)
            {
                var kind = eventKind ?? "(missing)";
                var totals = eventKinds.GetValueOrDefault(kind);
                eventKinds[kind] = new(totals.Bytes + end - eventStart, totals.Count + 1);
                eventKind = null;
            }
        }
        if (token is JsonTokenType.StartArray or JsonTokenType.StartObject) return;
        if (depth == 2 && timeSection is not null)
        {
            components.Add(timeSection, new(end - sectionStart, 1));
            timeSection = null;
        }
        if (depth == 1 && component is not null)
        {
            components.Add(component, new(end - componentStart, 1));
            component = null;
        }
    }

    private readonly record struct Component(long Bytes, long Count);
}
