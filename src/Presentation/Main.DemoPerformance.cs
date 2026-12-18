using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;
using Godot;
using System.Diagnostics;

namespace Cultivation.Presentation;

public partial class Main
{
    private Task<(double ElapsedMs, long Seconds, TickDiagnostics? Diagnostics)>? performanceAdvance;

    private async void MeasureDemoPerformance(DemoStartingRole role)
    {
        try
        {
            if (DisplayServer.GetName() == "headless" || GetWindow().Size != new Vector2I(1920,1080))
                throw new InvalidOperationException("D11 requires a rendered 1920x1080 window");
            var options = OS.GetCmdlineUserArgs();
            int residents = options.Contains("--stress-1000") ? 1000 : 500;
            int multiplier = options.Contains("--demo-performance-4x") ? 4 : 1;
            bool realTimePacing = options.Contains("--demo-performance-real-time");
            bool worker = options.Contains("--demo-performance-worker");
            if (worker && !realTimePacing)
                throw new ArgumentException("The worker probe requires real-time pacing for a comparable workload.");
            var world = PlayableDemoScenario.CreatePerformanceFixture(73419,role,residents);
            if (options.Contains("--demo-performance-intelligence")) ExplorationIntelligence.Enable(world, GameConfiguration.Find());
            if (world.Characters.Count(actor => actor.Id != world.ControlledCharacterId && actor.MonsterKind == MonsterKind.None) != residents)
                throw new InvalidOperationException("Unexpected benchmark population");
            ActionIntent? frontierTrip = null;
            if (residents == 1000)
            {
                var map = world.HexMap!;
                var edge = map.Tiles.First(t => t.Coord.Q == 0 && t.Coord.R is > 1 and < 14 && HexNavigation.Passable(t) &&
                    map.Tiles.Any(n => n.Coord == new HexCoord(1,t.Coord.R) && HexNavigation.Passable(n)));
                var start = new HexCoord(1,edge.Coord.R);
                int player = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
                world.Characters[player] = world.Characters[player] with
                {
                    HexPosition = start, RegionId = RegionGeometry.At(map,start)!.Id,
                    DemoLocationId = RegionGeometry.LocalPlace(map,start)
                };
                frontierTrip = new("d11-frontier-trip",world.ControlledCharacterId,edge.Coord.ToString(),"travel",1,0,
                    DecisionSource.Player,ActionKind.Travel);
            }
            engine = new(world);
            paused = true;
            playableDemoMenu!.Hide();
            var tabs = (TabContainer)hexMap.GetParent();
            tabs.CurrentTab = tabs.GetTabIdxFromControl(hexMap);
            Render();
            var tree = GetTree();
            const int frameBudget = 240, steps = 8;
            const double secondsPerUpdate = 0.5;
            long warmupStart = Stopwatch.GetTimestamp();
            for (int frame = 0;
                 realTimePacing ? Stopwatch.GetElapsedTime(warmupStart).TotalSeconds < secondsPerUpdate : frame < 30;
                 frame++)
                await ToSignal(tree,SceneTree.SignalName.ProcessFrame);
            var frames = new List<double>(frameBudget);
            var updates = new List<double>();
            var samples = new List<(int Frame, long Seconds, TickDiagnostics Diagnostics)>();
            var transactionClones = new List<double>();
            var validations = new List<double>();
            renderSamples=[];
            renderSnapshotSamples=[];
            int focusedFrames = 0;
            var initialDrawnFrames = Engine.GetFramesDrawn();
            long last = Stopwatch.GetTimestamp(), measureStart = last;
            using var process = Process.GetCurrentProcess();
            TimeSpan initialCpu = process.TotalProcessorTime;
            int workStartedAtFrame = 0;
            var simulation = engine;
            (double ElapsedMs, long Seconds, TickDiagnostics? Diagnostics) Advance()
            {
                long start = Stopwatch.GetTimestamp();
                simulation.AdvanceTo(simulation.WorldTimeSeconds!.Value + 600L * multiplier, autonomous: true);
                return (Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                    simulation.WorldTimeSeconds!.Value, simulation.LastDiagnostics);
            }
            void RecordUpdate(int frame, (double ElapsedMs, long Seconds, TickDiagnostics? Diagnostics) result)
            {
                updates.Add(result.ElapsedMs);
                if (result.Diagnostics is not { } diagnostic) return;
                samples.Add((frame, result.Seconds, diagnostic));
                transactionClones.Add(diagnostic.CloneMilliseconds);
                validations.Add(diagnostic.ValidationMilliseconds);
            }
            while (realTimePacing
                ? updates.Count < steps || Stopwatch.GetElapsedTime(measureStart, last).TotalSeconds < steps * secondsPerUpdate
                : frames.Count < frameBudget)
            {
                int frame = frames.Count;
                if (performanceAdvance is { IsCompleted: true } completed)
                {
                    performanceAdvance = null;
                    RecordUpdate(workStartedAtFrame, completed.GetAwaiter().GetResult());
                }
                bool shouldAdvance = realTimePacing
                    ? performanceAdvance is null && updates.Count < steps &&
                        Stopwatch.GetElapsedTime(measureStart, last).TotalSeconds >= updates.Count * secondsPerUpdate
                    : frame % (frameBudget / steps) == 0;
                if (shouldAdvance)
                {
                    if (updates.Count == 0 && frontierTrip is not null) simulation.Submit(frontierTrip);
                    if (worker)
                    {
                        workStartedAtFrame = frame;
                        performanceAdvance = Task.Run(Advance);
                    }
                    else RecordUpdate(frame, Advance());
                }
                await ToSignal(tree,SceneTree.SignalName.ProcessFrame);
                long now = Stopwatch.GetTimestamp();
                frames.Add(Stopwatch.GetElapsedTime(last,now).TotalMilliseconds);
                if (GetWindow().HasFocus()) focusedFrames++;
                last = now;
            }
            var drawnFrames = Engine.GetFramesDrawn() - initialDrawnFrames;
            double measuredCpuMilliseconds = (process.TotalProcessorTime - initialCpu).TotalMilliseconds;
            foreach (var sample in samples)
            {
                var d = sample.Diagnostics;
                GD.Print(FormattableString.Invariant($"D11_UPDATE frame={sample.Frame} world_seconds={sample.Seconds} frame_ms={frames[sample.Frame]:F2} advance_ms={d.TotalMilliseconds:F2} clone_ms={d.CloneMilliseconds:F2} validation_ms={d.ValidationMilliseconds:F2} decision_event_ms={d.AiMilliseconds:F2} decisions={d.Decisions} pending={d.PendingEvents} allocated_bytes={d.AllocatedBytes}"));
            }
            frames.Sort();
            int tail = Math.Max(1, (int)Math.Ceiling(frames.Count * 0.01));
            double lowOnePercentFps = 1000 / frames.TakeLast(tail).Average();
            double p95 = frames[(int)Math.Ceiling(frames.Count * 0.95) - 1];
            var finalWorld = engine.Snapshot();
            if (finalWorld.ExplorationIntelligence is { } knowledge)
                GD.Print($"INT_MEASURE observations={knowledge.Observations.Count} people={knowledge.People.Count} personal_refs={knowledge.People.Values.Sum(row => row.Count)} town_refs={knowledge.Centers.Values.Sum(row => row.Count)} receipts={knowledge.Receipts.Count}");
            var finalMap = finalWorld.HexMap!;
            if (updates.Count != steps || engine.WorldTimeSeconds != steps * 600L * multiplier)
                throw new InvalidOperationException("Performance probe did not run the expected simulation workload");
            int published = finalMap.Regional!.Frontier!.Published.Count;
            if (frontierTrip is not null && published == 0) throw new InvalidOperationException("Stress run did not publish a frontier chunk");
            GD.Print(FormattableString.Invariant($"D11_DISPLAY refresh_hz={DisplayServer.ScreenGetRefreshRate(GetWindow().CurrentScreen):F2} vsync={DisplayServer.WindowGetVsyncMode()} max_fps={Engine.MaxFps}"));
            GD.Print($"D11_WINDOW focused_frames={focusedFrames} sampled_frames={frames.Count} drawn_frames={drawnFrames} mode={GetWindow().Mode}");
            GD.Print($"D11_MAP cells={finalMap.Tiles.Count} frontier_chunks={published} simulation_multiplier={multiplier}");
            GD.Print(FormattableString.Invariant($"D11_PACING mode={(realTimePacing ? "real-time" : "frames")} execution={(worker ? "worker-probe" : "main")} updates={updates.Count} elapsed_ms={Stopwatch.GetElapsedTime(measureStart,last).TotalMilliseconds:F2}"));
            if (realTimePacing) GD.Print($"D11_PACING_DIGEST {WorldCodec.Digest(finalWorld)}");
            GD.Print(FormattableString.Invariant($"D11_FRAME_COST renders={renderSamples.Count} render_sum_ms={renderSamples.Sum():F2} render_snapshot_sum_ms={renderSnapshotSamples.Sum():F2} simulation_clone_sum_ms={transactionClones.Sum():F2} validation_sum_ms={validations.Sum():F2}"));
            GD.Print(FormattableString.Invariant($"D11_MEASURE residents={residents} seed=73419 resolution=1920x1080 renderer={RenderingServer.GetVideoAdapterName()} frames={frames.Count} avg_fps={1000/frames.Average():F2} p99_frame_ms={frames[(int)Math.Ceiling(frames.Count*0.99)-1]:F2} max_frame_ms={frames[^1]:F2} simulation_mean_ms={updates.Average():F2} simulation_max_ms={updates.Max():F2} world_seconds={engine.WorldTimeSeconds} peak_working_bytes={process.PeakWorkingSet64}"));
            GD.Print(FormattableString.Invariant($"D11_FRAME_DISTRIBUTION p95_frame_ms={p95:F2} low_1pct_fps={lowOnePercentFps:F2} process_cpu_ms={measuredCpuMilliseconds:F2}"));
            if (options.Contains("--demo-performance-save")) MeasurePerformanceSave(finalWorld, residents, process);
            tree.Quit();
        }
        catch (Exception error) { GD.PrintErr("D11_MEASURE_FAIL " + error); GetTree().Quit(1); }
    }

    private static void MeasurePerformanceSave(WorldState world, int residents, Process process)
    {
        string directory = ProjectSettings.GlobalizePath("user://performance");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"npc-{residents}-{Guid.NewGuid():N}.sqlite");
        var store = new SqliteWorldStore();
        long start = Stopwatch.GetTimestamp();
        store.Save(path, world);
        double saveMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        start = Stopwatch.GetTimestamp();
        var restored = store.Load(path);
        double loadMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        string digest = WorldCodec.Digest(restored);
        if (digest != WorldCodec.Digest(world))
            throw new InvalidDataException("Performance fixture differs after SQLite round-trip");
        process.Refresh();
        GD.Print(FormattableString.Invariant($"D11_SAVE residents={residents} bytes={new FileInfo(path).Length} save_ms={saveMs:F2} load_ms={loadMs:F2} peak_working_bytes={process.PeakWorkingSet64} digest={digest}"));
        GD.Print($"D11_SAVE_PATH {path}");
    }
}
