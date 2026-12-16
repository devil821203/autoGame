using System.Diagnostics;
using System.Text.Json;
using Cultivation.Persistence;

namespace Cultivation.Headless;

internal static class DemoSnapshotFootprint
{
    internal sealed record Field(string Path, int Depth, long Bytes, long? Elements);

    private sealed record PendingField(string Path)
    {
        internal long Start { get; set; } = -1;
        internal JsonTokenType Kind { get; set; }
        internal long Elements { get; set; }
    }

    internal static void Run(string path)
    {
        var timer = Stopwatch.StartNew();
        using var process = Process.GetCurrentProcess();
        var startCpu = process.TotalProcessorTime;
        long startAllocated = GC.GetTotalAllocatedBytes(precise: true);
        IReadOnlyList<Field>? fields = null;
        var (bytes, sha256) = SqliteWorldStore.InspectSegmentedPayload(path, stream => fields = Measure(stream));
        var ordered = fields!.OrderByDescending(field => field.Bytes).ThenBy(field => field.Path, StringComparer.Ordinal).ToArray();
        long valueBytes = ordered.Where(field => field.Depth == 1).Sum(field => field.Bytes);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            SqliteBytes = new FileInfo(path).Length,
            PayloadBytes = bytes,
            PayloadSha256 = sha256,
            RootValueBytes = valueBytes,
            RootSyntaxAndNamesBytes = bytes - valueBytes,
            ElapsedMilliseconds = timer.Elapsed.TotalMilliseconds,
            ProcessCpuMilliseconds = (process.TotalProcessorTime - startCpu).TotalMilliseconds,
            ProcessPeakWorkingBytes = process.PeakWorkingSet64,
            AllocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - startAllocated,
            Fields = ordered
        }));
    }

    internal static IReadOnlyList<Field> Measure(Stream stream, int bufferSize = 64 * 1024)
    {
        var fields = new List<Field>();
        var seen = new HashSet<(int Depth, string Path)>();
        var pending = new PendingField?[4];
        var buffer = new byte[bufferSize];
        long offset = 0;
        int retained = 0;
        var state = new JsonReaderState();
        bool rootObject = false;
        while (true)
        {
            int read = stream.Read(buffer.AsSpan(retained));
            var reader = new Utf8JsonReader(buffer.AsSpan(0, retained + read), isFinalBlock: read == 0, state);
            while (reader.Read())
            {
                int depth = reader.CurrentDepth;
                var token = reader.TokenType;
                if (depth == 0 && token == JsonTokenType.StartObject) rootObject = true;
                if (token == JsonTokenType.PropertyName && (depth == 1 ||
                    depth == 2 && pending[1]?.Path is ("Time" or "HexMap" or "LifeSystem") ||
                    depth == 3 && pending[2]?.Path is ("Time.ActionRuntime" or "Time.DiscreteEvents")))
                {
                    string name = reader.GetString()!;
                    pending[depth] = new(depth == 1 ? name : pending[depth - 1]!.Path + "." + name);
                    continue;
                }

                bool closing = token is JsonTokenType.EndObject or JsonTokenType.EndArray;
                if (depth is >= 2 and <= 4 && pending[depth - 1] is { Kind: JsonTokenType.StartArray } parent && !closing)
                    parent.Elements++;
                if (depth is < 1 or > 3 || pending[depth] is not { } field) continue;
                if (field.Start < 0)
                {
                    field.Start = offset + reader.TokenStartIndex;
                    field.Kind = token;
                    if (token is JsonTokenType.StartObject or JsonTokenType.StartArray) continue;
                }
                else if (!closing) continue;

                if (!seen.Add((depth, field.Path)))
                    throw new InvalidDataException($"Duplicate snapshot field '{field.Path}'.");
                fields.Add(new(field.Path, depth, offset + reader.BytesConsumed - field.Start,
                    field.Kind == JsonTokenType.StartArray ? field.Elements : null));
                pending[depth] = null;
            }
            int consumed = checked((int)reader.BytesConsumed);
            offset += consumed;
            if (read == 0) break;
            state = reader.CurrentState;
            retained = retained + read - consumed;
            buffer.AsSpan(consumed, retained).CopyTo(buffer);
            if (retained == buffer.Length) Array.Resize(ref buffer, checked(buffer.Length * 2));
        }
        if (!rootObject) throw new InvalidDataException("Snapshot footprint requires a JSON world object.");
        return fields;
    }
}
