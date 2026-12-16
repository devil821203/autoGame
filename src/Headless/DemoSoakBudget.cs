using System.Diagnostics;
using System.Text.Json;

namespace Cultivation.Headless;

public sealed record DemoSoakBudget(TimeSpan? WallTime = null, long? OutputBytes = null);

internal sealed class DemoSoakBudgetMonitor
{
    private readonly DemoSoakBudget limits;
    private readonly ulong seed;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Dictionary<string, long>? fileLengths;
    private long outputBytes;
    private bool warnedTime, warnedOutput;

    internal DemoSoakBudgetMonitor(DemoSoakBudget limits, ulong seed, string directory)
    {
        this.limits = limits;
        this.seed = seed;
        if (limits.OutputBytes is not null)
        {
            fileLengths = new(StringComparer.Ordinal);
            Refresh(directory);
        }
        Console.WriteLine("D11_BUDGET_START " + JsonSerializer.Serialize(new
        {
            Seed = seed, WallLimitSeconds = limits.WallTime?.TotalSeconds, OutputLimitBytes = limits.OutputBytes,
            InitialOutputBytes = fileLengths is null ? (long?)null : outputBytes, WarningFraction = 0.8
        }));
    }

    internal void Published(string path)
    {
        if (fileLengths is null) return;
        long length = new FileInfo(path).Length;
        outputBytes = checked(outputBytes - fileLengths.GetValueOrDefault(path) + length);
        fileLengths[path] = length;
    }

    internal void Refresh(string directory)
    {
        if (fileLengths is null) return;
        fileLengths.Clear();
        outputBytes = 0;
        foreach (string path in Directory.EnumerateFiles(directory)) Published(path);
        string retained = Path.Combine(directory, SoakCheckpointHistory.DirectoryName);
        if (Directory.Exists(retained) && (File.GetAttributes(retained) & FileAttributes.ReparsePoint) == 0)
            foreach (string path in Directory.EnumerateFiles(retained)) Published(path);
    }

    internal bool ShouldPause(long day, int nextReportBytes = 0)
    {
        TimeSpan elapsed = clock.Elapsed;
        long projectedBytes = checked(outputBytes + nextReportBytes);
        bool wallLimit = limits.WallTime is { } time && elapsed >= time;
        bool outputLimit = limits.OutputBytes is long bytes && projectedBytes >= bytes;
        if (!warnedTime && limits.WallTime is { } wall && elapsed.Ticks >= wall.Ticks * 0.8)
        {
            warnedTime = true;
            Console.WriteLine($"D11_BUDGET_WARNING seed={seed} day={day} kind=wall");
        }
        if (!warnedOutput && limits.OutputBytes is long output && projectedBytes >= output * 0.8)
        {
            warnedOutput = true;
            Console.WriteLine($"D11_BUDGET_WARNING seed={seed} day={day} kind=output");
        }
        return wallLimit || outputLimit;
    }

    internal void Paused(long day) => Console.WriteLine("D11_BUDGET_PAUSED " + JsonSerializer.Serialize(new
    {
        Seed = seed, Day = day, ElapsedSeconds = clock.Elapsed.TotalSeconds,
        OutputBytes = fileLengths is null ? (long?)null : outputBytes
    }));
}
