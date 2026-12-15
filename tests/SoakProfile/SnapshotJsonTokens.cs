using System.Text.Json;

internal static class SnapshotJsonTokens
{
    internal delegate void InspectToken(ref Utf8JsonReader reader, long offset);

    internal static void Read(Stream source, InspectToken inspect)
    {
        byte[] buffer = new byte[256 * 1024];
        int carried = 0;
        long offset = 0;
        JsonReaderState state = default;
        while (true)
        {
            if (carried == buffer.Length) Array.Resize(ref buffer, checked(buffer.Length * 2));
            int count = source.Read(buffer.AsSpan(carried));
            bool final = count == 0;
            var reader = new Utf8JsonReader(buffer.AsSpan(0, carried + count), final, state);
            while (reader.Read()) inspect(ref reader, offset);
            if (final) break;
            int consumed = (int)reader.BytesConsumed;
            carried += count - consumed;
            buffer.AsSpan(consumed, carried).CopyTo(buffer);
            offset += consumed;
            state = reader.CurrentState;
        }
    }
}
