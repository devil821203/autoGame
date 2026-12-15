using System.Diagnostics;
using System.Text.Json;
using Cultivation.Domain;
using Cultivation.Headless;
using Cultivation.Persistence;
using Cultivation.Simulation;

internal static class LedgerComparison
{
    private sealed record Sample(string Method, double Milliseconds, long AllocatedBytes);

    internal static void Run(string prefixPath, string laterPath)
    {
        var store = new SqliteWorldStore();
        var prefix = store.Load(prefixPath);
        var later = store.Load(laterPath);
        if (prefix.HexMap?.Regional?.Seed != later.HexMap?.Regional?.Seed ||
            ContentProfile.Fingerprint(prefix.Time!.Content!) != ContentProfile.Fingerprint(later.Time!.Content!) ||
            later.Ledger.Count <= prefix.Ledger.Count ||
            !prefix.Ledger.SequenceEqual(later.Ledger.Take(prefix.Ledger.Count)))
            throw new InvalidDataException("Use consecutive saves with the same seed, configuration, and ledger prefix.");

        string expected = JsonSerializer.Serialize(DemoResourceAudit.ResourceReport(later));
        var samples = new List<Sample>();
        for (int iteration = 0; iteration < 9; iteration++)
        {
            var rollup = new DemoResourceRollup();
            rollup.Append(prefix.Ledger);
            string Full() => JsonSerializer.Serialize(DemoResourceAudit.ResourceReport(later));
            string Incremental()
            {
                rollup.Append(later.Ledger.GetRange(rollup.Cursor, later.Ledger.Count - rollup.Cursor));
                return JsonSerializer.Serialize(rollup.Report(later.Clock.Tick));
            }

            if (iteration % 2 == 0)
            {
                Check("Full ledger", Full, iteration > 0);
                Check("Ledger suffix", Incremental, iteration > 0);
            }
            else
            {
                Check("Ledger suffix", Incremental, iteration > 0);
                Check("Full ledger", Full, iteration > 0);
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Seed = prefix.HexMap?.Regional?.Seed,
            PrefixRows = prefix.Ledger.Count,
            FinalRows = later.Ledger.Count,
            AddedRows = later.Ledger.Count - prefix.Ledger.Count,
            CompletedNpcActions = CompletedNpcActions(later) - CompletedNpcActions(prefix),
            SameReport = true,
            ReportSha256 = ContentProfile.Hash(expected),
            Samples = samples,
            Summary = samples.GroupBy(sample => sample.Method).Select(group =>
            {
                var elapsed = group.Select(sample => sample.Milliseconds).Order().ToArray();
                return new
                {
                    Method = group.Key,
                    Samples = elapsed.Length,
                    MedianMs = (elapsed[elapsed.Length / 2 - 1] + elapsed[elapsed.Length / 2]) / 2,
                    MeanAllocatedBytes = group.Average(sample => sample.AllocatedBytes)
                };
            })
        }));

        void Check(string method, Func<string> action, bool timed)
        {
            long start = Stopwatch.GetTimestamp();
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            string report = action();
            long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (!string.Equals(expected, report, StringComparison.Ordinal))
                throw new InvalidDataException($"Resource report changed using {method}.");
            if (timed) samples.Add(new(method, elapsed, allocatedBytes));
        }
    }

    private static int CompletedNpcActions(WorldState world)
    {
        var npcs = world.Characters.Where(actor => actor.Id != world.ControlledCharacterId &&
            actor.MonsterKind == MonsterKind.None).Select(actor => actor.Id).ToHashSet(StringComparer.Ordinal);
        return world.Time!.ActionRuntime!.Actions.Values.Count(action =>
            action.Phase == ActionPhase.Completed && npcs.Contains(action.ActorId));
    }
}
