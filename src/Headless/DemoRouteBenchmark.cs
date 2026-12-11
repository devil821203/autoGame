using System.Diagnostics;
using System.Text.Json;
using Cultivation.Domain;
using Cultivation.Simulation;

namespace Cultivation.Headless;

internal static class DemoRouteBenchmark
{
    internal static void Run(ulong seed)
    {
        var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).First();
        var world = PlayableDemoScenario.Create("路線驗收", seed, role);
        var map = world.HexMap!;
        var regions = map.Regional!.Regions;
        var routes = regions.Select((region, index) =>
            (From: region.Town, To: regions[(index + 1) % regions.Count].Town)).ToArray();
        var elapsed = new List<double>();
        long bytes = 0;
        var paths = new (List<HexCoord> Cells, long Duration)[routes.Length];
        var baseline = new (List<HexCoord> Cells, long Duration)[routes.Length];
        for (int sample = 0; sample <= 6; sample++)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int index = 0; index < routes.Length; index++)
            {
                var route = routes[index];
                var cells = HexNavigation.Path(map, route.From, route.To, out long duration)
                    ?? throw new InvalidDataException($"No route between {route.From} and {route.To}");
                paths[index] = (cells, duration);
            }
            var milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long batchBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            if (sample == 0)
            {
                Array.Copy(paths, baseline, paths.Length);
                continue;
            }
            for (int index = 0; index < routes.Length; index++)
                if (paths[index].Duration != baseline[index].Duration || !paths[index].Cells.SequenceEqual(baseline[index].Cells))
                    throw new InvalidDataException($"Route changed on sample {sample}: {routes[index]}");
            elapsed.Add(milliseconds);
            bytes += batchBytes;
        }
        var durationActors = routes.Select(route => world.Characters[0] with { HexPosition = route.From }).ToArray();
        var destinations = routes.Select(route => route.To.ToString()).ToArray();
        (long MeanBytes, double MedianMilliseconds) MeasureDuration(bool reuseIndex)
        {
            long allocatedBytes = 0;
            var samples = new List<double>();
            for (int sample = 0; sample <= 6; sample++)
            {
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                var estimator = reuseIndex ? new HexNavigation.DurationEstimator(map) : null;
                for (int index = 0; index < routes.Length; index++)
                {
                    long cost = estimator?.Estimate(durationActors[index], destinations[index])
                        ?? HexNavigation.Duration(world, durationActors[index], destinations[index]);
                    if (cost != baseline[index].Duration)
                        throw new InvalidDataException($"Travel estimate differs from route duration: {routes[index]}");
                }
                double milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (sample == 0) continue;
                allocatedBytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
                samples.Add(milliseconds);
            }
            samples.Sort();
            return (allocatedBytes / samples.Count, (samples[2] + samples[3]) / 2);
        }
        var singleDuration = MeasureDuration(reuseIndex: false);
        var batchDuration = MeasureDuration(reuseIndex: true);
        elapsed.Sort();
        Console.WriteLine(JsonSerializer.Serialize(new {
            Seed = seed, Warmup = 1, Samples = elapsed.Count,
            MedianMilliseconds = (elapsed[2] + elapsed[3]) / 2, MeanAllocatedBytes = bytes / elapsed.Count,
            DurationMeanAllocatedBytes = singleDuration.MeanBytes, DurationMedianMilliseconds = singleDuration.MedianMilliseconds,
            BatchDurationMeanAllocatedBytes = batchDuration.MeanBytes, BatchDurationMedianMilliseconds = batchDuration.MedianMilliseconds,
            Routes = routes.Select((route, index) => new {
                From = route.From.ToString(), To = route.To.ToString(), baseline[index].Duration,
                Steps = baseline[index].Cells.Count, Digest = ContentProfile.Hash(string.Join(",", baseline[index].Cells))
            })
        }));
    }
}
