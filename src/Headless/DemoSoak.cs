using System.Text.Json;
using System.Text.Json.Nodes;
using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

namespace Cultivation.Headless;

public static class DemoSoak
{
    public static void Run(string output, ulong seed, int years, int checkpointDays = 1)
    {
        if (years is not (1 or 10 or 50 or 100)) throw new ArgumentOutOfRangeException(nameof(years));
        if (checkpointDays is < 1 or > 30) throw new ArgumentOutOfRangeException(nameof(checkpointDays));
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
        var engine = new SimulationEngine(world);
        long time = engine.WorldTimeSeconds!.Value;
        long end = checked(dayLength * daysPerYear * years);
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
        while (time < end)
        {
            long target = checked((time/dayLength+1)*dayLength);
            AdvanceResult progress;
            do
            {
                progress = engine.AdvanceTo(target,autonomous:true);
                if (progress.Reason is AdvanceStopReason.PlayerBattle or AdvanceStopReason.ControlRequired ||
                    progress.Reason != AdvanceStopReason.TargetReached && progress.WorldTime == time &&
                    progress.Processed == 0 && progress.Discarded == 0)
                    throw new InvalidOperationException($"Unattended run stopped at {time}: {progress}");
                time = progress.WorldTime;
            } while (progress.Reason != AdvanceStopReason.TargetReached);
            var sample = engine.Snapshot();
            long day = time/dayLength;
            string report = Path.Combine(root, $"day-{day:D6}.json");
            string payload = SerializeDailyReport(seed, day, time, sample);
            bool alreadyReported = File.Exists(report);
            if (alreadyReported &&
                !JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllText(report)), JsonNode.Parse(payload)))
                throw new InvalidDataException($"Replayed day differs from its published report: {report}");

            bool milestone = day % daysPerYear == 0 && day / daysPerYear is 1 or 10 or 50 or 100;
            if (milestone || day % checkpointDays == 0 || time == end)
                PublishCheckpoint(store, sample, checkpoint, milestone ? Path.Combine(root, $"year-{day / daysPerYear}.sqlite") : null);
            if (!alreadyReported) PublishDailyReport(report, payload);
            Console.WriteLine($"D11_DAY seed={seed} day={day} world_seconds={time}");
        }
    }

    private static void PublishCheckpoint(SqliteWorldStore store, WorldState sample, string checkpoint, string? milestone)
    {
        string staged = Path.Combine(Path.GetDirectoryName(checkpoint)!, $"d11-{Guid.NewGuid():N}.sqlite");
        store.Save(staged, sample);
        try
        {
            if (milestone is not null) PublishMilestone(store, sample, staged, milestone);
            File.Move(staged, checkpoint, overwrite: true);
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
    }

    internal static string SerializeDailyReport(ulong seed, long day, long time, WorldState sample)
    {
        var summary = new
        {
            Seed=seed, Day=day, WorldSeconds=time, Actors=sample.Characters.Count(a=>a.Health>0),
            LivingResidents=sample.Characters.Count(a=>a.Health>0 && a.MonsterKind==MonsterKind.None && a.Id!=sample.ControlledCharacterId),
            Settlements=sample.Settlements.Select(s=>new{s.Id,s.Population,s.WorkingPopulation}),
            Ecology=sample.HexMap!.Ecology?.Populations,
            Resources=DemoResourceAudit.ResourceReport(sample),
            LastTrades=sample.Trades.GroupBy(t=>(t.MarketId,t.ResourceId)).Select(g=>g.Last()),
            LastOrderBookFills=sample.Time!.MarketOrders?.Fills.GroupBy(f=>(f.VenueId,f.ResourceId)).Select(g=>g.Last()),
            Decisions=sample.Time!.EventDecisions?.Evaluations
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

    internal static void PublishMilestone(SqliteWorldStore store, WorldState sample, string staged, string milestone)
    {
        bool published = File.Exists(milestone);
        string candidate = published ? milestone : staged;
        if (WorldCodec.Digest(store.Load(candidate)) != WorldCodec.Digest(sample))
            throw new InvalidDataException($"Milestone mismatch: {candidate}");
        if (!published)
        {
            // Only a complete, verified database becomes visible under the permanent name.
            File.Move(staged,milestone);
            File.Copy(milestone,staged);
        }
    }
}
