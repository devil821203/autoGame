using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Cultivation.Domain;
using Cultivation.Simulation;

namespace Cultivation.Headless;

internal sealed class DemoSoakDiagnostics(ulong seed, int daysPerYear, long startDay)
{
    private sealed class Totals(long firstDay)
    {
        internal long FirstDay { get; } = firstDay;
        internal long Processed;
        internal long Discarded;
        internal long Decisions;
        internal long CompletedActions;
        internal long LedgerRows;
        internal long HistoryEvents;

        internal void Add(long processed, long discarded, DemoSoakCounters before, DemoSoakCounters after)
        {
            Processed += processed;
            Discarded += discarded;
            Decisions += after.Decisions - before.Decisions;
            CompletedActions += after.CompletedActions - before.CompletedActions;
            LedgerRows += after.LedgerRows - before.LedgerRows;
            HistoryEvents += after.HistoryEvents - before.HistoryEvents;
        }
    }

    private Totals month = new(startDay + 1);
    private Totals year = new(startDay + 1);
    private DemoSoakCounters before = null!;
    private long started;
    private long allocated;
    private TimeSpan cpu;
    private TimeSpan pause;
    private int generation0, generation1, generation2;
    private long processed, discarded;
    private double clone, decisions, validation, advance, report, checkpoint;

    internal void BeginDay(SimulationEngine engine)
    {
        before = engine.CaptureDemoSoakCounters();
        allocated = GC.GetTotalAllocatedBytes();
        using var process = Process.GetCurrentProcess();
        cpu = process.TotalProcessorTime;
        pause = GC.GetTotalPauseDuration();
        generation0 = GC.CollectionCount(0);
        generation1 = GC.CollectionCount(1);
        generation2 = GC.CollectionCount(2);
        processed = discarded = 0;
        clone = decisions = validation = advance = report = checkpoint = 0;
        started = Stopwatch.GetTimestamp();
    }

    internal void Advanced(AdvanceResult result, TickDiagnostics? timing)
    {
        processed += result.Processed;
        discarded += result.Discarded;
        if (timing is null) return;
        clone += timing.CloneMilliseconds;
        decisions += timing.AiMilliseconds;
        validation += timing.ValidationMilliseconds;
    }

    internal void AdvanceFinished() => advance = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    internal void ReportFinished() => report = Stopwatch.GetElapsedTime(started).TotalMilliseconds - advance;
    internal void CheckpointFinished() => checkpoint = Stopwatch.GetElapsedTime(started).TotalMilliseconds - advance - report;

    internal void Complete(long day, DemoSoakCounters after, string payload, string? checkpointPath)
    {
        long allocatedBytes = GC.GetTotalAllocatedBytes() - allocated;
        using var process = Process.GetCurrentProcess();
        Console.WriteLine("D11_PROFILE_DAY " + JsonSerializer.Serialize(new
        {
            Seed = seed, Day = day, Processed = processed, Discarded = discarded, Counters = after,
            AdvanceMs = advance, CloneMs = clone, DecisionMs = decisions, AdvanceValidationMs = validation,
            ReportMs = report, CheckpointMs = checkpoint, TotalMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            CpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds, AllocatedBytes = allocatedBytes,
            WorkingSetBytes = process.WorkingSet64, ProcessPeakBytes = process.PeakWorkingSet64,
            GcPauseMs = (GC.GetTotalPauseDuration() - pause).TotalMilliseconds,
            Generation0 = GC.CollectionCount(0) - generation0, Generation1 = GC.CollectionCount(1) - generation1,
            Generation2 = GC.CollectionCount(2) - generation2, ReportBytes = Encoding.UTF8.GetByteCount(payload),
            CheckpointBytes = checkpointPath is null ? (long?)null : new FileInfo(checkpointPath).Length
        }));
        month.Add(processed, discarded, before, after);
        year.Add(processed, discarded, before, after);
        if (day % 30 == 0)
        {
            Print("30-day", month, day, after);
            month = new(day + 1);
        }
        if (day % daysPerYear == 0)
        {
            Print("year", year, day, after);
            year = new(day + 1);
        }
    }

    private void Print(string period, Totals totals, long day, DemoSoakCounters after) =>
        Console.WriteLine("D11_PROFILE_PERIOD " + JsonSerializer.Serialize(new
        {
            Seed = seed, Period = period, FirstCoveredDay = totals.FirstDay, LastCoveredDay = day,
            totals.Processed, totals.Discarded, totals.Decisions, totals.CompletedActions,
            totals.LedgerRows, totals.HistoryEvents, AtClose = after
        }));
}
