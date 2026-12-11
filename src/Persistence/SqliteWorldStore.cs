using System.Security.Cryptography;
using System.Text.Unicode;
using Cultivation.Domain;
using Cultivation.Simulation;

namespace Cultivation.Persistence;

public sealed class SqliteWorldStore:IWorldStore
{
    private const string ApplicationId="1129663572"; // CULT. Engineering format ID.
    private readonly Action<string>? checkpoint;
    public SqliteWorldStore(){}
    internal SqliteWorldStore(Action<string> checkpoint)=>this.checkpoint=checkpoint;
    public static string ProviderVersion=>NativeSqlite.Version;
    public void Save(string path,WorldState snapshot)
    {
        WorldIntegrity.Validate(snapshot);
        var content=snapshot.Time?.Content??throw new InvalidOperationException("SQLite新存檔需要R4內容版本；請建立R4新情境，舊檔不轉換");
        byte[] payload = SaveMigration.WriteUtf8(snapshot);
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
                db.Exec("PRAGMA application_id="+ApplicationId+"; PRAGMA user_version=1; CREATE TABLE snapshot (id INTEGER PRIMARY KEY CHECK(id=1), content_version TEXT NOT NULL, content_hash TEXT NOT NULL, payload TEXT NOT NULL, payload_hash TEXT NOT NULL, provider_version TEXT NOT NULL);");
                using(var insert=db.Prepare("INSERT INTO snapshot VALUES(1,?1,?2,?3,?4,?5);"))
                {
                    insert.Bind(1, content.ContentVersion);
                    insert.Bind(2, ContentProfile.Fingerprint(content));
                    insert.BindUtf8Text(3, payload);
                    insert.Bind(4, Convert.ToHexString(SHA256.HashData(payload)));
                    insert.Bind(5, ProviderVersion);
                    if(insert.Row())throw new InvalidDataException("Unexpected SQLite insert result");
                }
                checkpoint?.Invoke("BeforeCommit");db.Exec("COMMIT;");checkpoint?.Invoke("AfterCommit");
            }
            using(var file=new FileStream(temporary,FileMode.Open,FileAccess.Write,FileShare.None))file.Flush(true);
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
    public WorldState Load(string path)
    {
        using var db=new NativeSqlite(Path.GetFullPath(path),true);
        db.Exec("PRAGMA query_only=ON; BEGIN;");
        if(db.Scalar("PRAGMA application_id;")!=ApplicationId||db.Scalar("PRAGMA user_version;")!="1")throw new InvalidDataException("Unsupported SQLite save schema/application");
        if(db.Scalar("PRAGMA quick_check;")!="ok")throw new InvalidDataException("SQLite save failed integrity check");
        using var row=db.Prepare("SELECT content_version,content_hash,payload,payload_hash,provider_version FROM snapshot WHERE id=1;");
        if(!row.Row())throw new InvalidDataException("SQLite snapshot missing");
        string version = row.Text(0), contentHash = row.Text(1);
        byte[] payload = row.Utf8Text(2);
        // Preserve the historical decoder for text with embedded NULs or invalid UTF-8.
        string? legacyText = payload.AsSpan().Contains((byte)0) || !Utf8.IsValid(payload) ? row.Text(2) : null;
        string payloadHash = row.Text(3);
        _ = row.Text(4);
        string actualHash = legacyText is null
            ? Convert.ToHexString(SHA256.HashData(payload))
            : ContentProfile.Hash(legacyText);
        if (row.Row() || db.Scalar("SELECT count(*) FROM snapshot;") != "1" || actualHash != payloadHash)
            throw new InvalidDataException("SQLite snapshot duplicate or hash mismatch");
        var world = legacyText is null ? SaveMigration.ReadUtf8(payload) : SaveMigration.Read(legacyText);
        WorldIntegrity.Validate(world);
        if(world.Time?.Content is not {} content||content.ContentVersion!=version||ContentProfile.Fingerprint(content)!=contentHash)throw new InvalidDataException("SQLite content metadata mismatch");
        db.Exec("COMMIT;");return world;
    }
}
