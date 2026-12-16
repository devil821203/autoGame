using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

namespace Cultivation.Headless;

public static class DemoSoak
{
    public static void Run(string output, ulong seed, int years, int checkpointDays = 1, int? stopAfterDay = null)
        => Run(output, seed, years, checkpointDays, stopAfterDay, level: null, diagnostics: false, compactDecisions: false,
            cancellationToken: default);

    public static void RunLevel(string output, ulong seed, string name, int? stopAfterDay = null, bool diagnostics = false,
        bool compactDecisions = false, int? checkpointDays = null, CancellationToken cancellationToken = default,
        bool compressCheckpoints = false, DemoSoakBudget? budget = null, int retainedCheckpoints = 1)
    {
        var level = DemoSoakLevel.ForRun(name, checkpointDays, compressCheckpoints);
        if (level.DayLimit is int maximum && stopAfterDay > maximum)
            throw new ArgumentOutOfRangeException(nameof(stopAfterDay));
        Run(output, seed, level.Years, level.CheckpointDays, stopAfterDay ?? level.DayLimit, level, diagnostics,
            compactDecisions, cancellationToken, budget, retainedCheckpoints);
    }

    private static void Run(string output, ulong seed, int years, int checkpointDays, int? stopAfterDay,
        DemoSoakLevel? level, bool diagnostics, bool compactDecisions, CancellationToken cancellationToken,
        DemoSoakBudget? budget = null, int retainedCheckpoints = 1)
    {
        if (years is not (1 or 10 or 50 or 100)) throw new ArgumentOutOfRangeException(nameof(years));
        if (checkpointDays is < 1 or > 120) throw new ArgumentOutOfRangeException(nameof(checkpointDays));
        if (retainedCheckpoints is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(retainedCheckpoints));
        if (budget?.OutputBytes <= 0 || budget?.WallTime <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(budget));
        string root = Path.Combine(Path.GetFullPath(output), $"seed-{seed}");
        Directory.CreateDirectory(root);
        using var writerLock = new FileStream(Path.Combine(root,"d11.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        var budgetMonitor = budget is null ? null : new DemoSoakBudgetMonitor(budget, seed, root);
        string checkpoint = Path.Combine(root,"d11-current.sqlite");
        var store = new SqliteWorldStore();
        var config = GameConfiguration.Find();
        bool hasCheckpoint = File.Exists(checkpoint);
        if (level is null && File.Exists(Path.Combine(root, DemoSoakLevel.ManifestName)))
            throw new InvalidDataException("Use the same level to continue this soak.");
        string? expectedContent = level?.VerifyManifest(root, seed, config, hasCheckpoint, compactDecisions);
        if (level is not null) budgetMonitor?.Published(Path.Combine(root, DemoSoakLevel.ManifestName));
        var checkpointHistory = retainedCheckpoints > 1 ? new SoakCheckpointHistory(root, retainedCheckpoints) : null;
        var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(role => role.Id == "wanderer");
        long loadStarted = diagnostics ? Stopwatch.GetTimestamp() : 0;
        var world = hasCheckpoint ? store.Load(checkpoint) : level?.Name is "L2" or "L3"
            ? PlayableDemoScenario.CreateSoakBaseline(seed, role, config)
            : PlayableDemoScenario.Create("長期觀察", seed, role, config);
        if (!hasCheckpoint) world.Time!.SummarizeDecisionDetails = compactDecisions;
        else if (world.Time?.SummarizeDecisionDetails != compactDecisions)
            throw new InvalidDataException("Checkpoint decision details mode does not match the requested soak.");
        double loadMs = diagnostics ? Stopwatch.GetElapsedTime(loadStarted).TotalMilliseconds : 0;
        if (world.HexMap?.Regional?.Seed != seed || world.Characters.Single(a=>a.Id==world.ControlledCharacterId).DemoRole?.Id != role.Id)
            throw new InvalidDataException("Checkpoint does not belong to this Demo scenario");
        if (expectedContent is not null && (world.Time?.Content is not { } content ||
            ContentProfile.Fingerprint(content) != expectedContent))
            throw new InvalidDataException("Checkpoint content differs from this soak's recorded configuration.");
        long dayLength = checked(DiscreteTime.SecondsPerStep(world) * world.Time!.Rules.TicksPerDay);
        int daysPerYear = checked(world.Time.Rules.DaysPerSeason * 4);
        long horizonDays = checked((long)daysPerYear * years);
        if (stopAfterDay is <= 0 || stopAfterDay > horizonDays)
            throw new ArgumentOutOfRangeException(nameof(stopAfterDay));
        long engineStarted = diagnostics ? Stopwatch.GetTimestamp() : 0;
        SimulationEngine? engine = new SimulationEngine(world, captureEventTimings: diagnostics);
        long time = engine.WorldTimeSeconds!.Value;
        long horizon = checked(dayLength * horizonDays);
        long end = stopAfterDay is { } stopDay ? checked(dayLength * stopDay) : horizon;
        if (stopAfterDay.HasValue && end < time)
            throw new InvalidOperationException("Requested stop day precedes the current checkpoint");
        long checkpointDay = time / dayLength;
        bool observingAfterDeath = false;
        var resources = new DemoResourceRollup();
        resources.Append(world.Ledger);
        var meter = diagnostics ? new DemoSoakDiagnostics(seed, daysPerYear, time / dayLength) : null;
        if (meter is not null)
            Console.WriteLine("D11_PROFILE_START " + JsonSerializer.Serialize(new
            {
                Seed = seed, Level = level?.Name, StartDay = time / dayLength, Content = expectedContent,
                LoadOrCreateMs = loadMs, InitializeMs = Stopwatch.GetElapsedTime(engineStarted).TotalMilliseconds,
                CheckpointBytes = hasCheckpoint ? new FileInfo(checkpoint).Length : (long?)null,
                Counters = engine.CaptureDemoSoakCounters()
            }));
        Console.WriteLine($"D11_SOAK seed={seed} start={time} target={end} day_seconds={dayLength} days_per_year={daysPerYear} checkpoint_days={checkpointDays} compressed_checkpoints={level?.CompressCheckpoints == true}");
        if (time > 0 && time % dayLength == 0)
        {
            long savedDay = time / dayLength;
            string savedReport = Path.Combine(root, $"day-{savedDay:D6}.json");
            var sample = DemoDailySample.FromSnapshot(world);
            string payload = SerializeDailyReport(seed, savedDay, time, sample, resources.Report(sample.Tick));
            if (File.Exists(savedReport))
            {
                VerifyReplayReport(savedReport, payload, checkpoint, checkpointDay);
            }
            else
            {
                PublishDailyReport(savedReport, payload);
                budgetMonitor?.Published(savedReport);
                Console.WriteLine($"D11_REPORT_RESTORED seed={seed} day={savedDay} world_seconds={time}");
            }
            if (level is not null && IsMilestone(savedDay, daysPerYear, level))
            {
                string annual = Path.Combine(root, $"year-{savedDay / daysPerYear}.sqlite");
                if (File.Exists(annual + ".receipt.json") || File.Exists(annual) && FileHash(annual) == FileHash(checkpoint))
                {
                    string receipt = WriteMilestoneReceipt(root, seed, savedDay, annual, savedReport);
                    budgetMonitor?.Published(receipt);
                }
            }
        }
        if (hasCheckpoint && time < end && budgetMonitor?.ShouldPause(checkpointDay) == true)
        {
            budgetMonitor.Paused(checkpointDay);
            engine = null;
        }
        while (time < end && engine is not null)
        {
            meter?.BeginDay(engine);
            long target = checked((time/dayLength+1)*dayLength);
            AdvanceResult progress;
            do
            {
                var previousTiming = meter is null ? null : engine.LastDiagnostics;
                progress = engine.AdvanceTo(target,autonomous:true);
                meter?.Advanced(progress, ReferenceEquals(previousTiming, engine.LastDiagnostics) ? null : engine.LastDiagnostics);
                if (progress.Reason == AdvanceStopReason.ControlRequired)
                {
                    long stoppedAt = progress.WorldTime;
                    previousTiming = meter is null ? null : engine.LastDiagnostics;
                    if (engine.ObserveWorldAfterNaturalDeath(target) is { } observed)
                    {
                        meter?.Advanced(observed, ReferenceEquals(previousTiming, engine.LastDiagnostics) ? null : engine.LastDiagnostics);
                        if (!observingAfterDeath)
                            Console.WriteLine($"D11_OBSERVATION_AFTER_DEATH seed={seed} world_seconds={stoppedAt}");
                        observingAfterDeath = true;
                        progress = observed;
                    }
                }
                if (progress.Reason is AdvanceStopReason.PlayerBattle or AdvanceStopReason.ControlRequired ||
                    progress.Reason != AdvanceStopReason.TargetReached && progress.WorldTime == time &&
                    progress.Processed == 0 && progress.Discarded == 0)
                    throw DescribeUnattendedStop(root, seed, checkpoint, checkpointDay, time, target, progress);
                time = progress.WorldTime;
            } while (progress.Reason != AdvanceStopReason.TargetReached);
            meter?.AdvanceFinished();
            long day = time/dayLength;
            bool milestone = IsMilestone(day, daysPerYear, level);
            string? milestonePath = milestone ? Path.Combine(root, $"year-{day / daysPerYear}.sqlite") : null;
            long reportStarted = meter is null ? 0 : Stopwatch.GetTimestamp();
            var sample = engine.CaptureDemoDailySample(resources.Cursor);
            resources.Append(sample.Ledger);
            string report = Path.Combine(root, $"day-{day:D6}.json");
            string payload = SerializeDailyReport(seed, day, time, sample, resources.Report(sample.Tick));
            bool alreadyReported = File.Exists(report);
            if (alreadyReported) VerifyReplayReport(report, payload, checkpoint, checkpointDay);
            bool alreadyReceipted = level is not null && milestonePath is not null && File.Exists(milestonePath + ".receipt.json");
            if (alreadyReceipted) WriteMilestoneReceipt(root, seed, day, milestonePath!, report);
            meter?.ReportFinished(reportStarted);
            int reportBytes = !alreadyReported && budget?.OutputBytes is not null ? Encoding.UTF8.GetByteCount(payload) : 0;
            bool budgetReached = time < end && budgetMonitor?.ShouldPause(day, reportBytes) == true;
            bool pauseAtBoundary = cancellationToken.IsCancellationRequested || budgetReached;
            bool needsCheckpoint = milestone || day % checkpointDays == 0 || time == end || pauseAtBoundary;
            long snapshotStarted = meter is not null && needsCheckpoint ? Stopwatch.GetTimestamp() : 0;
            var snapshot = needsCheckpoint ? engine.Snapshot() : null;
            if (snapshotStarted != 0) meter!.SnapshotFinished(snapshotStarted);
            var counters = meter is null ? null : engine.CaptureDemoSoakCounters();

            if (snapshot is not null)
            {
                long checkpointStarted = meter is null ? 0 : Stopwatch.GetTimestamp();
                // Release the live state before verifying a milestone by deserializing the entire world.
                if (milestone || time == end || pauseAtBoundary) engine = null;
                var verified = PublishCheckpoint(store, ref snapshot, checkpoint, milestonePath, level?.CompressCheckpoints == true,
                    checkpointHistory, checkpointDay);
                checkpointDay = day;
                if (checkpointHistory is null)
                {
                    budgetMonitor?.Published(checkpoint);
                    if (milestonePath is not null) budgetMonitor?.Published(milestonePath);
                }
                else
                {
                    checkpointHistory.Trim(day);
                    budgetMonitor?.Refresh(root);
                }
                if (time < end && !pauseAtBoundary && verified is not null)
                    engine = new SimulationEngine(verified, captureEventTimings: diagnostics);
                meter?.CheckpointFinished(checkpointStarted);
            }
            if (!alreadyReported)
            {
                reportStarted = meter is null ? 0 : Stopwatch.GetTimestamp();
                PublishDailyReport(report, payload);
                budgetMonitor?.Published(report);
                meter?.ReportFinished(reportStarted);
            }
            if (milestonePath is not null && level is not null && !alreadyReceipted)
            {
                string receipt = WriteMilestoneReceipt(root, seed, day, milestonePath, report);
                budgetMonitor?.Published(receipt);
            }
            if (meter is not null)
                meter.Complete(day, counters!, payload, needsCheckpoint ? checkpoint : null);
            Console.WriteLine($"D11_DAY seed={seed} day={day} world_seconds={time}");
            budgetReached |= needsCheckpoint && time < end && budgetMonitor?.ShouldPause(day) == true;
            if (budgetReached) budgetMonitor!.Paused(day);
            if (pauseAtBoundary || budgetReached) break;
        }
        meter?.Finish();
        if (time < horizon)
            Console.WriteLine($"D11_PAUSED seed={seed} day={time / dayLength} world_seconds={time}");
    }

    private static string WriteMilestoneReceipt(string root, ulong seed, long day, string checkpoint, string report)
    {
        string receiptPath = checkpoint + ".receipt.json";
        string payload = JsonSerializer.Serialize(new
        {
            Version = 1, Seed = seed, Day = day, CheckpointSha256 = FileHash(checkpoint),
            DailyReportSha256 = FileHash(report), ManifestSha256 = FileHash(Path.Combine(root, DemoSoakLevel.ManifestName))
        });
        if (File.Exists(receiptPath)) VerifyDailyReport(receiptPath, payload);
        else PublishDailyReport(receiptPath, payload);
        return receiptPath;
    }

    private static string FileHash(string path)
    {
        using var bytes = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static InvalidOperationException DescribeUnattendedStop(string root, ulong seed, string checkpoint, long checkpointDay,
        long previousSeconds, long targetSeconds, AdvanceResult stop)
    {
        string description = $"Unattended run stopped at {stop.WorldTime}: {stop.Reason}";
        try
        {
            string manifest = Path.Combine(root, DemoSoakLevel.ManifestName);
            string evidence = JsonSerializer.Serialize(new
            {
                Seed = seed, PreviousSeconds = previousSeconds, TargetSeconds = targetSeconds,
                stop.WorldTime, Reason = stop.Reason.ToString(), stop.Detail, stop.Processed, stop.Discarded, CheckpointDay = checkpointDay,
                CheckpointSha256 = File.Exists(checkpoint) ? FileHash(checkpoint) : null,
                ManifestSha256 = File.Exists(manifest) ? FileHash(manifest) : null
            });
            string path = PublishFailureEvidence(root, "unattended-stop", evidence);
            Console.WriteLine($"D11_STOP_EVIDENCE {path}");
            return new InvalidOperationException($"{description}; reproduction evidence: {path}");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new InvalidOperationException($"{description}; reproduction evidence could not be saved", error);
        }
    }

    private static string PublishFailureEvidence(string root, string kind, string payload)
    {
        string evidenceId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
        string path = Path.Combine(root, $"d11-{kind}-{evidenceId}.json");
        if (File.Exists(path)) VerifyDailyReport(path, payload);
        else PublishDailyReport(path, payload);
        return path;
    }

    internal static bool IsMilestone(long day, int daysPerYear, DemoSoakLevel? level) =>
        day > 0 && day % daysPerYear == 0 &&
        (level?.Name == "L3" || day / daysPerYear is 1 or 10 or 50 or 100);

    private static WorldState? PublishCheckpoint(SqliteWorldStore store, ref WorldState? sample, string checkpoint,
        string? milestone, bool compress, SoakCheckpointHistory? history, long previousDay)
    {
        if (sample is null) throw new ArgumentNullException(nameof(sample));
        string staged = Path.Combine(Path.GetDirectoryName(checkpoint)!, $"d11-{Guid.NewGuid():N}.sqlite");
        if (compress) store.SaveCompressedCheckpoint(staged, sample);
        else store.Save(staged, sample);
        try
        {
            string? expectedDigest = milestone is null ? null : WorldCodec.Digest(sample);
            // Verification loads another complete world. Keep only the digest of the detached snapshot.
            sample = null;
            var verified = milestone is null ? null : PublishMilestone(store, expectedDigest!, staged, milestone);
            history?.KeepPrevious(checkpoint, previousDay, staged, verified is not null);
            SoakCheckpointPublication.Replace(staged, checkpoint,
                () => Console.WriteLine("D11_CHECKPOINT_WAIT reason=destination-in-use"));
            return verified;
        }
        finally
        {
            File.Delete(staged);
        }
    }

    private static void VerifyReplayReport(string report, string payload, string checkpoint, long checkpointDay)
    {
        try
        {
            VerifyDailyReport(report, payload);
        }
        catch (InvalidDataException mismatch)
        {
            try
            {
                string directory = Path.GetDirectoryName(report)!;
                string manifest = Path.Combine(directory, DemoSoakLevel.ManifestName);
                using var replayed = JsonDocument.Parse(payload);
                string evidence = JsonSerializer.Serialize(new
                {
                    PublishedReport = Path.GetFileName(report),
                    PublishedReportSha256 = FileHash(report),
                    CheckpointDay = checkpointDay,
                    CheckpointSha256 = File.Exists(checkpoint) ? FileHash(checkpoint) : null,
                    ManifestSha256 = File.Exists(manifest) ? FileHash(manifest) : null,
                    Failure = mismatch.Message,
                    ReplayedReport = replayed.RootElement
                });
                string path = PublishFailureEvidence(directory, "replay-failure", evidence);
                Console.WriteLine($"D11_REPLAY_EVIDENCE {path}");
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                throw new InvalidDataException($"Replayed day differs from its published report and evidence could not be saved: {report}",
                    new AggregateException(mismatch, error));
            }
            throw new InvalidDataException($"Replayed day differs from its published report: {report}", mismatch);
        }
    }

    internal static void VerifyDailyReport(string path, string expectedJson, bool identifyManifestFields = false)
    {
        var expected = JsonNode.Parse(expectedJson)!.AsObject();
        string category = identifyManifestFields ? "Soak resume manifest" : "Checkpoint report";
        using var stream = File.OpenRead(path);
        try
        {
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"Invalid checkpoint report: {path}");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!seen.Add(property.Name) || !expected.TryGetPropertyValue(property.Name, out var value))
                    throw new InvalidDataException($"{category} mismatch for {property.Name}: {path}");
                var actual = JsonNode.Parse(property.Value.GetRawText());
                if (!JsonNode.DeepEquals(value, actual))
                {
                    string field = identifyManifestFields ? FindDifferentField(value, actual, property.Name) : property.Name;
                    throw new InvalidDataException($"{category} mismatch for {field}: {path}");
                }
            }
            foreach (string property in expected.Select(entry => entry.Key))
                if (!seen.Contains(property))
                    throw new InvalidDataException($"{category} missing {property}: {path}");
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

    private static string FindDifferentField(JsonNode? expected, JsonNode? actual, string path)
    {
        if (expected is not JsonObject expectedObject || actual is not JsonObject actualObject) return path;
        foreach (string field in expectedObject.Select(entry => entry.Key).Union(actualObject.Select(entry => entry.Key)))
        {
            string child = path + "." + field;
            if (!expectedObject.TryGetPropertyValue(field, out var before) || !actualObject.TryGetPropertyValue(field, out var after))
                return child;
            if (!JsonNode.DeepEquals(before, after)) return FindDifferentField(before, after, child);
        }
        return path;
    }

    internal static string SerializeDailyReport(ulong seed, long day, long time, WorldState sample) =>
        SerializeDailyReport(seed, day, time, DemoDailySample.FromSnapshot(sample));

    private sealed record DailyReport(ulong Seed, long Day, long WorldSeconds, int Actors, int LivingResidents,
        DemoDailySettlement[] Settlements, MonsterPopulation[]? Ecology, IEnumerable<DemoResourceAudit.ResourceTotals> Resources,
        TradeReceipt[] LastTrades, MarketFill[]? LastOrderBookFills, long? Decisions,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        DemoDailyWildlife? Wildlife);

    private static string SerializeDailyReport(ulong seed, long day, long time, DemoDailySample sample,
        IEnumerable<DemoResourceAudit.ResourceTotals>? resources = null)
    {
        var summary = new DailyReport(seed, day, time, sample.Actors, sample.LivingResidents, sample.Settlements, sample.Ecology,
            resources ?? DemoResourceAudit.ResourceReport(sample), sample.LastTrades, sample.LastOrderBookFills,
            sample.Decisions, sample.Wildlife);
        return JsonSerializer.Serialize(summary);
    }

    internal static void PublishDailyReport(string report, string payload)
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
