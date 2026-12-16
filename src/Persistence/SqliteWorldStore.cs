using System.Security.Cryptography;
using System.Text.Unicode;
using Cultivation.Domain;
using Cultivation.Simulation;

namespace Cultivation.Persistence;

public sealed class SqliteWorldStore:IWorldStore
{
    private const string ApplicationId="1129663572"; // CULT. Engineering format ID.
    private const string SegmentedHeader =
        "SELECT content_version,content_hash,payload_size,payload_hash,provider_version FROM snapshot WHERE id=1;";
    private readonly Action<string>? checkpoint;
    public SqliteWorldStore(){}
    internal SqliteWorldStore(Action<string> checkpoint)=>this.checkpoint=checkpoint;
    public static string ProviderVersion=>NativeSqlite.Version;
    public void Save(string path,WorldState snapshot) => Save(path, snapshot, compress: false);

    internal void SaveCompressedCheckpoint(string path, WorldState snapshot) => Save(path, snapshot, compress: true);

    private void Save(string path, WorldState snapshot, bool compress)
    {
        WorldIntegrity.Validate(snapshot);
        var content=snapshot.Time?.Content??throw new InvalidOperationException("SQLite新存檔需要R4內容版本；請建立R4新情境，舊檔不轉換");
        WriteNewFile(path, content.ContentVersion, ContentProfile.Fingerprint(content),
            payload => SaveMigration.Write(payload, snapshot), compress);
    }

