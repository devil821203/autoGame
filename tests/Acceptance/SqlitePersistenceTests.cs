using Cultivation.Domain;
using Cultivation.Headless;
using Cultivation.Simulation;
using Cultivation.Persistence;
using System.Text.Json.Nodes;

internal static class SqlitePersistenceTests
{
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    private sealed class Files:IDisposable
    {
        internal readonly string DirectoryPath=Path.Combine(Path.GetTempPath(),"cultivation-r4-"+Guid.NewGuid().ToString("N"));
        internal Files()=>Directory.CreateDirectory(DirectoryPath);
        internal string PathFor(string name)=>Path.Combine(DirectoryPath,name);
        public void Dispose(){foreach(string path in Directory.GetFiles(DirectoryPath))File.Delete(path);Directory.Delete(DirectoryPath);}
    }
    private static WorldState Fresh()
    {
        var w=TestScenarioCatalog.Create("methods");DiscreteTime.EnableFresh(w);ActionLifecycle.EnableFresh(w);EventDecisions.EnableFresh(w);ContentProfile.EnableFresh(w);return w;
    }
    private static ActionIntent Train()=>new("r4-batch","player","player","method:QingyunFist",6,0,DecisionSource.Player,ActionKind.TrainMortalAttribute);
    private static void Reject(Action action,string message){try{action();throw new Exception(message);}catch(InvalidDataException){}}

    private static WorldState SegmentedWorld()
    {
        var engine = new SimulationEngine(Fresh());
        engine.Submit(Train());
        engine.AdvanceTo(600, true);
        var world = engine.Snapshot();
        string detail = new('界', 450_000);
        for (int i = 0; i < 4; i++)
            world.Events.Add(new(world.NextSequence++, world.Clock.Tick, "segment-fixture", "Probe", detail + i));
        return world;
    }

