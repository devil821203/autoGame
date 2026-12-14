using System.Text.Json;
using System.Text.Json.Nodes;
using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

namespace Cultivation.Headless;

public static class DemoSoak
{
    public static void Run(string output, ulong seed, int years, int checkpointDays = 1, int? stopAfterDay = null)
    {
        if (years is not (1 or 10 or 50 or 100)) throw new ArgumentOutOfRangeException(nameof(years));
        if (checkpointDays is < 1 or > 120) throw new ArgumentOutOfRangeException(nameof(checkpointDays));
        string root = Path.Combine(Path.GetFullPath(output), $"seed-{seed}");
        Directory.CreateDirectory(root);
        using var writerLock = new FileStream(Path.Combine(root,"d11.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        string checkpoint = Path.Combine(root,"d11-current.sqlite");
        var store = new SqliteWorldStore();
        var config = GameConfiguration.Find();
        var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(role => role.Id == "wanderer");
        var world = File.Exists(checkpoint) ? store.Load(checkpoint) : PlayableDemoScenario.Create("長期觀察",seed,role,config);
        if (world.HexMap?.Regional?.Seed != seed || world.Characters.Single(a=>a.Id==world.ControlledCharacterId).DemoRole?.Id != role.Id)
            throw new InvalidDataException("Checkpoint does not belong to this Demo scenario");
        long dayLength = checked(DiscreteTime.SecondsPerStep(world) * world.Time!.Rules.TicksPerDay);
        int daysPerYear = checked(world.Time.Rules.DaysPerSeason * 4);
        long horizonDays = checked((long)daysPerYear * years);
        if (stopAfterDay is <= 0 || stopAfterDay > horizonDays)
            throw new ArgumentOutOfRangeException(nameof(stopAfterDay));
        SimulationEngine? engine = new SimulationEngine(world);
        long time = engine.WorldTimeSeconds!.Value;
        long horizon = checked(dayLength * horizonDays);
        long end = stopAfterDay is { } stopDay ? checked(dayLength * stopDay) : horizon;
        if (stopAfterDay.HasValue && end < time)
            throw new InvalidOperationException("Requested stop day precedes the current checkpoint");
        bool observingAfterDeath = false;
        Console.WriteLine($"D11_SOAK seed={seed} start={time} target={end} day_seconds={dayLength} days_per_year={daysPerYear} checkpoint_days={checkpointDays}");
        if (time > 0 && time % dayLength == 0)
        {
            long savedDay = time / dayLength;
            string savedReport = Path.Combine(root, $"day-{savedDay:D6}.json");
            if (File.Exists(savedReport))
            {
                VerifyDailyReport(savedReport, SerializeDailyReport(seed, savedDay, time, world));
            }
            else
            {
                PublishDailyReport(savedReport, SerializeDailyReport(seed, savedDay, time, world));
                Console.WriteLine($"D11_REPORT_RESTORED seed={seed} day={savedDay} world_seconds={time}");
            }
        }
        while (time < end && engine is not null)
        {
            long target = checked((time/dayLength+1)*dayLength);
            AdvanceResult progress;
            do
            {
                progress = engine.AdvanceTo(target,autonomous:true);
                if (progress.Reason == AdvanceStopReason.ControlRequired)
                {
                    long stoppedAt = progress.WorldTime;
                    if (engine.ObserveWorldAfterNaturalDeath(target) is { } observed)
                    {
                        if (!observingAfterDeath)
                            Console.WriteLine($"D11_OBSERVATION_AFTER_DEATH seed={seed} world_seconds={stoppedAt}");
                        observingAfterDeath = true;
                        progress = observed;
                    }
                }
                if (progress.Reason is AdvanceStopReason.PlayerBattle or AdvanceStopReason.ControlRequired ||
                    progress.Reason != AdvanceStopReason.TargetReached && progress.WorldTime == time &&
                    progress.Processed == 0 && progress.Discarded == 0)
                    throw new InvalidOperationException($"Unattended run stopped at {time}: {progress}");
                time = progress.WorldTime;
            } while (progress.Reason != AdvanceStopReason.TargetReached);
            long day = time/dayLength;
            bool milestone = day % daysPerYear == 0 && day / daysPerYear is 1 or 10 or 50 or 100;
            bool needsCheckpoint = milestone || day % checkpointDays == 0 || time == end;
            var snapshot = needsCheckpoint ? engine.Snapshot() : null;
            var sample = snapshot is null ? engine.CaptureDemoDailySample() : DemoDailySample.FromSnapshot(snapshot);
            string report = Path.Combine(root, $"day-{day:D6}.json");
            string payload = SerializeDailyReport(seed, day, time, sample);
            bool alreadyReported = File.Exists(report);
            if (alreadyReported)
            {
                try
                {
                    VerifyDailyReport(report, payload);
                }
                catch (InvalidDataException error)
                {
                    throw new InvalidDataException($"Replayed day differs from its published report: {report}", error);
                }
            }

            if (snapshot is not null)
            {
                // Release the live state before verifying a milestone by deserializing the entire world.
                if (milestone || time == end) engine = null;
                var verified = PublishCheckpoint(store, ref snapshot, checkpoint,
                    milestone ? Path.Combine(root, $"year-{day / daysPerYear}.sqlite") : null);
                if (time < end && verified is not null)
                    engine = new SimulationEngine(verified);
            }
            if (!alreadyReported) PublishDailyReport(report, payload);
            Console.WriteLine($"D11_DAY seed={seed} day={day} world_seconds={time}");
        }
        if (end < horizon)
            Console.WriteLine($"D11_PAUSED seed={seed} day={time / dayLength} world_seconds={time}");
    }

    private static WorldState? PublishCheckpoint(SqliteWorldStore store, ref WorldState? sample, string checkpoint,
        string? milestone)
    {
        if (sample is null) throw new ArgumentNullException(nameof(sample));
        string staged = Path.Combine(Path.GetDirectoryName(checkpoint)!, $"d11-{Guid.NewGuid():N}.sqlite");
        store.Save(staged, sample);
        try
        {
            string? expectedDigest = milestone is null ? null : WorldCodec.Digest(sample);
            // Verification loads another complete world. Keep only the digest of the detached snapshot.
            sample = null;
            var verified = milestone is null ? null : PublishMilestone(store, expectedDigest!, staged, milestone);
            File.Move(staged, checkpoint, overwrite: true);
            return verified;
        }
        finally
        {
            File.Delete(staged);
        }
    }

    internal static void VerifyDailyReport(string path, string expectedJson)
    {
        var expected = JsonNode.Parse(expectedJson)!.AsObject();
        using var stream = File.OpenRead(path);
        try
        {
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"Invalid checkpoint report: {path}");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!seen.Add(property.Name) || !expected.TryGetPropertyValue(property.Name, out var value) ||
                    !JsonNode.DeepEquals(value, JsonNode.Parse(property.Value.GetRawText())))
                    throw new InvalidDataException($"Checkpoint report mismatch for {property.Name}: {path}");
            }
            foreach (string property in expected.Select(entry => entry.Key))
                if (!seen.Contains(property))
                    throw new InvalidDataException($"Checkpoint report missing {property}: {path}");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"Invalid daily report JSON: {path}", error);
        }
        catch (ArgumentException error)
        {
            // JsonNode materializes nested objects when comparing them and rejects duplicate keys.
            throw new InvalidDataException($"Invalid daily report property: {path}", error);
        }
    }

    internal static string SerializeDailyReport(ulong seed, long day, long time, WorldState sample) =>
        SerializeDailyReport(seed, day, time, DemoDailySample.FromSnapshot(sample));

    private static string SerializeDailyReport(ulong seed, long day, long time, DemoDailySample sample)
    {
        var summary = new
        {
            Seed=seed, Day=day, WorldSeconds=time, sample.Actors,
            sample.LivingResidents, sample.Settlements, sample.Ecology,
            Resources=DemoResourceAudit.ResourceReport(sample),
            sample.LastTrades, sample.LastOrderBookFills, sample.Decisions
        };
        return JsonSerializer.Serialize(summary);
    }

    private static void PublishDailyReport(string report, string payload)
    {
        string staged = Path.Combine(Path.GetDirectoryName(report)!, $"d11-report-{Guid.NewGuid():N}.json");
        bool ownsStagingFile = false;
        try
        {
            using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsStagingFile = true;
                using var writer = new StreamWriter(stream);
                writer.Write(payload);
            }
            File.Move(staged, report);
        }
        finally
        {
            if (ownsStagingFile) File.Delete(staged);
        }
    }

    private static WorldState PublishMilestone(SqliteWorldStore store, string expectedDigest, string staged, string milestone)
    {
        bool published = File.Exists(milestone);
        string candidate = published ? milestone : staged;
        var verified = store.Load(candidate);
        if (WorldCodec.Digest(verified) != expectedDigest)
            throw new InvalidDataException($"Milestone mismatch: {candidate}");
        if (!published)
        {
            // Only a complete, verified database becomes visible under the permanent name.
            File.Move(staged,milestone);
            File.Copy(milestone,staged);
        }
        return verified;
    }
}
