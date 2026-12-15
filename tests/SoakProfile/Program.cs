
using System.Diagnostics;
using System.Text.Json;
using Cultivation.Domain;
using Cultivation.Headless;
using Cultivation.Persistence;
using Cultivation.Simulation;

if (args is ["--compare-ledger", var prefix, var later])
{
    LedgerComparison.Run(prefix, later);
    return;
}
if (args is ["--compare-worlds", var reference, var candidate])
{
    WorldComparison.Run(reference, candidate);
    return;
}
if (args.Length != 2)
    throw new ArgumentException("Use <checkpoint.sqlite> <new-output-directory>, --compare-ledger <prefix.sqlite> <later.sqlite>, or --compare-worlds <reference.sqlite> <candidate.sqlite>.");
string input = Path.GetFullPath(args[0]);
string output = Path.GetFullPath(args[1]);
if (Directory.Exists(output)) throw new IOException("Choose a new output directory.");
Directory.CreateDirectory(output);
var measurements = new List<object>();
using var process = Process.GetCurrentProcess();
T Measure<T>(string phase, Func<T> work)
{
    process.Refresh();
    var cpu = process.TotalProcessorTime;
    var pauses = GC.GetTotalPauseDuration();
    int[] collections = Enumerable.Range(0, 3).Select(GC.CollectionCount).ToArray();
    long allocated = GC.GetTotalAllocatedBytes(precise: true);
    long start = Stopwatch.GetTimestamp();
    T value = work();
    double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    long allocation = GC.GetTotalAllocatedBytes(precise: true) - allocated;
    process.Refresh();
    measurements.Add(new
    {
        Phase = phase, Milliseconds = elapsed, CpuMilliseconds = (process.TotalProcessorTime - cpu).TotalMilliseconds,
        AllocatedBytes = allocation, WorkingSetBytes = process.WorkingSet64, ProcessPeakBytes = process.PeakWorkingSet64,
        ManagedBytes = GC.GetTotalMemory(false), GcPauseMs = (GC.GetTotalPauseDuration() - pauses).TotalMilliseconds,
        Collections = collections.Select((count, generation) => GC.CollectionCount(generation) - count).ToArray()
    });
    return value;
}
var store = new SqliteWorldStore();
var world = Measure("load-sqlite-with-validation", () => store.Load(input));
long sampleDaySeconds = checked(DiscreteTime.SecondsPerStep(world) * world.Time!.Rules.TicksPerDay);
var engine = Measure("engine-initialization", () => new SimulationEngine(world));
long begin = engine.WorldTimeSeconds!.Value;
long evaluated = world.Time.EventDecisions!.Evaluations;
int actionCount = world.Time.ActionRuntime!.Actions.Values.Count(action => action.Phase == ActionPhase.Completed);
int ledgerCount = world.Ledger.Count, eventCount = world.Events.Count;
var diagnostics = new List<TickDiagnostics>();
var advances = new List<AdvanceResult>();
for (int i = 1; i <= 3; i++)
{
    long target = checked(begin + i * sampleDaySeconds);
    var result = Measure("advance-day-" + i, () => engine.AdvanceTo(target, autonomous: true));
    advances.Add(result);
    diagnostics.Add(engine.LastDiagnostics!);
    if (result.WorldTime != target) throw new InvalidOperationException($"Advance stopped at {result}");
}
var snapshot = Measure("clone-checkpoint", engine.Snapshot);
Measure("world-integrity", () => { WorldIntegrity.Validate(snapshot); return true; });
var history = Measure("history-and-ledger-query", () => new {
    Kinds = snapshot.Events.GroupBy(row => row.Kind).Select(group => new { Kind = group.Key, Count = group.Count() }).ToArray(),
    Resources = snapshot.Ledger.GroupBy(row => row.ResourceId).Select(group => new { Id = group.Key, Count = group.Count() }).ToArray()
});
var report = Measure("daily-report-capture-resource-aggregation-json", () =>
    JsonSerializer.Serialize(DemoResourceAudit.ResourceReport(snapshot)));
Measure("serialize-save-json-to-null", () => { SaveMigration.Write(Stream.Null, snapshot); return true; });
string json = Path.Combine(output, "world.json");
Measure("write-json-save", () => { new JsonWorldStore().Save(json, snapshot); return new FileInfo(json).Length; });
string sqlite = Path.Combine(output, "world.sqlite");
Measure("write-sqlite-save", () => { store.Save(sqlite, snapshot); return new FileInfo(sqlite).Length; });
string digest = Measure("world-digest", () => WorldCodec.Digest(snapshot));
var restored = Measure("readback-sqlite", () => store.Load(sqlite));
bool same = Measure("verify-world-digest", () => WorldCodec.Digest(restored) == digest);
if (!same) throw new InvalidDataException("Save divided the canonical state");
Console.WriteLine(JsonSerializer.Serialize(new {
    Seed = world.HexMap!.Regional!.Seed, CurrentActors = world.Characters.Count,
    StartingNpc = world.Characters.Count(a => a.Id != world.ControlledCharacterId && a.MonsterKind == MonsterKind.None),
    StartingLivingNpc = world.Characters.Count(a => a.Health > 0 && a.Id != world.ControlledCharacterId && a.MonsterKind == MonsterKind.None),
    Content = ContentProfile.Fingerprint(world.Time.Content!),
    StartSeconds = begin, EndSeconds = snapshot.Time!.DiscreteEvents!.WorldTime, NumDays = 3,
    Decisions = snapshot.Time.EventDecisions!.Evaluations - evaluated,
    CompletedActionDelta = snapshot.Time.ActionRuntime!.Actions.Values.Count(action => action.Phase == ActionPhase.Completed) - actionCount,
    LedgerDelta = snapshot.Ledger.Count - ledgerCount, LedgerRows = snapshot.Ledger.Count,
    EventsDelta = snapshot.Events.Count - eventCount, HistoryEvents = snapshot.Events.Count,
    Pending = snapshot.Time.DiscreteEvents.Pending.Count, ConsumedIds = snapshot.Time.DiscreteEvents.ConsumedEventIds.Count,
    JsonBytes = new FileInfo(json).Length, SqliteBytes = new FileInfo(sqlite).Length, ResourceReportBytes = System.Text.Encoding.UTF8.GetByteCount(report),
    Digest = digest, MatchReadback = same, Measurements = measurements, Advances = advances, Diagnostics = diagnostics, History = history
}));
