using System.Diagnostics;
using System.Text.Json;
using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

namespace Cultivation.Headless;

public static class DemoSnapshotBenchmark
{
    private sealed record Measurement(string Operation, double Milliseconds, double CpuMilliseconds,
        long AllocatedBytes, long WorkingSetBytes, long ProcessPeakBytes, double GcPauseMilliseconds,
        long? FileBytes);

    public static void Run(string path, bool validateOnly = false)
    {
        var world = WorldStores.ForPath(path).Load(path);
        string digest = WorldCodec.Digest(world);
        var elapsed = new List<double>();
        long bytes = 0;
        const int warmup = 2, measured = 10;
        for (int i = 0; i < warmup + measured; i++)
        {
            long initialBytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            var copy = world;
            if (validateOnly) WorldIntegrity.Validate(world);
            else copy = WorldCodec.Clone(world);
            double milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - initialBytes;
            if (WorldCodec.Digest(copy) != digest)
                throw new InvalidDataException("World snapshot changed during benchmark");
            if (i < warmup) continue;
            elapsed.Add(milliseconds);
            bytes += allocated;
        }
        elapsed.Sort();
        Console.WriteLine(JsonSerializer.Serialize(new {
            Operation = validateOnly ? "Validate" : "Clone",
            WorldSeconds = world.Time?.DiscreteEvents?.WorldTime, Digest = digest, Samples = measured,
            MedianMilliseconds = (elapsed[measured/2-1] + elapsed[measured/2])/2,
            MeanAllocatedBytes = bytes/measured
        }));
    }

    public static void Storage(string snapshot, string scratch)
    {
        Directory.CreateDirectory(scratch);
        var results = new List<Measurement>();
        using var process = Process.GetCurrentProcess();
        WorldState? input = null;
        Record("InputLoad", () => input = WorldStores.ForPath(snapshot).Load(snapshot), snapshot);
        var world = input!;
        string digest = WorldCodec.Digest(world);
        Record("IntegrityValidation", () => WorldIntegrity.Validate(world));
        Record("SerializeWithoutFileIo", () => SaveMigration.Write(Stream.Null, world));
        var sqlite = new SqliteWorldStore();
        RecordRoundTrip("SQLite", ".sqlite", sqlite.Save, sqlite.Load);
        RecordRoundTrip("SQLiteCompressed", ".sqlite", sqlite.SaveCompressedCheckpoint, sqlite.Load);
        var json = new JsonWorldStore();
        RecordRoundTrip("JSON", ".json", json.Save, json.Load);
        Console.WriteLine("D11_STORAGE_PROFILE " + JsonSerializer.Serialize(new
        {
            Seed = world.HexMap?.Regional?.Seed, WorldSeconds = world.Time?.DiscreteEvents?.WorldTime,
            Digest = digest, Measurements = results
        }));

        void RecordRoundTrip(string format, string extension, Action<string, WorldState> save, Func<string, WorldState> load)
        {
            string path = Path.Combine(scratch, $"d11-storage-{Guid.NewGuid():N}{extension}");
            bool created = false;
            try
            {
                Record(format + "SaveIncludingValidation", () =>
                {
                    save(path, world);
                    created = true;
                }, path);
                WorldState? loaded = null;
                Record(format + "LoadIncludingValidation", () => loaded = load(path), path);
                if (WorldCodec.Digest(loaded!) != digest)
                    throw new InvalidDataException($"{format} storage benchmark failed the round-trip digest check.");
            }
            finally
            {
                if (created) File.Delete(path);
            }
        }

        void Record(string phase, Action action, string? file = null)
        {
            process.Refresh();
            var initialCpu = process.TotalProcessorTime;
            var initialAllocated = GC.GetTotalAllocatedBytes(precise: true);
            var initialPause = GC.GetTotalPauseDuration();
            long start = Stopwatch.GetTimestamp();
            action();
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            process.Refresh();
            results.Add(new(phase, elapsed, (process.TotalProcessorTime - initialCpu).TotalMilliseconds,
                GC.GetTotalAllocatedBytes(precise: true) - initialAllocated, process.WorkingSet64,
                process.PeakWorkingSet64, (GC.GetTotalPauseDuration() - initialPause).TotalMilliseconds,
                file is null ? null : new FileInfo(file).Length));
        }
    }

    public static void Danger(string snapshot)
    {
        var world = WorldStores.ForPath(snapshot).Load(snapshot);
        if (world.HexMap is not { DemoWildlifeDanger: not null } map || world.Time is null)
            throw new InvalidDataException("The snapshot lacks Demo wildlife danger.");
        var land = map.Tiles.Where(tile => !HexNavigation.IsWater(tile)).ToArray();
        int[] ReadPerTile() => land.Select(tile => DemoWildlifeDanger.At(world, tile)!.Value).ToArray();
        int[] ReadSurvey() => DemoWildlifeDanger.SurveyLand(world).Select(row => row.Danger).ToArray();
        var reference = ReadPerTile();
        if (!ReadSurvey().SequenceEqual(reference)) throw new InvalidDataException("Danger survey changed a tile value.");
        var runs = new List<(string Method, double Milliseconds, long Allocated)>();
        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (attempt % 2 == 0)
            {
                Record("PerTile", ReadPerTile);
                Record("Survey", ReadSurvey);
            }
            else
            {
                Record("Survey", ReadSurvey);
                Record("PerTile", ReadPerTile);
            }
        }
        Console.WriteLine("D11_DANGER_PROFILE " + JsonSerializer.Serialize(new
        {
            Seed = map.Regional?.Seed,
            WorldSeconds = world.Time.DiscreteEvents?.WorldTime,
            Tiles = land.Length,
            Samples = runs.Select(run => new { run.Method, run.Milliseconds, AllocatedBytes = run.Allocated })
        }));

        void Record(string method, Func<int[]> read)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            int[] result = read();
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            if (!result.SequenceEqual(reference)) throw new InvalidDataException("Danger benchmark changed a tile value.");
            runs.Add((method, elapsed, allocated));
        }
    }
}