    private static void VerifySoakPublicationRecovery()
    {
        using var files = new Files();
        const ulong seed = 73419;
        const long secondsPerDay = 86400;
        string root = files.PathFor($"seed-{seed}");
        Directory.CreateDirectory(root);
        string checkpoint = Path.Combine(root, "d11-current.sqlite");
        string firstReport = Path.Combine(root, "day-000001.json");
        string secondReport = Path.Combine(root, "day-000002.json");
        var preservedEvidence = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            BlockPublication(checkpoint);
            Check(!File.Exists(firstReport), "A report was published without a checkpoint");

            BlockPublication(firstReport);
            var store = new SqliteWorldStore();
            Check(store.Load(checkpoint).Time!.DiscreteEvents!.WorldTime == secondsPerDay,
                "The daily checkpoint was lost when report publication failed");
            string firstCheckpoint = Path.Combine(root, "first-checkpoint.sqlite");
            File.Copy(checkpoint, firstCheckpoint);

            BlockPublication(secondReport);
            using var report = System.Text.Json.JsonDocument.Parse(File.ReadAllText(firstReport));
            var day = report.RootElement;
            Check(day.GetProperty("Seed").GetUInt64() == seed && day.GetProperty("Day").GetInt64() == 1 &&
                day.GetProperty("WorldSeconds").GetInt64() == secondsPerDay, "Recovery did not publish the correct report");
            DemoSoakAudit.CheckpointReport(firstCheckpoint, firstReport);
            var milestone = JsonNode.Parse(DemoSoakAudit.MilestoneSnapshot(firstCheckpoint, firstReport))!;
            Check(milestone["CheckpointVerified"]!.GetValue<bool>() &&
                milestone["Market"]!["Seed"]!.GetValue<ulong>() == seed &&
                milestone["Ecology"]!["Seed"]!.GetValue<ulong>() == seed,
                "Combined milestone audit did not verify each view of the same seed");
            string fromSqlite = DemoSoakAudit.CreateCheckpointReport(firstCheckpoint);
            Check(JsonNode.DeepEquals(JsonNode.Parse(fromSqlite), JsonNode.Parse(File.ReadAllText(firstReport))),
                "Read-only checkpoint report disagrees with the published daily report");
            var savedWorld = store.Load(firstCheckpoint);
            string jsonCheckpoint = files.PathFor("report-checkpoint.json");
            var jsonStore = new JsonWorldStore();
            jsonStore.Save(jsonCheckpoint, savedWorld);
            Check(DemoSoakAudit.CreateCheckpointReport(jsonCheckpoint) == fromSqlite,
                "Report changed when reading the same world from JSON");
            var midDay = new SimulationEngine(savedWorld);
            midDay.AdvanceTo(secondsPerDay + 1);
            string partialCheckpoint = files.PathFor("partial-checkpoint.json");
            jsonStore.Save(partialCheckpoint, midDay.Snapshot());
            Reject(() => DemoSoakAudit.CreateCheckpointReport(partialCheckpoint),
                "Read-only checkpoint report accepted an unfinished day");
            var edited = JsonNode.Parse(File.ReadAllText(firstReport))!;
            var resource = edited["Resources"]![0]!;
            var source = resource["Sources"]!.AsObject().First();
            resource["Sources"]![source.Key] = source.Value!.GetValue<long>() + 1;
            resource["Available"] = resource["Available"]!.GetValue<long>() + 1;
            resource["Circulating"] = resource["Circulating"]!.GetValue<long>() + 1;
            string editedReport = files.PathFor("altered-report.json");
            File.WriteAllText(editedReport, edited.ToJsonString());
            Reject(() => DemoSoakAudit.CheckpointReport(firstCheckpoint, editedReport),
                "Checkpoint audit accepted a balanced report with altered resources");
            Reject(() => DemoSoakAudit.MilestoneSnapshot(firstCheckpoint, editedReport),
                "Combined milestone audit accepted a modified report");
            Reject(() => DemoSoakAudit.CheckpointReport(checkpoint, firstReport),
                "Checkpoint audit accepted a report from a different day");
            Check(store.Load(checkpoint).Time!.DiscreteEvents!.WorldTime == 2 * secondsPerDay,
                "The second checkpoint was lost when report publication failed");

            string thirdReport = Path.Combine(root, "day-000003.json");
            var correctDay = JsonNode.Parse(DemoSoakAudit.CreateCheckpointReport(checkpoint))!.AsObject();
            Directory.CreateDirectory(thirdReport);
            try
            {
                byte[] checkpointBefore = File.ReadAllBytes(checkpoint);
                var wrongContent = (JsonObject)correctDay.DeepClone();
                wrongContent["LivingResidents"] = correctDay["LivingResidents"]!.GetValue<int>() + 1;
                foreach (string wrongReport in new[]
                {
                    "{",
                    """{"Seed":73420,"Day":2,"WorldSeconds":172800}""",
                    """{"Seed":73419,"Day":1,"WorldSeconds":172800}""",
                    """{"Seed":73419,"Day":2,"WorldSeconds":86400}""",
                    wrongContent.ToJsonString(),
                    correctDay.ToJsonString().Insert(1, "\"Seed\":73419,")
                })
                {
                    File.WriteAllText(secondReport, wrongReport);
                    Reject(() => DemoSoak.Run(files.DirectoryPath, seed, 1), "Soak resumed with a mismatched report");
                    Check(File.ReadAllText(secondReport) == wrongReport &&
                        File.ReadAllBytes(checkpoint).SequenceEqual(checkpointBefore), "Resume rewrote rejected history");
                    string newEvidence = Directory.EnumerateFiles(root, "d11-replay-failure-*.json")
                        .Single(path => !preservedEvidence.Contains(path));
                    var evidence = JsonNode.Parse(File.ReadAllText(newEvidence))!;
                    Check(evidence["PublishedReport"]!.GetValue<string>() == Path.GetFileName(secondReport) &&
                        evidence["CheckpointDay"]!.GetValue<long>() == 2 && JsonNode.DeepEquals(evidence["ReplayedReport"], correctDay),
                        "The intentionally preserved replay evidence does not describe the blocked report");
                    preservedEvidence.Add(newEvidence);
                }
            }
            finally
            {
                Directory.Delete(thirdReport);
            }
            string validReport = correctDay.ToJsonString();
            File.WriteAllText(secondReport, validReport);
            BlockPublication(thirdReport);
            Check(store.Load(checkpoint).Time!.DiscreteEvents!.WorldTime == 3 * secondsPerDay &&
                File.ReadAllText(secondReport) == validReport, "A valid report did not permit resume without rewriting it");
        }
        finally
        {
            foreach (string file in Directory.EnumerateFiles(root)) File.Delete(file);
            Directory.Delete(root);
        }

        void BlockPublication(string destination)
        {
            Directory.CreateDirectory(destination);
            try
            {
                try
                {
                    DemoSoak.Run(files.DirectoryPath, seed, 1);
                    throw new InvalidOperationException("The publication obstacle did not stop the soak");
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

                Check(Directory.Exists(destination), "Soak modified the publication obstacle");
                Check(Directory.EnumerateFiles(root).All(file => preservedEvidence.Contains(file) ||
                    Path.GetFileName(file) is "d11.lock" or "d11-current.sqlite" or "day-000001.json" or "day-000002.json" or "first-checkpoint.sqlite"),
                    "Soak left a staged checkpoint or report");
            }
            finally
            {
                Directory.Delete(destination);
            }
        }
    }

