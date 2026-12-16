using System.Text.Json.Nodes;
using Cultivation.AI;
using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

internal static class BatchMeasurementTests
{
    private sealed class FailingPlanner : IActionPlanner
    {
        public IReadOnlyList<ScoredAction> Evaluate(LocalObservation observation) => observation.Tick >= 1
            ? throw new InvalidOperationException("Intentional batch rollback probe") : [];
    }
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}

    private static void VerifySnapshotFootprint()
    {
        const string entries = """[{"Detail":"市集"},null,["木材",2]]""";
        string time = $$"""{"DecisionTraces":{{entries}},"WorldTime":123,"ActionRuntime":{"Instances":{{entries}}} }""";
        string json = $$"""{"Events":{{entries}},"Time":{{time}},"Skills":[],"Other":true}""";
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        var fields = Cultivation.Headless.DemoSnapshotFootprint.Measure(stream, bufferSize: 5).ToDictionary(field => field.Path);
        int EntryBytes(string value) => System.Text.Encoding.UTF8.GetByteCount(value);
        Check(fields.Count == 8 && fields["Events"] is { Depth: 1, Elements: 3 } eventField &&
            eventField.Bytes == EntryBytes(entries) && fields["Time"].Bytes == EntryBytes(time) &&
            fields["Time.DecisionTraces"] is { Depth: 2, Elements: 3 } nested && nested.Bytes == eventField.Bytes &&
            fields["Time.ActionRuntime.Instances"] is { Depth: 3, Elements: 3 } instances && instances.Bytes == eventField.Bytes &&
            fields["Time.WorldTime"] is { Bytes: 3, Elements: null } && fields["Skills"] is { Bytes: 2, Elements: 0 } &&
            fields["Other"] is { Bytes: 4, Elements: null },
            "The streaming footprint lost nested, empty or UTF-8 fields across buffer boundaries.");
        using var duplicate = new MemoryStream("""{"Time":{"WorldTime":0,"WorldTime":1}}"""u8.ToArray());
        try { Cultivation.Headless.DemoSnapshotFootprint.Measure(duplicate); }
        catch (InvalidDataException) { return; }
        throw new Exception("The footprint accepted a duplicate measured field.");
    }

    private static void VerifyStreamedActionHistory()
    {
        const string target = "發放:1";
        const string entry = """{"Sequence":1,"Detail":"領取藥材：發放一份","ActionId":"\u767c\u653e:1"}""";
        const string ledger = """{"Sequence":2,"ActionId":"發放:1","Quantity":4,"Reason":"原始結算"}""";
        const string other = """{"ActionId":"發放:10","Detail":"發放:1"}""";
        string json = $$"""{"Events":[{{other}},{{entry}}],"Other":{"Events":[{{entry}}]},"Ledger":[{{ledger}},{{other}}]}""";
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        var rows = Cultivation.Headless.DemoActionHistory.Read(stream, target, bufferSize: 3);
        Check(rows.Events.Single().GetRawText() == entry && rows.Ledger.Single().GetRawText() == ledger,
            "The streaming history query changed UTF-8 rows or included a prefix or nested match.");
        stream.Position = 0;
        var absent = Cultivation.Headless.DemoActionHistory.Read(stream, "unknown");
        Check(absent.Events.Count == 0 && absent.Ledger.Count == 0, "Missing action ID produced history.");
        using var ambiguous = new MemoryStream("""{"Ledger":[],"Events":[{"ActionId":"a","ActionId":"b"}]}"""u8.ToArray());
        try { Cultivation.Headless.DemoActionHistory.Read(ambiguous, "a"); }
        catch (InvalidDataException) { return; }
        throw new Exception("Ambiguous action ID was accepted.");
    }

    private static void VerifyResourceRollup()
    {
        var rollup = new Cultivation.Headless.DemoResourceRollup();
        var world = new WorldState();
        long sequence = 0;
        void Append(params (string From, string To, long Quantity)[] rows)
        {
            var entries = rows.Select(row => new LedgerEntry(++sequence, 0, "test", row.From, row.To,
                "spirit-stone", row.Quantity, "use")).ToArray();
            world.Ledger.AddRange(entries);
            rollup.Append(entries);
            var full = Cultivation.Headless.DemoResourceAudit.ResourceReport(world);
            Check(System.Text.Json.JsonSerializer.Serialize(rollup.Report(0)) ==
                System.Text.Json.JsonSerializer.Serialize(full), "The ledger suffix changed the wire totals or ordering");
            Check(rollup.Cursor == world.Ledger.Count, "The cursor did not include every applied entry");
        }

        Append(("$genesis", "alice", 10), ("$migrant", "bob", 3));
        Append(("alice", "$migrant", 3), ("$second-source", "alice", 5), ("alice", "$order:1", 2));
        Append(("$order:1", "alice", 2), ("alice", "consumed", 4), ("bob", "bob", 1));
        var result = Cultivation.Headless.DemoResourceAudit.ResourceReport(world).Single();
        Check(result.Circulating == 11 && result.Available == 11 && result.Reserved == 0 &&
            result.Consumed.GetValueOrDefault("use") == 4 && !result.Sources.ContainsKey("$migrant"),
            "Merchant turnover changed the closed currency balance or was counted as issuance");
    }

    private static void VerifySoakLevelIdentity()
    {
        const ulong seed = 73419;
        var demo = Cultivation.Headless.DemoSoakLevel.Parse("L3");
        var formal = Cultivation.Headless.DemoSoakLevel.Parse("L4");
        Check(Enumerable.Range(1, 1200).Where(day => Cultivation.Headless.DemoSoak.IsMilestone(day, 120, demo))
            .SequenceEqual(Enumerable.Range(1, 10).Select(year => 120 * year)), "Demo must retain all ten annual milestone snapshots");
        Check(!Cultivation.Headless.DemoSoak.IsMilestone(240, 120, formal) &&
            Cultivation.Headless.DemoSoak.IsMilestone(6000, 120, formal), "Legacy extended-run milestone policy changed");
        string root = Directory.CreateTempSubdirectory("d11-level-identity-").FullName;
        string seedDirectory = Path.Combine(root, $"seed-{seed}");
        try
        {
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            Cultivation.Headless.DemoSoak.RunLevel(root, seed, "L0", stopAfterDay: 3, checkpointDays: 2,
                cancellationToken: stop.Token);
            try
            {
                Cultivation.Headless.DemoSoak.RunLevel(root, seed, "L1", stopAfterDay: 2, checkpointDays: 2);
                throw new Exception("A different soak level was allowed to take over the same run");
            }
            catch (InvalidDataException) { }
            try
            {
                Cultivation.Headless.DemoSoak.RunLevel(root, seed, "L0", stopAfterDay: 2, compactDecisions: true, checkpointDays: 2);
                throw new Exception("A different decision details mode was allowed to take over the same run");
            }
            catch (InvalidDataException) { }
            try
            {
                Cultivation.Headless.DemoSoak.RunLevel(root, seed, "L0", stopAfterDay: 2, checkpointDays: 1);
                throw new Exception("A different checkpoint cadence was allowed to take over the same run");
            }
            catch (InvalidDataException error)
            {
                Check(error.Message.Contains("Level.CheckpointDays", StringComparison.Ordinal), "The mismatched cadence was not identified.");
            }
            try
            {
                Cultivation.Headless.DemoSoak.RunLevel(root, seed, "L0", stopAfterDay: 2, checkpointDays: 2, compressCheckpoints: true);
                throw new Exception("A different checkpoint codec was allowed to take over the same run");
            }
            catch (InvalidDataException error)
            {
                Check(error.Message.Contains("Level.CompressCheckpoints", StringComparison.Ordinal), "The mismatched storage option was not identified.");
            }
            var level = Cultivation.Headless.DemoSoakLevel.ForRun("L0", 2, compression: false);
            string manifestPath = Path.Combine(seedDirectory, Cultivation.Headless.DemoSoakLevel.ManifestName);
            string manifest = File.ReadAllText(manifestPath);
            var tampered = JsonNode.Parse(manifest)!;
            tampered["Assemblies"]!["Simulation"] = "different-build";
            string wrongAssembly = tampered.ToJsonString();
            File.WriteAllText(manifestPath, wrongAssembly);
            try
            {
                level.VerifyManifest(seedDirectory, seed, GameConfiguration.Find(), true, false, existingOnly: true);
                throw new Exception("A different binary was allowed to take over the same run");
            }
            catch (InvalidDataException error)
            {
                Check(error.Message.Contains("Assemblies.Simulation", StringComparison.Ordinal) &&
                    File.ReadAllText(manifestPath) == wrongAssembly, "The identity audit did not identify the assembly or rewrote the manifest.");
            }
            File.WriteAllText(manifestPath, manifest);
            level.VerifyManifest(seedDirectory, seed, GameConfiguration.Find(), true, false, existingOnly: true);
            Check(Cultivation.Headless.DemoSoakAudit.VerifyResumeCheckpoint(root, seed).Day == 1,
                "A rejected configuration changed the durable stop");
            Cultivation.Headless.DemoSoak.RunLevel(root, seed, "L0", stopAfterDay: 2, diagnostics: true, checkpointDays: 2);
            Check(Cultivation.Headless.DemoSoakAudit.VerifyResumeCheckpoint(root, seed).Day == 2,
                "The recorded level did not resume or the independent full-ledger report differs");
        }
        finally
        {
            if (Directory.Exists(seedDirectory))
            {
                foreach (string file in Directory.EnumerateFiles(seedDirectory)) File.Delete(file);
                Directory.Delete(seedDirectory);
            }
            Directory.Delete(root);
        }
    }

    private static void VerifySoakCheckpointCadence()
    {
        const ulong seed = 73419;
        var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
            .Single(candidate => candidate.Id == "wanderer");
        var fixture = PlayableDemoScenario.Create("Checkpoint cadence", seed, role);
        fixture.PlayerAutoSchedule = false;
        const int startDay = 117;
        long startTime = startDay * fixture.Time!.Rules.TicksPerDay * DiscreteTime.SecondsPerStep(fixture);
        var preparation = new SimulationEngine(fixture);
        while (preparation.WorldTimeSeconds < startTime)
        {
            long before = preparation.WorldTimeSeconds!.Value;
            preparation.AdvanceTo(startTime);
            Check(preparation.WorldTimeSeconds > before, "The reference world could not reach the fixture's checkpoint");
        }
        fixture = preparation.Snapshot();
        var parent = Directory.CreateTempSubdirectory("d11-checkpoint-cadence-");
        var store = new SqliteWorldStore();
        string baseline = CreateRun("baseline", out string baselineSeed);
        string sparse = CreateRun("sparse", out string sparseSeed);
        string corrupt = CreateRun("corrupt", out string corruptSeed);
        string paused = CreateRun("paused", out string pausedSeed);
        string signed = CreateRun("signed", out string signedSeed);
        string importedRun = Path.Combine(parent.FullName, "imported");
        string importedSeed = Directory.CreateDirectory(Path.Combine(importedRun, $"seed-{seed}")).FullName;
        string otherSeed = Directory.CreateDirectory(Path.Combine(importedRun, $"seed-{seed + 1}")).FullName;
        try
        {
            Cultivation.Headless.DemoSoak.Run(baseline, seed, 1);
            string replayName = $"day-{startDay + 1:D6}.json";
            string dayTwo = Path.Combine(baselineSeed, replayName);
            File.Copy(dayTwo, Path.Combine(sparseSeed, replayName));
            string publishedReport = File.ReadAllText(dayTwo);
            var altered = JsonNode.Parse(publishedReport)!;
            altered["Decisions"] = altered["Decisions"]!.GetValue<long>() + 1;
            string corruptReport = Path.Combine(corruptSeed, replayName);
            string corruptCheckpoint = Path.Combine(corruptSeed, "d11-current.sqlite");
            byte[] checkpointBeforeReplay = File.ReadAllBytes(corruptCheckpoint);
            string checkpointHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(checkpointBeforeReplay));
            const string firstResource = "\"Resources\":[{";
            Check(publishedReport.Contains(firstResource, StringComparison.Ordinal), "Replayed report must include resource totals");
            foreach (string invalidReport in new[]
            {
                altered.ToJsonString(),
                publishedReport.Insert(1, $"\"Seed\":{seed},"),
                publishedReport.Replace(firstResource, firstResource + "\"Item\":\"duplicate\",", StringComparison.Ordinal),
                "{"
            })
            {
                File.WriteAllText(corruptReport, invalidReport);
                try
                {
                    Cultivation.Headless.DemoSoak.Run(corrupt, seed, 1, checkpointDays: 3);
                    throw new InvalidOperationException("An inconsistent replay report was accepted");
                }
                catch (InvalidDataException error) when (error.Message.Contains("Replayed day differs", StringComparison.Ordinal))
                {
                    Check(File.ReadAllText(corruptReport) == invalidReport &&
                        File.ReadAllBytes(corruptCheckpoint).SequenceEqual(checkpointBeforeReplay) &&
                        !File.Exists(Path.Combine(corruptSeed, $"day-{startDay + 2:D6}.json")),
                        "A conflicting report was overwritten or advanced the checkpoint or daily reports");
                    string originalHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(corruptReport)));
                    var evidence = Directory.EnumerateFiles(corruptSeed, "d11-replay-failure-*.json")
                        .Select(file => JsonNode.Parse(File.ReadAllText(file))!)
                        .SingleOrDefault(record => (string?)record["PublishedReportSha256"] == originalHash);
                    Check(evidence is not null && (long?)evidence["CheckpointDay"] == startDay &&
                        (string?)evidence["CheckpointSha256"] == checkpointHash && (string?)evidence["PublishedReport"] == replayName &&
                        JsonNode.DeepEquals(evidence["ReplayedReport"], JsonNode.Parse(publishedReport)),
                        "A rejected replay did not preserve its exact reproduction report and checkpoint identity");
                }
            }
            try
            {
                Cultivation.Headless.DemoSoak.Run(corrupt, seed, 1, checkpointDays: 3);
                throw new Exception("The same inconsistent replay was accepted on retry");
            }
            catch (InvalidDataException error) when (error.Message.Contains("Replayed day differs", StringComparison.Ordinal))
            {
                Check(Directory.EnumerateFiles(corruptSeed, "d11-replay-failure-*.json").Count() == 4,
                    "Retrying the same replay failure created another copy of the evidence");
            }
            Cultivation.Headless.DemoSoak.Run(sparse, seed, 1, checkpointDays: 3);
            foreach (var report in Directory.EnumerateFiles(baselineSeed, "day-*.json"))
                Check(File.ReadAllBytes(report).SequenceEqual(File.ReadAllBytes(Path.Combine(sparseSeed, Path.GetFileName(report)))),
                    "A missing checkpoint changed daily replay");
            foreach (string name in new[] { "d11-current.sqlite", "year-1.sqlite" })
                Check(WorldCodec.Digest(store.Load(Path.Combine(baselineSeed, name))) ==
                    WorldCodec.Digest(store.Load(Path.Combine(sparseSeed, name))),
                    "Sparse checkpoint cadence changed the final world or annual milestone");

            int pauseDay = startDay + 1;
            long daySeconds = startTime / startDay;
            string pausedCheckpoint = Path.Combine(pausedSeed, "d11-current.sqlite");
            Cultivation.Headless.DemoSoak.Run(paused, seed, 10, checkpointDays: 120, stopAfterDay: pauseDay);
            Check(store.Load(pausedCheckpoint).Time!.DiscreteEvents!.WorldTime == daySeconds * pauseDay &&
                File.Exists(Path.Combine(pausedSeed, $"day-{pauseDay:D6}.json")) &&
                !File.Exists(Path.Combine(pausedSeed, $"day-{pauseDay + 1:D6}.json")),
                "Stopping outside the regular cadence did not publish exactly the requested checkpoint");

            File.Copy(pausedCheckpoint, Path.Combine(importedSeed, "d11-current.sqlite"));
            string laterReport = $"day-{pauseDay + 1:D6}.json";
            File.Copy(Path.Combine(baselineSeed, laterReport), Path.Combine(importedSeed, laterReport));
            string matchingReport = $"day-{pauseDay:D6}.json";
            string importedReport = Path.Combine(importedSeed, matchingReport);
            try
            {
                Cultivation.Headless.DemoSoakAudit.VerifyResumeCheckpoint(importedRun, seed);
                throw new Exception("Resume audit accepted a later report in place of the saved day");
            }
            catch (FileNotFoundException error) when (error.FileName == importedReport) { }

            File.Copy(Path.Combine(pausedSeed, matchingReport), importedReport);
            Check(Cultivation.Headless.DemoSoakAudit.VerifyResumeCheckpoint(importedRun, seed) ==
                (pauseDay, daySeconds * pauseDay), "Resume audit did not select the day actually stored in SQLite");
            File.WriteAllText(importedReport, altered.ToJsonString());
            try
            {
                Cultivation.Headless.DemoSoakAudit.VerifyResumeCheckpoint(importedRun, seed);
                throw new Exception("Resume audit accepted an edited report for the saved day");
            }
            catch (InvalidDataException error) when (error.Message.Contains("Checkpoint report mismatch")) { }
            try
            {
                Cultivation.Headless.DemoSoak.Run(importedRun, seed, 1, stopAfterDay: pauseDay);
                throw new Exception("Resume accepted an edited report for the saved day");
            }
            catch (InvalidDataException error) when (error.Message.Contains("Replayed day differs", StringComparison.Ordinal))
            {
                string recorded = Directory.EnumerateFiles(importedSeed, "d11-replay-failure-*.json").Single();
                var evidence = JsonNode.Parse(File.ReadAllText(recorded))!;
                Check((long?)evidence["CheckpointDay"] == pauseDay &&
                    JsonNode.DeepEquals(evidence["ReplayedReport"], JsonNode.Parse(File.ReadAllText(Path.Combine(pausedSeed, matchingReport)))),
                    "A saved-day mismatch did not preserve the report regenerated directly from the checkpoint");
            }

            File.Copy(pausedCheckpoint, Path.Combine(otherSeed, "d11-current.sqlite"));
            try
            {
                Cultivation.Headless.DemoSoakAudit.VerifyResumeCheckpoint(importedRun, seed + 1);
                throw new Exception("Resume audit accepted a world filed under a different seed");
            }
            catch (InvalidDataException error) when (error.Message.Contains("Checkpoint seed")) { }

            Cultivation.Headless.DemoSoak.Run(paused, seed, 10, checkpointDays: 30, stopAfterDay: pauseDay);
            try
            {
                Cultivation.Headless.DemoSoak.Run(paused, seed, 10, checkpointDays: 30, stopAfterDay: startDay);
                throw new Exception("A past stop day was accepted");
            }
            catch (InvalidOperationException error) when (error.Message.Contains("precedes", StringComparison.Ordinal))
            {
                Check(store.Load(pausedCheckpoint).Time!.DiscreteEvents!.WorldTime == daySeconds * pauseDay,
                    "A past stop day changed the durable checkpoint");
            }
            const int afterMilestone = 121;
            Cultivation.Headless.DemoSoak.Run(paused, seed, 10, checkpointDays: 120, stopAfterDay: afterMilestone);
            Cultivation.Headless.DemoSoak.Run(baseline, seed, 10, stopAfterDay: afterMilestone);
            foreach (var report in Directory.EnumerateFiles(baselineSeed, "day-*.json"))
                Check(File.ReadAllBytes(report).SequenceEqual(File.ReadAllBytes(Path.Combine(pausedSeed, Path.GetFileName(report)))),
                    "Pausing or reloading an intermediate milestone changed daily replay");
            foreach (string name in new[] { "d11-current.sqlite", "year-1.sqlite" })
                Check(WorldCodec.Digest(store.Load(Path.Combine(baselineSeed, name))) ==
                    WorldCodec.Digest(store.Load(Path.Combine(pausedSeed, name))),
                    "Pausing or reloading an intermediate milestone changed the world digest");
            try
            {
                Cultivation.Headless.DemoSoak.Run(paused, seed, 10, checkpointDays: 121, stopAfterDay: afterMilestone);
                throw new Exception("An interval beyond the supported resume window was accepted");
            }
            catch (ArgumentOutOfRangeException error) when (error.ParamName == "checkpointDays")
            {
            }

            var level = Cultivation.Headless.DemoSoakLevel.ForRun("L3", 3, compression: false);
            level.VerifyManifest(signedSeed, seed, GameConfiguration.Find(), hasCheckpoint: false, compactDecisions: false);
            Cultivation.Headless.DemoSoak.RunLevel(signed, seed, "L3", stopAfterDay: 120, checkpointDays: 3);
            string annual = Path.Combine(signedSeed, "year-1.sqlite");
            string receiptPath = annual + ".receipt.json";
            string receipt = File.ReadAllText(receiptPath);
            var proof = JsonNode.Parse(receipt)!;
            string Hash(string name) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(signedSeed, name))));
            Check((ulong?)proof["Seed"] == seed && (int?)proof["Day"] == 120 &&
                (string?)proof["CheckpointSha256"] == Hash("year-1.sqlite") &&
                (string?)proof["DailyReportSha256"] == Hash("day-000120.json") && (string?)proof["ManifestSha256"] == Hash("d11-run.json"),
                "Milestone receipt omitted the actual checkpoint, daily report or run identity hash");
            File.Delete(receiptPath);
            Cultivation.Headless.DemoSoak.RunLevel(signed, seed, "L3", stopAfterDay: 120, checkpointDays: 3);
            Check(File.ReadAllText(receiptPath) == receipt, "Interrupted receipt publication did not recover the same exact evidence");

            string priorCheckpointHash = Hash("d11-current.sqlite");
            proof["ManifestSha256"] = new string('A', 64);
            File.WriteAllText(receiptPath, proof.ToJsonString());
            try
            {
                Cultivation.Headless.DemoSoak.RunLevel(signed, seed, "L3", stopAfterDay: 121, checkpointDays: 3);
                throw new Exception("Accepted a milestone receipt for another run");
            }
            catch (InvalidDataException error) when (error.Message.Contains("ManifestSha256", StringComparison.Ordinal))
            {
                Check(Hash("d11-current.sqlite") == priorCheckpointHash && !File.Exists(Path.Combine(signedSeed, "day-000121.json")),
                    "A different run receipt advanced or rewrote the original checkpoint");
            }
        }
        finally
        {
            string[] folders = [baselineSeed, sparseSeed, corruptSeed, pausedSeed, signedSeed, importedSeed, otherSeed];
            foreach (string folder in folders)
            {
                foreach (string file in Directory.EnumerateFiles(folder)) File.Delete(file);
                Directory.Delete(folder);
            }
            foreach (string run in folders.Select(folder => Path.GetDirectoryName(folder)!).Distinct())
                Directory.Delete(run);
            parent.Delete();
        }

        string CreateRun(string name, out string seedFolder)
        {
            string run = Path.Combine(parent.FullName, name);
            seedFolder = Directory.CreateDirectory(Path.Combine(run, $"seed-{seed}")).FullName;
            store.Save(Path.Combine(seedFolder, "d11-current.sqlite"), fixture);
            return run;
        }
    }

    private static void VerifySoakBudgetPause()
    {
        const ulong seed = 73419;
        string root = Directory.CreateTempSubdirectory("d11-budget-").FullName;
        string directory = Path.Combine(root, $"seed-{seed}");
        var budget = new Cultivation.Headless.DemoSoakBudget(OutputBytes: 1);
        try
        {
            Cultivation.Headless.DemoSoak.RunLevel(root, seed, "L0", stopAfterDay: 3, checkpointDays: 3, budget: budget);
            Check(Cultivation.Headless.DemoSoakAudit.VerifyResumeCheckpoint(root, seed).Day == 1,
                "Budget stop must publish a complete day outside the scheduled cadence");
            string checkpoint = Path.Combine(directory, "d11-current.sqlite");
            string manifest = Path.Combine(directory, "d11-run.json");
            byte[] paused = File.ReadAllBytes(checkpoint);
            byte[] identity = File.ReadAllBytes(manifest);
            Cultivation.Headless.DemoSoak.RunLevel(root, seed, "L0", stopAfterDay: 3, checkpointDays: 3, budget: budget);
            Check(File.ReadAllBytes(checkpoint).SequenceEqual(paused) && !File.Exists(Path.Combine(directory, "day-000002.json")),
                "A resume already beyond its output budget must keep the last durable day");
            Cultivation.Headless.DemoSoak.RunLevel(root, seed, "L0", stopAfterDay: 2, checkpointDays: 3);
            Check(Cultivation.Headless.DemoSoakAudit.VerifyResumeCheckpoint(root, seed).Day == 2 &&
                File.ReadAllBytes(manifest).SequenceEqual(identity), "Changing the budget must not change the run identity or prevent continuation");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                foreach (string file in Directory.EnumerateFiles(directory)) File.Delete(file);
                Directory.Delete(directory);
            }
            Directory.Delete(root);
        }
    }

    private static void VerifyUnattendedSoakEvidence()
    {
        const ulong seed = 73419;
        var config = GameConfiguration.Find();
        var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
        var world = PlayableDemoScenario.Create("Unattended battle", seed, role, config);
        var raider = world.Characters.Single(actor => actor.Id == "demo:dungeon:wolf");
        int player = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
        world.Characters[player] = world.Characters[player] with { HexPosition = raider.HexPosition, DemoLocationId = raider.DemoLocationId };
        var engine = new SimulationEngine(world);
        engine.Submit(new("soak-battle-stop", raider.Id, world.ControlledCharacterId, "combat", 1, 0, DecisionSource.Npc, ActionKind.Engage));
        Check(engine.AdvanceTo(0).Reason == AdvanceStopReason.PlayerBattle, "Fixture did not start a player encounter through the normal action entry point");

        string root = Directory.CreateTempSubdirectory("d11-unattended-stop-").FullName;
        string directory = Directory.CreateDirectory(Path.Combine(root, $"seed-{seed}")).FullName;
        try
        {
            var level = Cultivation.Headless.DemoSoakLevel.ForRun("L0", null, compression: false);
            level.VerifyManifest(directory, seed, config, hasCheckpoint: false, compactDecisions: false);
            string checkpoint = Path.Combine(directory, "d11-current.sqlite");
            new SqliteWorldStore().Save(checkpoint, engine.Snapshot());
            byte[] original = File.ReadAllBytes(checkpoint);
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original));
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    Cultivation.Headless.DemoSoak.RunLevel(root, seed, "L0", stopAfterDay: 1);
                    throw new Exception("Unattended soak progressed through a player-controlled battle");
                }
                catch (InvalidOperationException error) when (error.Message.Contains("PlayerBattle", StringComparison.Ordinal))
                {
                    string path = Directory.EnumerateFiles(directory, "d11-unattended-stop-*.json").Single();
                    var evidence = JsonNode.Parse(File.ReadAllText(path))!;
                    Check((string?)evidence["Reason"] == "PlayerBattle" && (string?)evidence["CheckpointSha256"] == hash &&
                        (long?)evidence["TargetSeconds"] == 86400 && (long?)evidence["WorldTime"] == 0 &&
                        original.SequenceEqual(File.ReadAllBytes(checkpoint)) && !File.Exists(Path.Combine(directory, "day-000001.json")),
                        "The unattended stop lost its reproduction or published an incomplete day");
                }
            }
        }
        finally
        {
            foreach (string file in Directory.EnumerateFiles(directory)) File.Delete(file);
            Directory.Delete(directory);
            Directory.Delete(root);
        }
    }

    private static void VerifySoakCheckpointRetention()
    {
        const ulong seed = 73419;
        string root = Directory.CreateTempSubdirectory("d11-retention-").FullName;
        string directory = Path.Combine(root, $"seed-{seed}");
        string retained = Path.Combine(directory, "d11-retained");
        try
        {
            Cultivation.Headless.DemoSoak.RunLevel(root, seed, "L0", stopAfterDay: 3, checkpointDays: 1, retainedCheckpoints: 3);
            string initial = Directory.EnumerateFiles(retained, "day-000001-*.sqlite").Single();
            string second = Directory.EnumerateFiles(retained, "day-000002-*.sqlite").Single();
            string unrelated = Path.Combine(retained, $"day-000001-{Guid.NewGuid():N}");
            const string foreignProof = "{\"Version\":1,\"Day\":1,\"ManifestSha256\":\"another-run\",\"CheckpointSha256\":\"unrelated\"}";
            File.WriteAllText(unrelated + ".proof.json", foreignProof);
            File.WriteAllText(unrelated + ".sqlite", "foreign checkpoint");

            Cultivation.Headless.DemoSoak.RunLevel(root, seed, "L0", stopAfterDay: 4, checkpointDays: 1, retainedCheckpoints: 3);
            string third = Directory.EnumerateFiles(retained, "day-000003-*.sqlite").Single();
            Check(Cultivation.Headless.DemoSoakAudit.VerifyResumeCheckpoint(root, seed).Day == 4 &&
                !File.Exists(initial) && File.ReadAllText(unrelated + ".proof.json") == foreignProof &&
                File.ReadAllText(unrelated + ".sqlite") == "foreign checkpoint" &&
                Directory.EnumerateFiles(directory, "day-*.json").Count() == 4,
                "Rotation must retain the verified recent checkpoints and remove only superseded copies it owns");
            Cultivation.Headless.DemoSoakAudit.CheckpointReport(second, Path.Combine(directory, "day-000002.json"));
            Cultivation.Headless.DemoSoakAudit.CheckpointReport(third, Path.Combine(directory, "day-000003.json"));
        }
        finally
        {
            if (Directory.Exists(retained))
            {
                foreach (string file in Directory.EnumerateFiles(retained)) File.Delete(file);
                Directory.Delete(retained);
            }
            if (Directory.Exists(directory))
            {
                foreach (string file in Directory.EnumerateFiles(directory)) File.Delete(file);
                Directory.Delete(directory);
            }
            Directory.Delete(root);
        }
    }

    private static void VerifySmallGameCoverage()
    {
        var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
            .Single(candidate => candidate.Id == "wanderer");
        var world = PlayableDemoScenario.Create("Small game audit", 73419, role);
        var map = world.HexMap!;
        var tile = map.Tiles.First(item => item.Forest && HexNavigation.Passable(item) &&
            item.Settlement is null && item.PlaceId is null && RegionGeometry.At(map, item.Coord) is not null);
        int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
        var player = world.Characters[index] with
        {
            HexPosition = tile.Coord, DemoLocationId = RegionGeometry.LocalPlace(map, tile.Coord),
            RegionId = RegionGeometry.At(map, tile.Coord)!.Id
        };
        world.Characters[index] = player;
        string region = player.RegionId!;
        var baseline = DemoWildHuntingActions.SummarizeForAudit(world).Single(row => row.RegionId == region);
        int abundance = DemoWildHuntingActions.Abundance(world, player.Id, tile.Coord)!.Value;
        Check(baseline.HuntingCells > 1 && baseline.CellsWithGame == baseline.HuntingCells &&
            baseline.VisitedHuntingCells == 0, "The audit omitted fresh habitat with no stored receipts");
        world.RandomState = Enumerable.Range(1, 1000).Select(value => (ulong)value).First(seed =>
            (int)((ulong)new SeededRandom(seed).NextUInt32() * 100 >> 32) < abundance);
        var engine = new SimulationEngine(world);
        engine.Submit(new("s10-audit-hunt", player.Id, tile.Coord.ToString(), "food", 1, 0,
            DecisionSource.Player, ActionKind.HuntSmallGame));
        engine.AdvanceTo(DiscreteTime.SecondsPerStep(world));
        var hunted = DemoWildHuntingActions.SummarizeForAudit(engine.Snapshot()).Single(row => row.RegionId == region);
        Check(hunted is { VisitedHuntingCells: 1, RecoveredHuntingCells: 0, CellsBelowCapacity: 1 },
            "The audit did not show the actual successful hunt's habitat as depleted");
        engine.AdvanceTo(3L * world.Time!.Rules.TicksPerDay * DiscreteTime.SecondsPerStep(world));
        var recovered = DemoWildHuntingActions.SummarizeForAudit(engine.Snapshot()).Single(row => row.RegionId == region);
        Check(recovered is { VisitedHuntingCells: 1, RecoveredHuntingCells: 1, CellsBelowCapacity: 0 } &&
            recovered.CellsWithGame == baseline.CellsWithGame,
            "The audit did not show recovery through the shared simulation calendar");
    }

    private static void VerifyMarketSnapshotCoverage()
    {
        var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
            .Single(candidate => candidate.Id == "wanderer");
        var world = PlayableDemoScenario.Create("Market audit fixture", 73419, role);
        var venue = world.Time!.MarketOrders!.Settings.Rules.Venues.Single(item => item.Id == "market");
        var local = world.Characters.Where(actor => actor.Health > 0 && !actor.Hostile &&
            MarketOrders.IsAtVenue(world, actor, venue)).ToArray();
        Check(local.Any(actor => actor.Id == world.ControlledCharacterId), "Fixture needs the player in the audited market");
        var smith = local.First(actor => actor.TestProfession == TestProfession.Smith);
        var customer = local.First(actor => actor.Id != world.ControlledCharacterId && actor.TestProfession == TestProfession.None &&
            PaidLifeServices.Present(actor, smith) && PaidLifeServices.Need(world, actor, "iron-sword"));
        foreach (string item in new[] { "spirit-stone", "iron-material" })
            world.Ledger.Add(new(world.NextSequence++, 0, "smith-demand-fixture", "$genesis", customer.Id, item, 100, "Genesis"));
        string original = WorldCodec.Digest(world);
        var demand = MarketMaterialDiagnostics.Inspect(world).ToArray();
        Check(demand.Any(specialist => specialist.Profession == "Smith" &&
                specialist.Materials.Any(material => material.ResourceId == "iron-material" && material.Required >= 4)) &&
            demand.All(specialist => specialist.Materials.All(material => material.BestLocalAsk is null &&
                !material.CanAffordAnAsk && material.Deficit == Math.Max(0, material.Required - material.Held))) &&
            WorldCodec.Digest(world) == original, "The reported material demand omitted an existing target or changed the world");
        Check(demand.Any(specialist => specialist.MoneyFlows.Any(flow => flow.Credits > 0)) &&
            demand.All(specialist => specialist.MoneyFlows.Sum(flow => flow.Credits - flow.Debits) == specialist.SpendableMoney),
            "Specialists' reported money flows did not reconcile with their actual cash.");
        decimal expectedPrice = decimal.Ceiling(MarketOrders.Reference(world, venue.Id, "herb"));
        var temp = Directory.CreateTempSubdirectory("d11-market-coverage-");
        string path = Path.Combine(temp.FullName, "world.sqlite");
        try
        {
            new SqliteWorldStore().Save(path, world);
            var stdout = Console.Out;
            using var output = new StringWriter();
            try
            {
                Console.SetOut(output);
                Cultivation.Headless.DemoSoakAudit.MarketSnapshot(path);
            }
            finally
            {
                Console.SetOut(stdout);
            }
            var result = JsonNode.Parse(output.ToString())!;
            Check(result["StockByMarket"]!.AsArray().Count == 0, "An empty order book reported live orders");
            Check(result["MarketCoverage"] is JsonArray, "Market audit omitted quiet venues");
            Check(result["SpecialistMaterialDemand"]!.AsArray().Count == demand.Length,
                "Empty order book concealed current specialist material demand");
            Check(result["SpecialistMaterialDemand"]!.AsArray().All(row => row?["MoneyFlows"] is JsonArray),
                "The SQLite market audit omitted the currency flow evidence.");
            var smithReport = result["SmithCommissionDemand"]!.AsArray().Single(row => (string?)row!["SmithId"] == smith.Id)!;
            var sword = smithReport["Services"]!.AsArray().Single(row => (string?)row!["Service"] == "iron-sword")!;
            Check((int?)smithReport["LocalResidents"] == world.Characters.Count(actor => actor.Id != world.ControlledCharacterId &&
                    actor.Id != smith.Id && !actor.Hostile && actor.Health > 0 && actor.MonsterKind == MonsterKind.None && PaidLifeServices.Present(actor, smith)) &&
                (int?)sword["ProspectiveClients"] > 0 && (int?)sword["ValidClients"] > 0 && (int?)sword["SettledServices"] == 0 &&
                (long?)sword["MoneyReceived"] == 0, "The audit missed a feasible local customer or counted intent as a paid commission");
            string crystal = MarketOrders.SpiritStoneResource(world)!;
            Check(result["TradeCurrency"]?["ResourceId"]?.GetValue<string>() == "spirit-stone" &&
                result["TradeCurrency"]?["Name"]?.GetValue<string>() == "錢財" &&
                result["SpiritStoneCurrency"]?["ResourceId"]?.GetValue<string>() == crystal &&
                result["SpecialistMaterialDemand"]!.AsArray().All(row => row!["SpiritStoneStock"]!.GetValue<long>() ==
                    Inventory.Balance(world, row["ActorId"]!.GetValue<string>(), crystal)),
                "The report confused buy-order cash with the separate Demo spirit stones.");
            var supply = result["CommercialHideSupply"]!;
            Check(supply["Sites"]!.AsArray().Count == 0 &&
                supply["MinimumAbundance"]!.GetValue<int>() == world.HexMap!.DemoWildHunting!.Rules.MarketMinimumAbundance,
                "An untouched habitat reported commercial activity or the wrong threshold");
            var herb = result["MarketCoverage"]!.AsArray().Single(row =>
                row!["VenueId"]!.GetValue<string>() == "market" && row["ResourceId"]!.GetValue<string>() == "herb")!;
            Check(herb["BestBid"] is null && herb["BestAsk"] is null &&
                herb["BudgetPrice"]!.GetValue<decimal>() == expectedPrice,
                "Empty quotes should remain absent and the budget estimate should use the reference price");
            Check(herb["OpenBuyEscrowMoney"]!.GetValue<decimal>() == 0 && herb["OpenSellEscrowUnits"]!.GetValue<decimal>() == 0,
                "An empty order book reported escrow");
            var regions = world.HexMap!.Regional!.Regions;
            var herbSources = result["HerbSources"]!.AsArray();
            Check(herbSources.Count == regions.Count, "The audit omitted a regional herb source");
            foreach (var region in regions)
            {
                var source = herbSources.Single(row => row!["RegionId"]!.GetValue<string>() == region.Id)!;
                Check(source["SourceHerbs"]!.GetValue<long>() == Inventory.Balance(world, region.ResourceOwner, "herb") &&
                    source["Cell"]!.GetValue<string>() == region.Resource.ToString(), "The audit reported incorrect source stock or location");
                var facility = source["SectFacility"];
                if (region.Id != regions[0].Id) Check(facility is null, "The sect facility was assigned to an outer region");
                else
                {
                    var sect = world.SectFacilities!;
                    var owner = world.Organizations.Single(org => org.Id == sect.OrganizationId);
                    var leader = world.Characters.Single(actor => actor.Id == owner.LeaderId);
                    Check(facility!["OrganizationId"]!.GetValue<string>() == sect.OrganizationId &&
                        facility["ReservedHerbs"]!.GetValue<long>() == sect.ReservedHerbs &&
                        facility["TreasuryHerbs"]!.GetValue<long>() == Inventory.Balance(world, sect.OrganizationId, "herb") &&
                        facility["Leader"]!["Id"]!.GetValue<string>() == leader.Id &&
                        facility["Leader"]!["AtVenue"]!.GetValue<bool>() == MarketOrders.IsAtVenue(world, leader, venue) &&
                        facility["OwnSellOrders"]!.GetValue<int>() == 0 && facility["LastSellOrderSeconds"] is null,
                        "The market report conflated treasury stock, leader access or actual sales");
                }
            }
            Check(herb["ResidentsAtVenue"]!.GetValue<int>() == local.Length &&
                herb["ResidentsAtVenueWithCashAtBudgetPrice"]!.GetValue<int>() ==
                    local.Count(actor => Inventory.Balance(world, actor.Id, "spirit-stone") >= expectedPrice),
                "Market audit used incorrect residents or funds for the budget count");
            var npcResidents = local.Where(actor =>
                actor.Id != world.ControlledCharacterId && actor.MonsterKind == MonsterKind.None).ToArray();
            Check(herb["NpcResidentsAtVenue"]?.GetValue<int>() == npcResidents.Length &&
                herb["NpcStockAtVenue"]?.GetValue<long>() == npcResidents.Sum(actor => Inventory.Balance(world, actor.Id, "herb")) &&
                herb["NpcResidentsAtVenueWithCashAtBudgetPrice"]?.GetValue<int>() ==
                    npcResidents.Count(actor => Inventory.Balance(world, actor.Id, "spirit-stone") >= expectedPrice),
                "NPC market totals included stock or funds from the player");
        }
        finally
        {
            File.Delete(path);
            temp.Delete();
        }
    }

    private static void VerifySoakAuditDailyInvariants()
    {
        const ulong seed = 73419;
        var temp = Directory.CreateTempSubdirectory("d11-daily-audit-");
        string reports = Directory.CreateDirectory(Path.Combine(temp.FullName, $"seed-{seed}")).FullName;
        try
        {
            for (int day = 1; day <= 3; day++)
            {
                var report = JsonNode.Parse("""
                    {
                      "Seed":73419, "Actors":2, "LivingResidents":1,
                      "Settlements":[{"Population":5,"WorkingPopulation":3}],
                      "Ecology":[{"Count":0,"Capacity":2}],
                      "LastTrades":[], "LastOrderBookFills":[],
                      "Resources":[{"Item":"herb","Sources":{"$genesis":12},"Consumed":{"used":2},
                                    "Available":8,"Reserved":2,"Circulating":10}]
                    }
                    """)!.AsObject();
                report["Day"] = day;
                report["WorldSeconds"] = day * 86400;
                report["Decisions"] = day;
                if (day > 1)
                {
                    report["Wildlife"] = JsonNode.Parse("""
                        {
                          "SmallGame":[{"RegionId":"valley","HuntingCells":2,"CellsWithGame":1,
                          "CellsBelowCapacity":1,"VisitedHuntingCells":1,"RecoveredHuntingCells":1}],
                          "ActiveDens":1,"RankedWolves":1,"MaximumWolfRank":2
                        }
                        """);
                    if (day == 3)
                    {
                        report["Wildlife"]!["SmallGame"]![0]!["CellsWithGame"] = 0;
                        report["Resources"]![0]!["Sources"]!["$gather"] = 5;
                        report["Resources"]![0]!["Consumed"]!["used"] = 7;
                    }
                }
                File.WriteAllText(Path.Combine(reports, $"day-{day:D6}.json"), report.ToJsonString());
            }
            Cultivation.Headless.DemoSoakAudit.Run(temp.FullName, seed, 3);
            var originalOutput = Console.Out;
            using var periodOutput = new StringWriter();
            try
            {
                Console.SetOut(periodOutput);
                Cultivation.Headless.DemoSoakAudit.PeriodReports(temp.FullName, seed, 3, daysPerYear: 2);
            }
            finally { Console.SetOut(originalOutput); }
            var finalReport = JsonNode.Parse(periodOutput.ToString())!;
            var ecologyGap = finalReport["Summary"]!["PositiveEcologyGroupGaps"]!.AsArray().Single()!;
            var smallGameGap = finalReport["Summary"]!["SmallGameGaps"]!.AsArray().Single()!;
            Check(ecologyGap["FirstDay"]!.GetValue<int>() == 1 && ecologyGap["LastDay"]!.GetValue<int>() == 3 &&
                smallGameGap["FirstDay"]!.GetValue<int>() == 3 && smallGameGap["LastDay"]!.GetValue<int>() == 3,
                "The audit joined unreported wildlife coverage to an actual gap or misidentified the positive group gap.");
            var periods = finalReport["Periods"]!.AsArray();
            var annual = periods.Where(period => period!["Period"]!.GetValue<string>() == "year").ToArray();
            Check(annual.Length == 2 && annual[0]!["Complete"]!.GetValue<bool>() &&
                annual[0]!["Decisions"]!.GetValue<long>() == 2 &&
                annual[0]!["WildlifeReportedDays"]!.GetValue<int>() == 1 &&
                annual[0]!["DaysWithSmallGame"]!.GetValue<int>() == 1 &&
                annual[0]!["DaysWithPositiveEcologyGroup"]!.GetValue<int>() == 0 &&
                annual[1]!["FirstDay"]!.GetValue<int>() == 3 && !annual[1]!["Complete"]!.GetValue<bool>() &&
                annual[1]!["Decisions"]!.GetValue<long>() == 1 && annual[1]!["DaysWithSmallGame"]!.GetValue<int>() == 0,
                "Periodic reporting duplicated decisions or marked a partial year complete");
            var initial = annual[0]!["ResourceFlows"]!.AsArray().Single()!;
            var later = annual[1]!["ResourceFlows"]!.AsArray().Single()!;
            Check(annual[0]!["IncludesOpeningIssuance"]!.GetValue<bool>() &&
                !annual[1]!["IncludesOpeningIssuance"]!.GetValue<bool>() &&
                initial["OpeningCirculating"]!.GetValue<long>() == 0 && initial["Issued"]!["$genesis"]!.GetValue<long>() == 12 &&
                initial["Consumed"]!["used"]!.GetValue<long>() == 2 && later["OpeningCirculating"]!.GetValue<long>() == 10 &&
                later["Issued"]!.AsObject().Count == 1 && later["Issued"]!["$gather"]!.GetValue<long>() == 5 &&
                later["Consumed"]!["used"]!.GetValue<long>() == 5 &&
                annual[1]!["ClosingResources"]![0]!["Circulating"]!.GetValue<long>() == 10 &&
                annual[1]!["ClosingWorkers"]!.GetValue<int>() == 3 &&
                annual[0]!["LongestDaysWithoutOrderFills"]!.GetValue<int>() == 2 &&
                annual[1]!["LongestDaysWithoutOrderFills"]!.GetValue<int>() == 1,
                "Periodic resource flows must reconcile with stock without counting past issuance, and report workers and gaps within each period");

            string middle = Path.Combine(reports, "day-000002.json");
            string valid = File.ReadAllText(middle);
            var cases = new (Action<JsonNode> Damage, string Message)[]
            {
                (row => row["LivingResidents"] = -1, "Invalid living population"),
                (row => row["Settlements"]![0]!["WorkingPopulation"] = 6, "Invalid settlement population"),
                (row => row["Ecology"]![0]!["Count"] = -1, "Invalid ecology population"),
                (row => row.AsObject().Remove("Ecology"), "Missing or invalid ecology array"),
                (row => row["Ecology"] = null, "Missing or invalid ecology array"),
                (row => row["Ecology"] = new JsonObject(), "Missing or invalid ecology array"),
                (row => row["Wildlife"]!["SmallGame"]![0]!["CellsWithGame"] = 3, "Invalid daily wildlife summary"),
                (row => row["LastOrderBookFills"] = null, "Invalid closing fills array"),
                (row => row["LastOrderBookFills"] = new JsonObject(), "Invalid closing fills array"),
                (row => row["Resources"]![0]!["Available"] = -1, "Resource conservation failed for herb"),
                (row => row["Resources"]![0]!["Sources"]!["$genesis"] = 11, "Resource conservation failed for herb"),
                (row => {
                    row["Resources"]![0]!["Sources"]!["$genesis"] = 11;
                    row["Resources"]![0]!["Consumed"]!["used"] = 1;
                }, "Cumulative source decreased for herb"),
                (row => {
                    row["Resources"]![0]!["Consumed"]!.AsObject().Remove("used");
                    row["Resources"]![0]!["Available"] = 10;
                    row["Resources"]![0]!["Circulating"] = 12;
                }, "Cumulative consumption decreased for herb"),
                (row => row["Resources"] = new JsonArray(), "Resource disappeared: herb")
            };
            foreach (var (damage, message) in cases)
            {
                var row = JsonNode.Parse(valid)!;
                damage(row);
                File.WriteAllText(middle, row.ToJsonString());
                try
                {
                    Cultivation.Headless.DemoSoakAudit.Run(temp.FullName, seed, 3);
                    throw new InvalidOperationException($"Audit accepted day 2 with {message}");
                }
                catch (InvalidDataException error) when (error.Message.Contains(message, StringComparison.Ordinal) &&
                    error.Message.Contains("day-000002.json", StringComparison.Ordinal)) { }
            }

            var fills = JsonNode.Parse("""
                [{"Id":"boundary-fill","BuyOrderId":"buy","SellOrderId":"sell","VenueId":"town",
                  "ResourceId":"herb","Quantity":1,"UnitPrice":3,"AtSeconds":86400}]
                """)!;
            var nextDay = JsonNode.Parse(valid)!;
            nextDay["LastOrderBookFills"] = fills.DeepClone();
            File.WriteAllText(middle, nextDay.ToJsonString());
            string final = Path.Combine(reports, "day-000003.json");
            var lastDay = JsonNode.Parse(File.ReadAllText(final))!;
            lastDay["LastOrderBookFills"] = fills;
            File.WriteAllText(final, lastDay.ToJsonString());
            var stdout = Console.Out;
            using var summary = new StringWriter();
            try
            {
                Console.SetOut(summary);
                Cultivation.Headless.DemoSoakAudit.Run(temp.FullName, seed, 3);
            }
            finally
            {
                Console.SetOut(stdout);
            }
            var result = JsonNode.Parse(summary.ToString())!;
            Check(result["FirstOrderFillDay"]?.GetValue<int>() == 2 &&
                result["DaysWithOrderFills"]!.GetValue<int>() == 1 &&
                result["ClosingDaysWithoutOrderFills"]!.GetValue<int>() == 1,
                "A new fill on the previous boundary must be counted exactly once");

            foreach (var (damage, message) in new (Action<JsonNode>, string)[]
            {
                (row => row["LastOrderBookFills"] = new JsonArray(), "Closing fill disappeared"),
                (row => row["LastOrderBookFills"]![0]!["UnitPrice"] = 4, "Closing fill changed"),
                (row => row["LastOrderBookFills"]![0]!["Id"] = "retroactive-fill", "predates the reporting interval")
            })
            {
                var row = lastDay.DeepClone();
                damage(row);
                File.WriteAllText(final, row.ToJsonString());
                try
                {
                    Cultivation.Headless.DemoSoakAudit.Run(temp.FullName, seed, 3);
                    throw new InvalidOperationException($"Audit accepted day 3 with {message}");
                }
                catch (InvalidDataException error) when (error.Message.Contains(message, StringComparison.Ordinal) &&
                    error.Message.Contains("day-000003.json", StringComparison.Ordinal)) { }
            }

            string first = Path.Combine(reports, "day-000001.json");
            var legacy = JsonNode.Parse(File.ReadAllText(first))!.AsObject();
            legacy.Remove("LivingResidents");
            legacy.Remove("LastOrderBookFills");
            legacy["Resources"] = JsonNode.Parse("""
                [{"Item":"herb","Sources":{"$genesis":12},"Destinations":{"$escrow:service":2}}]
                """);
            File.WriteAllText(first, legacy.ToJsonString());
            try
            {
                Cultivation.Headless.DemoSoakAudit.Run(temp.FullName, seed, 3);
                throw new InvalidOperationException("Strict audit accepted a legacy report");
            }
            catch (InvalidDataException error) when (error.Message.Contains("day-000001.json", StringComparison.Ordinal)) { }

            var olderStockReport = nextDay.DeepClone();
            olderStockReport["Resources"]![0]!.AsObject().Remove("Available");
            olderStockReport["Resources"]![0]!.AsObject().Remove("Reserved");
            File.WriteAllText(middle, olderStockReport.ToJsonString());
            File.WriteAllText(final, lastDay.ToJsonString());
            using var legacySummary = new StringWriter();
            try
            {
                Console.SetOut(legacySummary);
                Cultivation.Headless.DemoSoakAudit.Run(temp.FullName, seed, 3, allowLegacyReports: true);
            }
            finally
            {
                Console.SetOut(stdout);
            }
            var partial = JsonNode.Parse(legacySummary.ToString())!.AsObject();
            Check(partial["LegacyReportingDays"]?.GetValue<int>() == 1 &&
                partial["DaysWithoutResourceStockBreakdown"]?.GetValue<int>() == 2 &&
                partial.ContainsKey("LivingResidents") && partial["LivingResidents"] is null &&
                partial.ContainsKey("DaysWithOrderFills") && partial["DaysWithOrderFills"] is null &&
                partial["LegacyClosingResourceFlows"]![0]!["Destinations"]!["$escrow:service"]?.GetValue<int>() == 2 &&
                partial["ClosingResources"]![0]!["Circulating"]?.GetValue<int>() == 10,
                "Legacy audit must preserve verified resource results and identify unavailable resident and fill totals");

            var incomplete = lastDay.DeepClone().AsObject();
            incomplete.Remove("LivingResidents");
            incomplete.Remove("LastOrderBookFills");
            File.WriteAllText(final, incomplete.ToJsonString());
            try
            {
                Cultivation.Headless.DemoSoakAudit.Run(temp.FullName, seed, 3, allowLegacyReports: true);
                throw new InvalidOperationException("Legacy audit accepted a missing modern report field");
            }
            catch (InvalidDataException error) when (error.Message.Contains("day-000003.json", StringComparison.Ordinal)) { }
        }
        finally
        {
            foreach (string report in Directory.EnumerateFiles(reports)) File.Delete(report);
            Directory.Delete(reports);
            temp.Delete();
        }
    }

    static string Projection(WorldState w)
    {
        var copy=WorldCodec.Clone(w);copy.Performance=null;copy.AiUpdates.Clear();
        copy.Events.RemoveAll(e=>e.Kind is "Decision" or "DecisionBudget" or "PlanInvalidated" or "PartyWaiting");
        var node=JsonNode.Parse(WorldCodec.Serialize(copy))!;
        void Clean(JsonNode? n){if(n is JsonObject o){o.Remove("DecisionDetail");foreach(var p in o.ToArray())Clean(p.Value);}else if(n is JsonArray a)foreach(var c in a)Clean(c);}
        Clean(node);return node.ToJsonString();
    }
    public static IEnumerable<(string Name,Action Body)> Cases=>new(string,Action)[]{
        ("D11 unattended player battle preserves evidence without advancing the durable stop", VerifyUnattendedSoakEvidence),
        ("D11 checkpoint rotation verifies retained copies and protects unrelated history", VerifySoakCheckpointRetention),
        ("D11 output budget pauses at a verified boundary and permits continuation with a new budget", VerifySoakBudgetPause),
        ("D11 read-only L0 checkpoint replays preserve the source and produce the same world", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Read-only replay", 73419, role, config);
            string path = Path.Combine(Path.GetTempPath(), "d11-read-only-" + Guid.NewGuid().ToString("N") + ".sqlite");
            try
            {
                new SqliteWorldStore().Save(path, world);
                string before = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
                var first = JsonNode.Parse(Cultivation.Headless.DemoCheckpointReplay.Inspect(path, 1))!;
                var second = JsonNode.Parse(Cultivation.Headless.DemoCheckpointReplay.Inspect(path, 1))!;
                Check(first["SourceFileSha256"]!.GetValue<string>() == before &&
                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))) == before &&
                    first["WorldDigest"]!.GetValue<string>() == second["WorldDigest"]!.GetValue<string>() &&
                    first["StartedAt"]!.GetValue<long>() == 0 && first["EndedAt"]!.GetValue<long>() ==
                        DiscreteTime.SecondsPerStep(world) * world.Time!.Rules.TicksPerDay &&
                    first["Ledger"]!.AsArray().Count > 0,
                    "A read-only replay modified its input, was nondeterministic, or omitted actual progress.");
            }
            finally { File.Delete(path); }
        }),
        ("D11 streamed snapshot footprint measures actual UTF-8 field bytes and record counts", VerifySnapshotFootprint),
        ("QT-A04 streaming action queries return the exact original ledger and event rows", VerifyStreamedActionHistory),
        ("S10 cumulative resource totals match a full ledger scan across batches and account changes", VerifyResourceRollup),
        ("S10 a recorded test level resumes with matching identity and rejects another level", VerifySoakLevelIdentity),
        ("S10 sparse long-run checkpoints preserve daily replay and reject a conflicting prepublished report", VerifySoakCheckpointCadence),
        ("D11 daily audit rejects negative populations and resource imbalances before the final report", VerifySoakAuditDailyInvariants),
        ("D11 market audit reports stock and purchasing power even when the book is empty", VerifyMarketSnapshotCoverage),
        ("S10 ecology audit counts fresh, hunted and recovered small-game habitat", VerifySmallGameCoverage),
        ("Long history snapshots preserve every ledger row, event and processed ID with independent lists",()=>{
            var original=DemoWorld.Create();
            for(int i=0;i<20000;i++)
            {
                string id=$"history:{i}";
                original.Events.Add(new(original.NextSequence++,i,id,"Decision","日常工作"));
                original.Ledger.Add(new(original.NextSequence++,i,id,"$genesis","player","herb",1,"Genesis"));
                original.ProcessedIntentIds.Add(id);
            }
            WorldCodec.Clone(DemoWorld.Create());
            long before=GC.GetAllocatedBytesForCurrentThread();
            var baseline=System.Text.Json.JsonSerializer.Deserialize<WorldState>(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(original))!;
            long baselineBytes=GC.GetAllocatedBytesForCurrentThread()-before;
            before=GC.GetAllocatedBytesForCurrentThread();
            var copy=WorldCodec.Clone(original);
            long cloneBytes=GC.GetAllocatedBytesForCurrentThread()-before;
            Check(WorldCodec.Digest(copy)==WorldCodec.Digest(baseline),"Clone altered persisted data");
            copy.Events.Clear();copy.Ledger.Clear();copy.ProcessedIntentIds.Clear();
            Check(original.Events.Count>=20000 && original.Ledger.Count>=20000 && original.ProcessedIntentIds.Count>=20000,"Clone mutated original lists");
            Console.WriteLine($"D11_CLONE managed_allocated_bytes baseline={baselineBytes} current={cloneBytes} history_rows_each=20000");
        }),
        ("Decision trace clones isolate reasons, candidates and both knowledge arrays",()=>{
            var world=MarketOrderTests.Fresh();
            var decisions=world.Time!.EventDecisions!;
            string actor=world.ControlledCharacterId;
            var quote=new MarketQuote("market","herb",4,3,8,0,"fixture");
            var trace=new DecisionTrace(actor,0,[DecisionTrigger.Startup],true,"Buy",
                [new(ActionKind.Buy,"market",1,"fixture",null)],"fixture")
            {
                Knowledge=[new(actor,"valley","town",quote,0,10,1,"fixture")],
                LocalKnowledge=[new(DecisionKnowledgeKind.Sight,"town","fixture",0,10,1)]
            };
            decisions.Traces[actor]=trace;
            var copy=WorldCodec.Clone(world);
            Check(WorldCodec.Digest(copy)==WorldCodec.Digest(world),"Decision clone changed world digest");
            var cloned=copy.Time!.EventDecisions!.Traces[actor];
            cloned.Reasons[0]=DecisionTrigger.IdleRetry;
            cloned.Candidates[0]=cloned.Candidates[0] with {Score=0};
            cloned.Knowledge[0]=cloned.Knowledge[0] with {ExpiresAt=1};
            cloned.LocalKnowledge[0]=cloned.LocalKnowledge[0] with {SubjectId="away"};
            copy.Time.EventDecisions.Traces.Clear();
            Check(decisions.Traces[actor].Reasons[0]==DecisionTrigger.Startup && trace.Candidates[0].Score==1 &&
                trace.Knowledge[0].ExpiresAt==10 && trace.LocalKnowledge[0].SubjectId=="town","Snapshot mutation leaked");
        }),
        ("Validated batch rollback restores all state and diagnostics on a failed later tick",()=>{
            var e=new SimulationEngine(MortalCultivationScenario.Create(),new FailingPlanner());string before=WorldCodec.Digest(e.Snapshot());bool failed=false;
            try{e.StepValidatedBatch(10,10);}catch(InvalidOperationException error)when(error.Message.Contains("rollback probe")){failed=true;}
            Check(failed&&WorldCodec.Digest(e.Snapshot())==before&&e.LastDiagnostics is null,"Batch exposed partially committed state");
        }),
        ("Validated batches match original per tick world exactly",()=>{
            var w=MortalCultivationScenario.Create();var ordinary=new SimulationEngine(w);var batched=new SimulationEngine(w);
            for(int n=0;n<120;n++)ordinary.Step(true);
            Check(batched.StepValidatedBatch(120,120)==120,"Batch step count wrong");
            Check(WorldCodec.Digest(ordinary.Snapshot())==WorldCodec.Digest(batched.Snapshot()),"Batch changed world outcomes");
        }),
        ("Measurement diagnostics and full rate LOD preserve economic and growth state",()=>{
            var w=MortalCultivationScenario.Create();var baseline=new SimulationEngine(w);
            var settings=GameConfiguration.Find().Read<Cultivation.Headless.SpecialistLongRunReport.Settings>("testing/specialists-long-run.json");
            var instrumented=WorldCodec.Clone(w);instrumented.Performance=settings.Performance;var measured=new SimulationEngine(instrumented);
            for(int n=0;n<240;n++)baseline.Step(true);
            var archived=new List<WorldEvent>();
            measured.StepValidatedBatch(120,120,validateEveryTick:false);archived.AddRange(measured.ArchiveMeasurementEvents(60));
            measured.StepValidatedBatch(240,120,validateEveryTick:false);archived.AddRange(measured.ArchiveMeasurementEvents(120));
            var result=measured.Snapshot();result.Events=result.Events.Concat(archived).OrderBy(e=>e.Sequence).ToList();
            Check(Projection(baseline.Snapshot())==Projection(result),"Measurement changed simulation outcomes");
        })
    };
}
