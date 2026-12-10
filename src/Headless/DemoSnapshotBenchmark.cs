using System.Diagnostics;
using System.Text.Json;
using Cultivation.Persistence;
using Cultivation.Simulation;

namespace Cultivation.Headless;

public static class DemoSnapshotBenchmark
{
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
}