    private static void VerifySoakWaitsForCheckpointReader()
    {
        using var files = new Files();
        string current = files.PathFor("d11-current.sqlite");
        string staged = files.PathFor("staged.sqlite");
        var store = new SqliteWorldStore();
        var world = Fresh();
        store.Save(current, world);
        byte[] previous = File.ReadAllBytes(current);
        var engine = new SimulationEngine(world);
        engine.AdvanceTo(600, true);
        var next = engine.Snapshot();
        store.Save(staged, next);

        using var waiting = new ManualResetEventSlim();
        Task publish;
        bool preservedWhileWaiting;
        using (var reader = new NativeSqlite(current, true))
        {
            reader.Exec("PRAGMA query_only=ON; BEGIN;");
            using var statement = reader.Prepare("SELECT id FROM snapshot;");
            Check(statement.Row(), "Expected an active SQLite reader");
            publish = Task.Run(() => SoakCheckpointPublication.Replace(staged, current, waiting.Set));
            preservedWhileWaiting = waiting.Wait(TimeSpan.FromSeconds(10)) &&
                File.Exists(staged) && previous.SequenceEqual(File.ReadAllBytes(current));
        }

        publish.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        Check(preservedWhileWaiting, "Publication did not keep both snapshots while waiting for the reader");
        Check(!File.Exists(staged) && WorldCodec.Digest(store.Load(current)) == WorldCodec.Digest(next),
            "Publication did not install the validated checkpoint after releasing the reader");
    }

