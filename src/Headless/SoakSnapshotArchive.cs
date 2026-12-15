using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Cultivation.Persistence;

namespace Cultivation.Headless;

internal static class SoakSnapshotArchive
{
    private const string DatabaseEntry = "snapshot.sqlite";
    private const string ManifestEntry = "manifest.json";
    private sealed record Manifest(int Version, long Bytes, string FileSha256,
        long PayloadBytes, string PayloadSha256);

    internal static string Create(string snapshot, string archive)
    {
        using var input = File.OpenRead(snapshot);
        var payload = SqliteWorldStore.VerifySegmentedPayload(snapshot);
        var manifest = new Manifest(1, input.Length, Hash(input), payload.PayloadBytes, payload.Sha256);
        input.Position = 0;

        Publish(archive, staged =>
        {
            using (var target = File.Open(staged, FileMode.Truncate, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(target, ZipArchiveMode.Create))
            {
                using (var contents = zip.CreateEntry(DatabaseEntry, CompressionLevel.Fastest).Open())
                    input.CopyTo(contents);
                using var metadata = zip.CreateEntry(ManifestEntry).Open();
                JsonSerializer.Serialize(metadata, manifest);
            }
            using var check = ZipFile.OpenRead(staged);
            var (actual, database) = Read(check);
            using var readback = database.Open();
            if (actual != manifest || Hash(readback) != manifest.FileSha256)
                throw new InvalidDataException("Archive readback differs from the source checkpoint.");
        });
        return manifest.FileSha256;
    }

    internal static string Restore(string archive, string snapshot)
    {
        using var zip = ZipFile.OpenRead(archive);
        var (manifest, database) = Read(zip);
        Publish(snapshot, staged =>
        {
            using (var source = database.Open())
            using (var target = File.Open(staged, FileMode.Truncate, FileAccess.Write, FileShare.None))
            {
                source.CopyTo(target);
                target.Flush(flushToDisk: true);
            }
            using (var readback = File.OpenRead(staged))
                if (readback.Length != manifest.Bytes || Hash(readback) != manifest.FileSha256)
                    throw new InvalidDataException("Restored checkpoint differs from the archive manifest.");
            var payload = SqliteWorldStore.VerifySegmentedPayload(staged);
            if (payload != (manifest.PayloadBytes, manifest.PayloadSha256))
                throw new InvalidDataException("Restored SQLite payload differs from the archive manifest.");
        });
        return manifest.FileSha256;
    }

    private static (Manifest, ZipArchiveEntry) Read(ZipArchive zip)
    {
        if (zip.Entries.Count != 2 || zip.GetEntry(ManifestEntry) is not { Length: > 0 and <= 4096 } metadata ||
            zip.GetEntry(DatabaseEntry) is not { } database)
            throw new InvalidDataException("Invalid snapshot archive entries.");
        using var stream = metadata.Open();
        var manifest = JsonSerializer.Deserialize<Manifest>(stream);
        if (manifest is not { Version: 1, Bytes: > 0, PayloadBytes: > 0,
                FileSha256.Length: 64, PayloadSha256.Length: 64 } || manifest.Bytes != database.Length)
            throw new InvalidDataException("Invalid snapshot archive manifest.");
        return (manifest, database);
    }

    private static string Hash(Stream stream) => Convert.ToHexString(SHA256.HashData(stream));

    private static void Publish(string destination, Action<string> write)
    {
        string fullPath = Path.GetFullPath(destination);
        if (File.Exists(fullPath)) throw new IOException($"Destination already exists: {fullPath}");
        string staged = Path.Combine(Path.GetDirectoryName(fullPath)!, $".snapshot-{Guid.NewGuid():N}.tmp");
        using (File.Open(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        try
        {
            write(staged);
            using (var file = File.Open(staged, FileMode.Open, FileAccess.Write, FileShare.None))
                file.Flush(flushToDisk: true);
            File.Move(staged, fullPath);
        }
        finally
        {
            File.Delete(staged);
        }
    }
}
