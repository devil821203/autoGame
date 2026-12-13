using System.Text;
using System.Text.Unicode;
using Cultivation.Domain;
using Cultivation.Simulation;

namespace Cultivation.Persistence;

public interface IWorldStore
{
    void Save(string path, WorldState snapshot);
    WorldState Load(string path);
}

public sealed class JsonWorldStore : IWorldStore
{
    // Create-only: never silently replace a user's existing save.
    public void Save(string path, WorldState snapshot)
    {
        WorldIntegrity.Validate(snapshot);
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                SaveMigration.Write(stream, snapshot);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, fullPath, overwrite: false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public WorldState Load(string path)
    {
        using var stream = File.OpenRead(path);
        var world = ReadSnapshot(stream);
        WorldIntegrity.ValidateLoadedSnapshot(world);
        return world;
    }

    private static WorldState ReadSnapshot(FileStream stream)
    {
        if (stream.Length <= Array.MaxLength)
        {
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (Utf8.IsValid(bytes))
            {
                int start = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
                return SaveMigration.ReadUtf8(bytes.AsMemory(start));
            }
            stream.Position = 0;
        }

        // Preserve BOM detection and the old decoder's replacement behavior for legacy files.
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return SaveMigration.Read(reader.ReadToEnd());
    }
}