    public static IEnumerable<(string Name,Action Body)> Cases=>new (string,Action)[]{
        ("S01 opt-in checkpoint repacking preserves the exact segmented payload and all live work", () =>
        {
            using var files = new Files();
            var world = SegmentedWorld();
            var store = new SqliteWorldStore();
            string original = files.PathFor("original.sqlite");
            string compact = files.PathFor("compact.sqlite");
            string plain = files.PathFor("plain.sqlite");
            store.Save(original, world);
            long originalBytes = new FileInfo(original).Length;
            var expected = SqliteWorldStore.VerifySegmentedPayload(original);
            Check(store.RepackSegmented(original, compact, compress: true) == expected &&
                SqliteWorldStore.VerifySegmentedPayload(compact) == expected &&
                new FileInfo(compact).Length < originalBytes, "The new container did not preserve and compact the source bytes");
            using (var db = new NativeSqlite(compact, true))
                Check(db.Scalar("PRAGMA user_version;") == "3" &&
                    db.Scalar("SELECT codec FROM snapshot_segments WHERE sequence=0;") == "1",
                    "The opt-in copy did not record its format and compression codec");
            Check(store.RepackSegmented(compact, plain, compress: false) == expected &&
                SqliteWorldStore.VerifySegmentedPayload(plain) == expected &&
                WorldCodec.Digest(store.Load(compact)) == WorldCodec.Digest(store.Load(plain)) &&
                WorldCodec.Digest(world) == WorldCodec.Digest(store.Load(compact)),
                "Repacked containers changed the restored active action or world history");

            var baseline = new SimulationEngine(store.Load(original));
            var restored = new SimulationEngine(store.Load(compact));
            baseline.AdvanceTo(3600, autonomous: true);
            restored.AdvanceTo(3600, autonomous: true);
            Check(WorldCodec.Digest(baseline.Snapshot()) == WorldCodec.Digest(restored.Snapshot()), "The active action diverged after resume");
            string interrupted = files.PathFor("interrupted.sqlite");
            var failing = new SqliteWorldStore(label =>
            {
                if (label == "AfterFirstSegment") throw new IOException("Injected interrupted copy");
            });
            try { failing.RepackSegmented(original, interrupted, compress: true); throw new Exception("Interrupted copy unexpectedly succeeded"); }
            catch (IOException) { }
            Check(!File.Exists(interrupted) && new FileInfo(original).Length == originalBytes &&
                SqliteWorldStore.VerifySegmentedPayload(original) == expected, "An interrupted repack damaged or replaced recoverable data");
            using (var db = new NativeSqlite(compact, false))
                db.Exec("UPDATE snapshot_segments SET data=zeroblob(length(data)) WHERE sequence=0;");
            Reject(() => store.Load(compact), "A damaged compressed segment was accepted");
            Reject(() => store.RepackSegmented(compact, interrupted, compress: false), "Damaged compressed data was republished");
            Check(!File.Exists(interrupted), "Repacking corrupted data exposed an incomplete file");
        }),
        ("S01 segmented SQLite preserves the JSON payload and resumes live work", () =>
        {
            using var files = new Files();
            var world = SegmentedWorld();
            const string diagnosticId = "repeated-diagnostic";
            const string phaseId = "repeated-phase";
            const string phase = "Running:Resources reserved";
            for (int i = 0; i < 2; i++)
            {
                world.Events.Add(new(world.NextSequence++, world.Clock.Tick, diagnosticId, "Decision", new string('界', 1_024)));
                world.Events.Add(new(world.NextSequence++, world.Clock.Tick, phaseId, "ActionPhaseChanged", new string(phase.ToCharArray())));
            }
            string path = files.PathFor("segmented.sqlite");
            var store = new SqliteWorldStore();
            store.Save(path, world);
            using (var db = new NativeSqlite(path, true))
            {
                Check(db.Scalar("PRAGMA user_version;") == "2", "The container did not split the payload");
                Check(db.Scalar("SELECT count(*) FROM snapshot_segments;") == "3", "Expected three ordered segments");
                Check(db.Scalar("SELECT max(length(data)) FROM snapshot_segments;") ==
                    SqliteSnapshotSegments.SegmentSize.ToString(), "Unexpected segment size");
                string json = files.PathFor("payload.json");
                new JsonWorldStore().Save(json, world);
                using var bytes = File.OpenRead(json);
                string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                Check(db.Scalar("SELECT payload_hash FROM snapshot;") == hash, "Container hash differs from JSON bytes");
                Check(SqliteWorldStore.VerifySegmentedPayload(path) == (bytes.Length, hash),
                    "The read-only payload audit did not verify the original JSON length and hash");
            }
            var loaded = store.Load(path);
            Check(WorldCodec.Digest(world) == WorldCodec.Digest(loaded), "Segmented snapshot did not round-trip");
            string packed = files.PathFor("soak-checkpoint.sqlite");
            store.SaveCompressedCheckpoint(packed, world);
            using (var db = new NativeSqlite(packed, true))
                Check(db.Scalar("PRAGMA user_version;") == "3" && db.Scalar("SELECT count(*) FROM snapshot_segments WHERE codec=1;") != "0",
                    "The opt-in checkpoint did not persist compressed segments");
            Check(SqliteWorldStore.VerifySegmentedPayload(packed) == SqliteWorldStore.VerifySegmentedPayload(path) &&
                new FileInfo(packed).Length < new FileInfo(path).Length &&
                WorldCodec.Digest(store.Load(packed)) == WorldCodec.Digest(loaded),
                "The compressed checkpoint changed the payload or saved world");
            var diagnostics = loaded.Events.Where(item => item.ActionId == diagnosticId).ToArray();
            Check(diagnostics.Length == 2 && ReferenceEquals(diagnostics[0].Detail, diagnostics[1].Detail) &&
                ReferenceEquals(diagnostics[0].ActionId, diagnostics[1].ActionId),
                "Adjacent diagnostic action IDs or detail were kept as separate strings after streaming load");
            var phases = loaded.Events.Where(item => item.ActionId == phaseId).ToArray();
            Check(phases.Length == 2 && ReferenceEquals(phases[0].Detail, phases[1].Detail) &&
                ReferenceEquals(phases[0].Kind, phases[1].Kind),
                "Repeated phase text was kept as separate strings after streaming load");
            var copied = WorldCodec.Clone(loaded);
            ActionExecutor.Emit(copied, "continuing-diagnostic", "Decision", new string('界', 1_024));
            Check(ReferenceEquals(copied.Events[^1].Detail, diagnostics[0].Detail) && loaded.Events.Count + 1 == copied.Events.Count,
                "A resumed diagnostic did not share text independently of the saved event list");
            ActionExecutor.Emit(copied, "continuing-phase", "ActionPhaseChanged", new string(phase.ToCharArray()));
            Check(ReferenceEquals(copied.Events[^1].Detail, phases[0].Detail) && loaded.Events.Count + 2 == copied.Events.Count,
                "A resumed phase did not share text independently of the saved event list");
            int entryIndex = loaded.Ledger.FindIndex(entry => entry.From == "$genesis" && entry.To == loaded.ControlledCharacterId);
            var entry = loaded.Ledger[entryIndex];
            var matchingEntries = loaded.Ledger.Where(other => other.Sequence != entry.Sequence &&
                other.From == entry.From && other.ResourceId == entry.ResourceId && other.Reason == entry.Reason).ToArray();
            Check(matchingEntries.Length > 0 && matchingEntries.All(other => ReferenceEquals(other.From, entry.From) &&
                ReferenceEquals(other.ResourceId, entry.ResourceId) && ReferenceEquals(other.Reason, entry.Reason)),
                "Repeated ledger accounts and labels were kept as separate strings after streaming load");
            var indexedWork = loaded.Time!.ActionRuntime!.Actions.Single(pair => pair.Key == "r4-batch");
            var work = indexedWork.Value;
            Check(ReferenceEquals(indexedWork.Key, work.Id),
                "A segmented load kept separate strings for the indexed action ID");
            var charge = loaded.Time.Charges.Single(item => item.ActionId == work.Id && item.ActorId == work.ActorId);
            Check(ReferenceEquals(charge.ActorId, work.ActorId) && ReferenceEquals(work.ActorId, work.WorkerId),
                "The same actor was stored as separate strings in a charge and its action after streaming load");
            long balance = Inventory.Balance(loaded, entry.To, entry.ResourceId);
            loaded.Ledger[entryIndex] = entry with { Quantity = entry.Quantity + 1 };
            Check(Inventory.Balance(loaded, entry.To, entry.ResourceId) == balance + 1,
                "Loaded snapshot kept a validation-only inventory index");
            loaded.Ledger[entryIndex] = entry;
            var original = new SimulationEngine(world);
            var resumed = new SimulationEngine(loaded);
            original.AdvanceTo(3600, true);
            resumed.AdvanceTo(3600, true);
            Check(WorldCodec.Digest(original.Snapshot()) == WorldCodec.Digest(resumed.Snapshot()) &&
                resumed.Snapshot().Time!.ActionRuntime!.Actions["r4-batch"].Phase == ActionPhase.Completed,
                "Segmented snapshot did not resume the work identically");
        }),
        ("S01 segmented SQLite rejects missing extra or corrupted chunks without changing the file", () =>
        {
            using var files = new Files();
            var store = new SqliteWorldStore();
            string original = files.PathFor("original.sqlite");
            store.Save(original, SegmentedWorld());
            foreach (string mutation in new[]
            {
                "DELETE FROM snapshot_segments WHERE sequence=1;",
                "INSERT INTO snapshot_segments VALUES(3,X'7B');",
                "UPDATE snapshot_segments SET data=X'00' WHERE sequence=0;",
                "UPDATE snapshot_segments SET data=CAST(substr(data,1,1)||X'20'||substr(data,3) AS BLOB) WHERE sequence=0;",
                "UPDATE snapshot SET payload_hash='bad';",
                "UPDATE snapshot SET payload_size=payload_size+1;"
            })
            {
                string path = files.PathFor(Guid.NewGuid() + ".sqlite");
                File.Copy(original, path);
                using (var db = new NativeSqlite(path, false)) db.Exec(mutation);
                byte[] before = File.ReadAllBytes(path);
                Reject(() => store.Load(path), "Damaged segmented snapshot was accepted");
                Reject(() => SqliteWorldStore.VerifySegmentedPayload(path), "Payload audit accepted damaged segments");
                Check(File.ReadAllBytes(path).SequenceEqual(before), "Loading changed a damaged segmented snapshot");
            }
        }),
        ("S01 segmented SQLite interruption leaves no partial save and retry preserves the old file", () =>
        {
            using var files = new Files();
            var world = SegmentedWorld();
            var store = new SqliteWorldStore();
            string old = files.PathFor("existing.sqlite");
            string target = files.PathFor("retry.sqlite");
            store.Save(old, Fresh());
            byte[] original = File.ReadAllBytes(old);
            foreach (string checkpoint in new[] { "AfterFirstSegment", "BeforeCommit", "AfterCommit" })
            {
                var interrupted = new SqliteWorldStore(stage =>
                {
                    if (stage == checkpoint) throw new IOException(checkpoint);
                });
                try
                {
                    interrupted.Save(target, world);
                    throw new InvalidOperationException("Interruption was not injected");
                }
                catch (IOException error) when (error.Message == checkpoint) { }
                Check(Directory.GetFiles(files.DirectoryPath).SequenceEqual(new[] { old }),
                    "Failed publication left writable staging files");
            }
            store.Save(target, world);
            Check(WorldCodec.Digest(store.Load(target)) == WorldCodec.Digest(world), "Retry did not publish the complete snapshot");
            Check(File.ReadAllBytes(old).SequenceEqual(original), "Retry changed the legacy snapshot");
        }),
        ("D11 soak cleans blocked publications and recovers the committed daily report", VerifySoakPublicationRecovery),
        ("D11 soak waits for an active SQLite reader before replacing the current checkpoint", VerifySoakWaitsForCheckpointReader),
        ("D11 SQLite validates ledger debits by sequence regardless of stored row order", () =>
        {
            using var files = new Files();
            var world = Fresh();
            string recipient = world.Characters.First(actor => actor.Id != "player").Id;
            const string resource = "ledger-order-probe";
            var issue = new LedgerEntry(world.NextSequence++, 0, "order-issue", "$genesis", "player", resource, 1, "Genesis");
            var debit = new LedgerEntry(world.NextSequence++, 0, "order-debit", "player", recipient, resource, 1, "Transfer");
            world.Ledger.Add(debit);
            world.Ledger.Add(issue);

            var store = new SqliteWorldStore();
            string path = files.PathFor("ledger-order.sqlite");
            store.Save(path, world);
            var loaded = store.Load(path);
            Check(loaded.Ledger.TakeLast(2).SequenceEqual(new[] { debit, issue }), "SQLite reordered the stored ledger");

            world.Ledger[^2] = debit with { Sequence = issue.Sequence };
            world.Ledger[^1] = issue with { Sequence = debit.Sequence };
            Reject(() => store.Save(path, world), "Saving accepted a debit before its funding");

            world.Ledger[^2] = debit with { ActionId = null! };
            world.Ledger[^1] = issue;
            Reject(() => store.Save(path, world), "Saving accepted a missing ledger action ID");
            Check(store.Load(path).Ledger.TakeLast(2).SequenceEqual(new[] { debit, issue }), "Failed validation replaced the SQLite snapshot");
        }),
        ("D11 dense and sparse sequence validation reject cross-table reuse and the next unused number", () =>
        {
            foreach (bool sparse in new[] { false, true })
            {
                var world = Fresh();
                if (sparse) world.NextSequence = (long)int.MaxValue + 10;
                var probe = new WorldEvent(world.NextSequence++, world.Clock.Tick, "sequence-probe", "Probe", "");
                world.Events.Add(probe);
                WorldIntegrity.Validate(world);
                world.Events[^1] = probe with { Sequence = world.Ledger[0].Sequence };
                Reject(() => WorldIntegrity.Validate(world), "A ledger sequence was reused in the event table");
                world.Events[^1] = probe with { Sequence = world.NextSequence };
                Reject(() => WorldIntegrity.Validate(world), "The next unused sequence was accepted as issued");
            }
        }),
        ("SQLite payload hash matches UTF8 for large text and invalid or split surrogate pairs",()=>{
            foreach (var suffix in new[]{"", "界", "🌿", "\uD800", "\uDC00", "\uD800界"})
            foreach (int length in new[]{0, 1023, 8190, 8191, 8192, 16383})
            {
                var text = new string('a',length) + suffix;
                var expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
                Check(ContentProfile.Hash(text) == expected, $"UTF8 hash mismatch at {length} with suffix length {suffix.Length}");
            }
        }),
        ("JSON and SQLite writers preserve the previous UTF8 payload and wire version", () =>
        {
            using var files = new Files();
            foreach (var (world, version) in new[] { (DemoWorld.Create(), WorldState.CurrentSchemaVersion), (Fresh(), SaveMigration.ContentSaveVersion) })
            {
                int actor = world.Characters.FindIndex(character => character.Id == world.ControlledCharacterId);
                world.Characters[actor] = world.Characters[actor] with { Name = "行者🌿 \"名\"" };
                var expected = System.Text.Json.JsonSerializer.SerializeToNode(world)!.AsObject();
                expected["SchemaVersion"] = version;
                string payload = expected.ToJsonString();
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(payload);

                string jsonPath = files.PathFor($"wire-{version}.json");
                new JsonWorldStore().Save(jsonPath, world);
                Check(File.ReadAllBytes(jsonPath).SequenceEqual(bytes), "JSON wire bytes changed");
                if (world.Time?.Content is not null)
                {
                    string sqlitePath = files.PathFor($"wire-{version}.sqlite");
                    new SqliteWorldStore().Save(sqlitePath, world);
                    using var db = new NativeSqlite(sqlitePath, true);
                    Check(db.Scalar("SELECT typeof(payload) FROM snapshot;") == "text", "SQLite payload is no longer text");
                    Check(db.Scalar("SELECT payload FROM snapshot;") == payload, "SQLite payload changed");
                    Check(db.Scalar("SELECT payload_hash FROM snapshot;") == ContentProfile.Hash(payload), "SQLite payload hash changed");
                }
                Check(world.SchemaVersion == WorldState.CurrentSchemaVersion, "Saving changed live schema");
            }
        }),
        ("R4 native SQLite provider writes a real Unicode database without packages",()=>{
            using var files=new Files();string path=files.PathFor("存檔's.sqlite");var w=Fresh();int index=w.Characters.FindIndex(a=>a.Id=="player");w.Characters[index]=w.Characters[index] with {Name="行者'); DROP TABLE snapshot;--"};
            var store=new SqliteWorldStore();store.Save(path,w);
            Check(System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path),0,16)=="SQLite format 3\0","Not SQLite");
            Check(WorldCodec.Digest(w)==WorldCodec.Digest(store.Load(path)),"Snapshot mismatch");
            Console.WriteLine("R4_SQLITE_PROVIDER "+SqliteWorldStore.ProviderVersion);
        }),
        ("R4 SQLite saves a long destination without extending its staging journal name", () =>
        {
            if (!OperatingSystem.IsWindows()) return;

            using var files = new Files();
            const string extension = ".sqlite";
            int fileNameLength = 224 - files.DirectoryPath.Length - 1;
            Check(fileNameLength > extension.Length, "Test temporary directory is too long for the SQLite fixture");
            string path = files.PathFor(new string('w', fileNameLength - extension.Length) + extension);
            var world = Fresh();
            var store = new SqliteWorldStore();
            store.Save(path, world);
            Check(WorldCodec.Digest(store.Load(path)) == WorldCodec.Digest(world), "Long-path snapshot changed");
            Check(Directory.GetFiles(files.DirectoryPath).SequenceEqual(new[] { path }), "SQLite left staging files");
        }),
        ("R4 live batch pending decisions RNG and event versions resume identically",()=>{
            using var files=new Files();var e=new SimulationEngine(Fresh());e.Submit(Train());e.AdvanceTo(600,true);
            e.ScheduleWorldSignal(1020,"retained","exact seconds");e.ScheduleWorldSignal(1100,"cancelled","must not run");e.CancelWorldSignal("cancelled");
            var before=e.Snapshot();string path=files.PathFor("live.sqlite");new SqliteWorldStore().Save(path,before);var copy=new SqliteWorldStore().Load(path);
            Check(before.Time!.EventDecisions!.Traces.Values.Any(trace => trace.LocalKnowledge.Length > 0), "Fixture did not capture R3 knowledge provenance");
            Check(WorldCodec.Digest(before)==WorldCodec.Digest(copy),"Queue/AI/RNG/checkpoint lost");
            var restored=new SimulationEngine(copy);e.AdvanceTo(3600,true);restored.AdvanceTo(3600,true);
            Check(WorldCodec.Digest(e.Snapshot())==WorldCodec.Digest(restored.Snapshot()),"Continued results differ");
            Check(restored.Snapshot().Time!.ActionRuntime!.Actions["r4-batch"].Phase==ActionPhase.Completed,"Batch not completed");
        }),
        ("R4 paid service escrow survives SQLite and settles once",()=>{
            using var files=new Files();var w=Fresh();var doctor=w.Characters.Single(a=>a.TestProfession==TestProfession.Physician);
            w.Characters=w.Characters.Select(a=>a.Id=="player"?a with {Health=50,DemoLocationId=doctor.DemoLocationId,HexPosition=doctor.HexPosition,RegionId=doctor.RegionId}:a).ToList();
            w.Ledger.Add(new(w.NextSequence++,0,"r4-fixture","$genesis","player","herb",30,"Genesis"));
            var intent=new ActionIntent("r4-service","player",doctor.Id,"medical",1,0,DecisionSource.Player,ActionKind.RequestLifeService,LimitPrice:PaidLifeServices.Quote(w,"medical",ServiceMaterialSource.Client),ServiceMaterials:ServiceMaterialSource.Client);
            var e=new SimulationEngine(w);e.Submit(intent);e.AdvanceTo(0);var before=e.Snapshot();
            Check(before.Time!.ActionRuntime!.Reservations.Values.Any(r=>r.Remaining>0),"No real escrow");
            string path=files.PathFor("escrow.sqlite");new SqliteWorldStore().Save(path,before);var restored=new SimulationEngine(new SqliteWorldStore().Load(path));
            e.AdvanceTo(1200);restored.AdvanceTo(1200);Check(WorldCodec.Digest(e.Snapshot())==WorldCodec.Digest(restored.Snapshot()),"Service differs");
            restored.AdvanceTo(1800);Check(restored.Snapshot().PaidServiceReceipts.Count==1&&restored.Snapshot().Time!.ActionRuntime!.Reservations.Values.All(r=>r.Remaining==0),"Repeated payment or leaked escrow");
        }),
        ("R4 transaction and publication failures preserve previous save and leave no partial file",()=>{
            using var files=new Files();string old=files.PathFor("existing.sqlite");var w=Fresh();new SqliteWorldStore().Save(old,w);byte[] original=File.ReadAllBytes(old);
            foreach(string stage in new[]{"BeforeCommit","AfterCommit"}){
                string target=files.PathFor(stage+".sqlite");
                try{new SqliteWorldStore(at=>{if(at==stage)throw new IOException("Injected disk/write interruption");}).Save(target,w);throw new Exception("Fault not injected");}catch(IOException){}
                Check(!File.Exists(target)&&!Directory.GetFiles(files.DirectoryPath,"*.tmp*").Any()&&File.ReadAllBytes(old).SequenceEqual(original),"Partial publication or previous save changed");
            }
            try{new SqliteWorldStore().Save(old,w);throw new Exception("Overwrote existing");}catch(IOException){}
            Check(File.ReadAllBytes(old).SequenceEqual(original)&&Directory.GetFiles(files.DirectoryPath).Length==1,"Overwrite changed file or leaked temporary");
        }),
        ("R4 schema content and payload corruption are rejected with read-only load",()=>{
            using var files=new Files();var store=new SqliteWorldStore();
            foreach(string mutation in new[]{"PRAGMA user_version=99;","UPDATE snapshot SET content_version='unknown';","UPDATE snapshot SET payload='{}';","UPDATE snapshot SET content_hash='bad';"}){
                string path=files.PathFor(Guid.NewGuid()+".sqlite");store.Save(path,Fresh());using(var db=new NativeSqlite(path,false))db.Exec(mutation);
                byte[] before=File.ReadAllBytes(path);Reject(()=>store.Load(path),"Corrupt save accepted");Check(File.ReadAllBytes(path).SequenceEqual(before),"Load rewrote corrupt file");
            }
            string missing=files.PathFor("missing.sqlite");Reject(()=>store.Load(missing),"Missing save opened");Check(!File.Exists(missing),"Read created missing database");
            string broken=files.PathFor("broken.sqlite");File.WriteAllText(broken,"not a database");Reject(()=>store.Load(broken),"Non-SQLite accepted");
        }),
        ("SQLite direct UTF8 reads retain historical text decoding and leave the source untouched", () =>
        {
            using var files = new Files();
            var world = Fresh();
            int actor = world.Characters.FindIndex(character => character.Id == world.ControlledCharacterId);
            const string marker = "RAW_UTF8_PROBE";
            world.Characters[actor] = world.Characters[actor] with { Name = marker };
            var store = new SqliteWorldStore();
            string path = files.PathFor("legacy-text.sqlite");
            store.Save(path, world);

            string payload;
            using (var db = new NativeSqlite(path, false))
            {
                payload = db.Scalar("SELECT payload FROM snapshot;");
                db.Exec("UPDATE snapshot SET payload = CAST(payload || X'007B' AS TEXT);");
            }
            byte[] withNull = File.ReadAllBytes(path);
            Check(WorldCodec.Digest(store.Load(path)) == WorldCodec.Digest(world), "Historical NUL termination changed");
            Check(File.ReadAllBytes(path).SequenceEqual(withNull), "Loading rewrote the NUL fixture");

            int start = payload.IndexOf(marker, StringComparison.Ordinal);
            Check(start >= 0, "Fixture actor name is missing");
            string prefix = payload[..start], suffix = payload[(start + marker.Length)..];
            using (var db = new NativeSqlite(path, false))
            using (var update = db.Prepare("UPDATE snapshot SET payload = CAST(?1 || X'FF' || ?2 AS TEXT), payload_hash = ?3;"))
            {
                update.Bind(1, prefix);
                update.Bind(2, suffix);
                update.Bind(3, ContentProfile.Hash(prefix + "\uFFFD" + suffix));
                Check(!update.Row(), "Unexpected SQLite update result");
            }
            byte[] malformed = File.ReadAllBytes(path);
            var loaded = store.Load(path);
            Check(loaded.Characters.Single(character => character.Id == loaded.ControlledCharacterId).Name == "\uFFFD",
                "Historical invalid UTF8 replacement changed");
            Check(File.ReadAllBytes(path).SequenceEqual(malformed), "Loading rewrote the malformed UTF8 fixture");
        }),
        ("R4 concurrent publication preserves the first complete snapshot", () =>
        {
            using var files = new Files();
            string path = files.PathFor("contended.sqlite");
            var earlierWriter = Fresh();
            var published = WorldCodec.Clone(earlierWriter);
            int index = published.Characters.FindIndex(actor => actor.Id == published.ControlledCharacterId);
            published.Characters[index] = published.Characters[index] with { Name = "率先發佈" };
            var store = new SqliteWorldStore();
            bool competingSavePublished = false;
            try
            {
                new SqliteWorldStore(stage =>
                {
                    if (stage != "AfterCommit") return;
                    store.Save(path, published);
                    competingSavePublished = true;
                }).Save(path, earlierWriter);
                throw new Exception("Second publication replaced the first save");
            }
            catch (IOException) when (competingSavePublished) { }
            Check(WorldCodec.Digest(store.Load(path)) == WorldCodec.Digest(published), "First publication changed");
            Check(Directory.GetFiles(files.DirectoryPath).SequenceEqual(new[] { path }), "Writer left private staging files");
        }),
        ("R4 unknown content in internally consistent database is rejected",()=>{
            using var files=new Files();string path=files.PathFor("future.sqlite");new SqliteWorldStore().Save(path,Fresh());using(var db=new NativeSqlite(path,false)){
                var node=JsonNode.Parse(db.Scalar("SELECT payload FROM snapshot;"))!;node["Time"]!["Content"]!["ContentVersion"]="future";string payload=node.ToJsonString();
                using var statement=db.Prepare("UPDATE snapshot SET payload=?1,payload_hash=?2,content_version='future';");statement.Bind(1,payload);statement.Bind(2,ContentProfile.Hash(payload));statement.Row();
            }
            Reject(()=>new SqliteWorldStore().Load(path),"Unknown content accepted");
        }),
        ("R4 JSON compatibility and wire guard retain config snapshot instead of live values",()=>{
            using var files=new Files();var w=Fresh();w.Rules=w.Rules with {HerbPrice=9};string path=files.PathFor("r4.json");new JsonWorldStore().Save(path,w);
            var root=JsonNode.Parse(File.ReadAllText(path))!;Check(root["SchemaVersion"]!.GetValue<int>()==7,"Missing format guard");
            var copy=WorldStores.ForPath(path).Load(path);Check(copy.Rules.HerbPrice==9&&copy.Time!.Content!.FileHashes.Count>1,"Snapshot replaced from config");
            root["SchemaVersion"]=6;File.WriteAllText(path,root.ToJsonString());Reject(()=>new JsonWorldStore().Load(path),"Old format silently dropped content");
            var legacy=TestScenarioCatalog.Create("methods");string old=files.PathFor("old.json");new JsonWorldStore().Save(old,legacy);Check(WorldCodec.Digest(legacy)==WorldCodec.Digest(WorldStores.ForPath(old).Load(old)),"Legacy JSON changed");
        }),
        ("R4 new game retains content mode without copying live runtime state",()=>{
            var e=new SimulationEngine(Fresh());e.Submit(Train());e.AdvanceTo(600);var w=NewGameFactory.CreateLike(e.Snapshot(),"重建角色");
            Check(w.Time!.Content?.ContentVersion==ContentProfile.SupportedVersion&&w.Clock.Tick==0&&w.Time.ActionRuntime!.Actions.Count==0,"Fresh R4 mode or reset wrong");WorldIntegrity.Validate(w);
        })
    };
}
