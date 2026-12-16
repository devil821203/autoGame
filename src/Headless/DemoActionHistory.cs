using System.Text.Json;
using Cultivation.Domain;
using Cultivation.Persistence;

namespace Cultivation.Headless;

internal static class DemoActionHistory
{
    private enum HistorySection { None, Events, Ledger }

    internal sealed record HistoryRows(IReadOnlyList<JsonElement> Events, IReadOnlyList<JsonElement> Ledger);

    internal static string Inspect(string path, string actionId)
    {
        HistoryRows? rows = null;
        var (bytes, hash) = SqliteWorldStore.InspectSegmentedPayload(path, stream => rows = Read(stream, actionId));
        return JsonSerializer.Serialize(new { ActionId = actionId, PayloadBytes = bytes, PayloadSha256 = hash, History = rows });
    }

    internal static HistoryRows Read(Stream stream, string actionId, int bufferSize = 64 * 1024)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferSize);
        var buffer = new byte[bufferSize];
        var events = new List<JsonElement>();
        var ledger = new List<JsonElement>();
        var state = new JsonReaderState();
        HistorySection section = HistorySection.None;
        bool seenEvents = false, seenLedger = false;
        int retained = 0;
        while (true)
        {
            int read = stream.Read(buffer.AsSpan(retained));
            var data = buffer.AsMemory(0, retained + read);
            var reader = new Utf8JsonReader(data.Span, isFinalBlock: read == 0, state);
            while (true)
            {
                var previous = reader;
                if (!reader.Read()) break;
                if (reader.CurrentDepth == 1 && reader.TokenType == JsonTokenType.PropertyName)
                {
                    section = reader.ValueTextEquals(nameof(WorldState.Events)) ? HistorySection.Events :
                        reader.ValueTextEquals(nameof(WorldState.Ledger)) ? HistorySection.Ledger : HistorySection.None;
                    if (section == HistorySection.Events && seenEvents || section == HistorySection.Ledger && seenLedger)
                        throw new InvalidDataException($"Duplicate {section} history.");
                }
                else if (section != HistorySection.None && reader.CurrentDepth == 1)
                {
                    if (reader.TokenType == JsonTokenType.EndArray) section = HistorySection.None;
                    else if (reader.TokenType != JsonTokenType.StartArray)
                        throw new InvalidDataException($"Expected an array for {section} history.");
                    else if (section == HistorySection.Events) seenEvents = true;
                    else seenLedger = true;
                }
                else if (section != HistorySection.None && reader.CurrentDepth == 2)
                {
                    if (reader.TokenType != JsonTokenType.StartObject)
                        throw new InvalidDataException($"Expected an object in {section} history.");
                    int start = checked((int)reader.TokenStartIndex);
                    if (!reader.TrySkip())
                    {
                        // Keep the full unfinished record so its original JSON remains available if it matches.
                        reader = previous;
                        break;
                    }
                    int end = checked((int)reader.BytesConsumed);
                    var row = data[start..end];
                    if (!Matches(row.Span, actionId)) continue;
                    using var document = JsonDocument.Parse(row);
                    (section == HistorySection.Events ? events : ledger).Add(document.RootElement.Clone());
                }
            }
            if (read == 0) break;
            int consumed = checked((int)reader.BytesConsumed);
            state = reader.CurrentState;
            retained = data.Length - consumed;
            data.Span[consumed..].CopyTo(buffer);
            if (retained == buffer.Length) Array.Resize(ref buffer, checked(buffer.Length * 2));
        }
        if (!seenEvents || !seenLedger) throw new InvalidDataException("Snapshot is missing event or ledger history.");
        return new(events, ledger);
    }

    private static bool Matches(ReadOnlySpan<byte> row, string actionId)
    {
        var reader = new Utf8JsonReader(row);
        bool found = false, matches = false;
        while (reader.Read())
        {
            if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName) continue;
            if (reader.ValueTextEquals(nameof(WorldEvent.ActionId)))
            {
                if (found || !reader.Read() || reader.TokenType != JsonTokenType.String)
                    throw new InvalidDataException("Missing or ambiguous history action ID.");
                found = true;
                matches = reader.ValueTextEquals(actionId);
            }
            else reader.Skip();
        }
        if (!found) throw new InvalidDataException("Missing history action ID.");
        return matches;
    }
}
