using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

namespace Cultivation.Headless;

public static class DemoCheckpointReplay
{
    public static string Inspect(string source, int days)
    {
        if (days is < 1 or > 7) throw new ArgumentOutOfRangeException(nameof(days), "L0 replay covers one to seven days.");
        using var process = Process.GetCurrentProcess();
        long start = Stopwatch.GetTimestamp();
        string sourceHash = HashFile(source);
        var original = WorldStores.ForPath(source).Load(source);
        if (original.HexMap?.Regional is not { } topology || original.Time?.DiscreteEvents is not { } clock)
            throw new InvalidDataException("Checkpoint replay requires a discrete playable regional world.");
        long initialSequence = original.NextSequence;
        long startingSeconds = clock.WorldTime;
        long daySeconds = checked(DiscreteTime.SecondsPerStep(original) * original.Time.Rules.TicksPerDay);
        long target = checked(startingSeconds + days * daySeconds);
        var engine = new SimulationEngine(original);
        long consumedSeconds = startingSeconds;
        AdvanceResult progress;
        do
        {
            progress = engine.AdvanceTo(target, autonomous: true);
            if (progress.Reason == AdvanceStopReason.ControlRequired &&
                engine.ObserveWorldAfterNaturalDeath(target) is { } observer)
                progress = observer;
            if (progress.Reason is AdvanceStopReason.PlayerBattle or AdvanceStopReason.ControlRequired ||
                progress.Reason != AdvanceStopReason.TargetReached && progress.WorldTime == consumedSeconds &&
                progress.Processed == 0 && progress.Discarded == 0)
                throw new InvalidOperationException($"Checkpoint replay stopped at {consumedSeconds}: {progress}");
            consumedSeconds = progress.WorldTime;
        } while (progress.Reason != AdvanceStopReason.TargetReached);

        var final = engine.Snapshot();
        WorldIntegrity.Validate(final);
        var flows = final.Ledger.Where(entry => entry.Sequence >= initialSequence)
            .GroupBy(entry => (entry.Reason, entry.ResourceId))
            .OrderBy(group => group.Key.Reason, StringComparer.Ordinal).ThenBy(group => group.Key.ResourceId, StringComparer.Ordinal)
            .Select(group => new { group.Key.Reason, group.Key.ResourceId, Entries = group.Count(), Units = group.Sum(entry => (decimal)entry.Quantity) })
            .ToArray();
        var orders = final.Time?.MarketOrders;
        var replay = new
        {
            Diagnostic = "ReadOnlyCheckpointReplay",
            topology.Seed,
            final.SchemaVersion,
            SourceFileSha256 = sourceHash,
            SimulationSha256 = HashFile(typeof(SimulationEngine).Assembly.Location),
            HeadlessSha256 = HashFile(typeof(DemoCheckpointReplay).Assembly.Location),
            StartedAt = startingSeconds,
            EndedAt = consumedSeconds,
            Days = days,
            WorldDigest = WorldCodec.Digest(final),
            Ledger = flows,
            MarketFills = orders?.Fills.Count(fill => fill.AtSeconds > startingSeconds) ?? 0,
            CompletedBarters = final.Ledger.Count(entry => entry.Sequence >= initialSequence && entry.Reason == "SettlementBarterGoods"),
            Milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds,
            PeakWorkingBytes = process.PeakWorkingSet64
        };
        if (HashFile(source) != sourceHash) throw new IOException("The source checkpoint changed during replay.");
        return JsonSerializer.Serialize(replay);
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
