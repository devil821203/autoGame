using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Cultivation.Domain;
using Cultivation.Headless;
using Cultivation.Persistence;
using Cultivation.Simulation;

internal static class HexIntegrationPerformance
{
    internal static IEnumerable<(string Name, Action Body)> Cases
    {
        get
        {
            var config = GameConfiguration.Find();
            var rules = config.Read<DiscreteBenchmarkRules>("testing/r7-benchmark.json");
            foreach (int count in rules.NpcCounts)
                yield return ($"W9 headless integration measurement at {count} NPCs", () => Measure(count, rules, config));
        }
    }

    private static void Measure(int count, DiscreteBenchmarkRules rules, GameConfiguration config)
    {
        var timer = Stopwatch.StartNew();
        var world = DiscretePerformanceBenchmark.Create(count, rules, config);
        var map = world.HexMap!;
        var crossing = map.Regional!.Routes.First(route => route.Open);
        var population = new MonsterPopulation("west", "wolf", crossing.From, 4, 8);
        map.Ecology = new HexEcology([population, new("east", "wolf", crossing.To, 1, 8)], []).Snapshot();
        map.NodeHistory = [];
        var nodes = new HexWorldNodes();
        nodes.EstablishDen(world, population, "w9-probe-den", "w9-probe-den-create");
        var engine = new SimulationEngine(world);
        double creationMs = timer.Elapsed.TotalMilliseconds;
        long stepSeconds = DiscreteTime.SecondsPerStep(world);
        engine.ScheduleEcologyMigration("w9-probe", stepSeconds, "west", "east", 2);
        timer.Restart();
        int steps = 0;
        while (steps < rules.MinimumSteps && timer.Elapsed.TotalSeconds < rules.MaximumWallSeconds)
        {
            engine.Step(autonomous: true);
            steps++;
        }
        double wallMs = timer.Elapsed.TotalMilliseconds;
        var after = engine.Snapshot();
        WorldIntegrity.Validate(after);
        int eventsProcessed = after.Time!.DiscreteEvents!.ConsumedEventIds.Count;
        int migrations = after.Events.Count(e => e.Kind == "EcologyMigrated");
        if (migrations != 1) throw new InvalidOperationException("W9 ecology probe did not settle exactly once.");
        string path = Path.Combine(Path.GetTempPath(), "w9-probe-" + Guid.NewGuid().ToString("N") + ".sqlite");
        double loadMs;
        try
        {
            var store = new SqliteWorldStore();
            store.Save(path, after);
            timer.Restart();
            var resumed = store.Load(path);
            loadMs = timer.Elapsed.TotalMilliseconds;
            if (WorldCodec.Digest(after) != WorldCodec.Digest(resumed))
                throw new InvalidOperationException("W9 performance checkpoint changed.");
        }
        finally { if (File.Exists(path)) File.Delete(path); }

        using var process = Process.GetCurrentProcess();
        Console.WriteLine("W9_PERFORMANCE " + JsonSerializer.Serialize(new
        {
            NpcCount = count,
            Cells = map.Tiles.Count,
            Populations = map.Ecology.Populations.Count,
            Steps = steps,
            TargetSteps = rules.MinimumSteps,
            CreationMs = creationMs,
            WallMs = wallMs,
            Events = eventsProcessed,
            EventsPerSecond = eventsProcessed * 1000.0 / wallMs,
            WorkingSetMiB = process.WorkingSet64 / 1048576.0,
            SqliteLoadMs = loadMs,
            LogicalCores = Environment.ProcessorCount,
            Cpu = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
            Runtime = RuntimeInformation.FrameworkDescription
        }));
    }
}