    private void WriteNewFile(string path, string contentVersion, string contentHash, Action<Stream> write,
        bool compress = false, (long Size, string Hash)? expected = null)
    {
        string full = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(full)!;
        // SQLite also appends "-journal" to this name. Keep it independent of the destination filename.
        string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        Directory.CreateDirectory(directory);
        bool ownsTemporaryFile = false;
        try
        {
            // Reserve our own filename exclusively; the destination is never opened for writing.
            using (new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                ownsTemporaryFile = true;
            using(var db=new NativeSqlite(temporary,false))
            {
                db.Exec("PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL; BEGIN IMMEDIATE;");
                db.Exec("PRAGMA application_id="+ApplicationId+";");
                using (var payload = new SqliteSnapshotSegments.Writer(db, checkpoint, compress))
                {
                    write(payload);
                    payload.Complete(contentVersion, contentHash, ProviderVersion);
                }
                checkpoint?.Invoke("BeforeCommit");db.Exec("COMMIT;");checkpoint?.Invoke("AfterCommit");
            }
            using(var file=new FileStream(temporary,FileMode.Open,FileAccess.Write,FileShare.None))file.Flush(true);
            if (expected is { } payloadIdentity && VerifySegmentedPayload(temporary) != payloadIdentity)
                throw new InvalidDataException("Repacked SQLite payload differs from its source");
            File.Move(temporary,full,overwrite:false);
        }
        finally
        {
            // Only remove this operation's private temporary files, never the user's destination.
            if (ownsTemporaryFile)
            {
                foreach (string pathToClean in new[] { temporary + "-journal", temporary })
                    if (File.Exists(pathToClean)) File.Delete(pathToClean);
            }
        }
    }

    internal (long PayloadBytes, string Sha256) RepackSegmented(string source, string destination, bool compress)
    {
        using var db = OpenReadTransaction(source, out string format);
        if (format == "1") throw new InvalidDataException("Repacking requires an already segmented SQLite checkpoint.");
        using var row = db.Prepare(SegmentedHeader);
        if (!row.Row()) throw new InvalidDataException("SQLite snapshot missing");
        string version = row.Text(0), contentHash = row.Text(1), hash = row.Text(3);
        long size = ReadSegmentedSize(db, row);
        using var segments = OpenSegments(db, format);
        using var payload = new SqliteSnapshotSegments.Reader(segments, size, hash, compressedFormat: format == "3");
        WriteNewFile(destination, version, contentHash, output => payload.CopyTo(output), compress, (size, hash));
        return (size, hash);
    }

    public WorldState Load(string path)
    {
        using var db = OpenReadTransaction(path, out string format);
        using var row = db.Prepare(format == "1"
            ? "SELECT content_version,content_hash,payload,payload_hash,provider_version FROM snapshot WHERE id=1;"
            : SegmentedHeader);
        if (!row.Row()) throw new InvalidDataException("SQLite snapshot missing");
        string version = row.Text(0), contentHash = row.Text(1);
        string payloadHash = row.Text(3);
        _ = row.Text(4);
        WorldState world;
        if (format == "1") world = LoadLegacy(db, row, payloadHash);
        else
        {
            long size = ReadSegmentedSize(db, row);
            using var segments = OpenSegments(db, format);
            using var payload = new SqliteSnapshotSegments.Reader(segments, size, payloadHash, compressedFormat: format == "3");
            world = SaveMigration.ReadSegmented(payload);
            if (payload.ReadByte() != -1) throw new InvalidDataException("Unexpected SQLite snapshot data");
        }
        WorldIntegrity.ValidateLoadedSnapshot(world);
        if(world.Time?.Content is not {} content||content.ContentVersion!=version||ContentProfile.Fingerprint(content)!=contentHash)throw new InvalidDataException("SQLite content metadata mismatch");
        db.Exec("COMMIT;");return world;
    }

    public static (long PayloadBytes, string Sha256) VerifySegmentedPayload(string path)
        => InspectSegmentedPayload(path, payload => payload.CopyTo(Stream.Null));

    internal static (long PayloadBytes, string Sha256) InspectSegmentedPayload(string path, Action<Stream> inspect)
    {
        using var db = OpenReadTransaction(path, out string format);
        if (format == "1") throw new InvalidDataException("Expected a segmented SQLite snapshot.");
        using var row = db.Prepare(SegmentedHeader);
        if (!row.Row()) throw new InvalidDataException("SQLite snapshot missing");
        string hash = row.Text(3);
        long size = ReadSegmentedSize(db, row);
        using (var segments = OpenSegments(db, format))
        using (var payload = new SqliteSnapshotSegments.Reader(segments, size, hash, compressedFormat: format == "3"))
        {
            inspect(payload);
            if (payload.ReadByte() != -1)
                throw new InvalidDataException("Segmented payload inspection did not consume the complete snapshot.");
        }
        db.Exec("COMMIT;");
        return (size, hash);
    }

    private static NativeSqlite.Statement OpenSegments(NativeSqlite db, string format) => db.Prepare(format == "3"
        ? "SELECT sequence, data, codec FROM snapshot_segments ORDER BY sequence;"
        : "SELECT sequence, data FROM snapshot_segments ORDER BY sequence;");

    private static NativeSqlite OpenReadTransaction(string path, out string format)
    {
        var db = new NativeSqlite(Path.GetFullPath(path), true);
        try
        {
            db.Exec("PRAGMA query_only=ON; BEGIN;");
            format = db.Scalar("PRAGMA user_version;");
            if (db.Scalar("PRAGMA application_id;") != ApplicationId || format is not ("1" or "2" or "3"))
                throw new InvalidDataException("Unsupported SQLite save schema/application");
            if (db.Scalar("PRAGMA quick_check;") != "ok")
                throw new InvalidDataException("SQLite save failed integrity check");
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    private static long ReadSegmentedSize(NativeSqlite db, NativeSqlite.Statement row)
    {
        long size = row.Integer(2);
        ValidateSingleSnapshot(db, row);
        if (size <= SqliteSnapshotSegments.SegmentSize)
            throw new InvalidDataException("Invalid segmented SQLite snapshot size");
        return size;
    }

    private static WorldState LoadLegacy(NativeSqlite db, NativeSqlite.Statement row, string payloadHash)
    {
        byte[] payload = row.Utf8Text(2);
        // Preserve the historical decoder for text with embedded NULs or invalid UTF-8.
        string? legacyText = payload.AsSpan().Contains((byte)0) || !Utf8.IsValid(payload) ? row.Text(2) : null;
        string actualHash = legacyText is null
            ? Convert.ToHexString(SHA256.HashData(payload))
            : ContentProfile.Hash(legacyText);
        ValidateSingleSnapshot(db, row);
        if (actualHash != payloadHash) throw new InvalidDataException("SQLite snapshot hash mismatch");
        return legacyText is null ? SaveMigration.ReadUtf8(payload) : SaveMigration.Read(legacyText);
    }

    private static void ValidateSingleSnapshot(NativeSqlite db, NativeSqlite.Statement row)
    {
        if (row.Row() || db.Scalar("SELECT count(*) FROM snapshot;") != "1")
            throw new InvalidDataException("SQLite snapshot duplicate");
    }
}
