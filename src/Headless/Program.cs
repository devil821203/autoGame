using Cultivation.AI;
using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;
using Cultivation.Headless;

try
{
    if (args is ["--demo-experience-curves"])
    {
        var config=GameConfiguration.Find();
        var training=MortalCultivationConfiguration.Read(config).Training;
        int count=checked((int)training.LevelsPerLayer);
        Console.WriteLine("candidate,layer,level,experience");
        foreach(var curve in config.Read<DemoExperienceCurve[]>(DemoExperienceCurve.ConfigurationPath))
        {
            int index=0;
            foreach(var value in curve.Thresholds(count).Take(3*count))
            {
                Console.WriteLine($"{curve.Name},{index/count+1},{index%count+1},{value}");
                index++;
            }
        }
        return 0;
    }
    if (args is ["--demo-route-benchmark", var routeSeed])
    {
        DemoRouteBenchmark.Run(ulong.Parse(routeSeed));
        return 0;
    }
    if (args is ["--demo-snapshot-benchmark" or "--demo-validation-benchmark", var snapshotPath])
    {
        DemoSnapshotBenchmark.Run(snapshotPath,validateOnly:args[0]=="--demo-validation-benchmark");
        return 0;
    }
    if (args is ["--demo-storage-benchmark", var storageSnapshot, var storageScratch])
    {
        DemoSnapshotBenchmark.Storage(storageSnapshot, storageScratch);
        return 0;
    }
    if (args is ["--demo-storage-footprint", var footprintSnapshot])
    {
        DemoSnapshotFootprint.Run(footprintSnapshot);
        return 0;
    }
    if (args is ["--demo-action-history", var historySnapshot, var historyActionId])
    {
        Console.WriteLine(DemoActionHistory.Inspect(historySnapshot, historyActionId));
        return 0;
    }
    if (args is ["--demo-repack-checkpoint", var repackSource, var repackDestination, "compressed" or "plain"])
    {
        var (payloadBytes, sha256) = new SqliteWorldStore().RepackSegmented(repackSource, repackDestination, args[3] == "compressed");
        Console.WriteLine($"D11_REPACK_PASS bytes={payloadBytes} sha256={sha256}");
        return 0;
    }
    if (args is ["--demo-danger-benchmark", var dangerSnapshot])
    {
        DemoSnapshotBenchmark.Danger(dangerSnapshot);
        return 0;
    }
    if (args is ["--demo-ecology-audit", var ecologySnapshot])
    {
        DemoSoakAudit.EcologySnapshot(ecologySnapshot);
        return 0;
    }
    if (args is ["--demo-market-audit", var marketSnapshot])
    {
        DemoSoakAudit.MarketSnapshot(marketSnapshot);
        return 0;
    }
    if (args is ["--demo-checkpoint-replay", var replaySnapshot, var replayDays])
    {
        Console.WriteLine(DemoCheckpointReplay.Inspect(replaySnapshot, int.Parse(replayDays)));
        return 0;
    }
    if (args is ["--demo-checkpoint-report", var reportSnapshot])
    {
        Console.WriteLine(DemoSoakAudit.CreateCheckpointReport(reportSnapshot));
        return 0;
    }
    if (args is ["--demo-checkpoint-audit", var checkpointPath, var reportPath])
    {
        DemoSoakAudit.CheckpointReport(checkpointPath, reportPath);
        return 0;
    }
    if (args is ["--demo-milestone-audit", var milestoneSnapshot, var milestoneReport])
    {
        Console.WriteLine(DemoSoakAudit.MilestoneSnapshot(milestoneSnapshot, milestoneReport));
        return 0;
    }
    if (args is ["--demo-resume-audit", var resumeRoot, var resumeSeed])
    {
        ulong requestedSeed = ulong.Parse(resumeSeed);
        var (day, seconds) = DemoSoakAudit.VerifyResumeCheckpoint(resumeRoot, requestedSeed);
        Console.WriteLine($"D11_RESUME_AUDIT_PASS seed={requestedSeed} day={day} world_seconds={seconds}");
        return 0;
    }
    if (args is ["--demo-segmented-payload-audit", var segmentedSnapshot])
    {
        var payload = SqliteWorldStore.VerifySegmentedPayload(segmentedSnapshot);
        Console.WriteLine($"D11_SEGMENTED_PAYLOAD_AUDIT_PASS bytes={payload.PayloadBytes} sha256={payload.Sha256}");
        return 0;
    }
    if (args is ["--demo-archive-snapshot", var archiveSource, var archiveDestination])
    {
        Console.WriteLine($"D11_ARCHIVE_PASS sha256={SoakSnapshotArchive.Create(archiveSource, archiveDestination)}");
        return 0;
    }
    if (args is ["--demo-restore-snapshot", var restoreSource, var restoreDestination])
    {
        Console.WriteLine($"D11_RESTORE_PASS sha256={SoakSnapshotArchive.Restore(restoreSource, restoreDestination)}");
        return 0;
    }
    if (args is ["--demo-soak-audit" or "--demo-soak-audit-legacy", var auditDirectory, var auditSeed, var auditDays])
    {
        DemoSoakAudit.Run(auditDirectory, ulong.Parse(auditSeed), int.Parse(auditDays), allowLegacyReports: args[0] == "--demo-soak-audit-legacy");
        return 0;
    }
    if (args is ["--demo-soak-periods", var periodDirectory, var periodSeed, var coveredDays, var calendarYearDays])
    {
        DemoSoakAudit.PeriodReports(periodDirectory, ulong.Parse(periodSeed), int.Parse(coveredDays), int.Parse(calendarYearDays));
        return 0;
    }
    if (args.Length >= 4 && (args[0] is "--demo-soak-level" or "--demo-soak-resume-identity"))
    {
        var flags = args[4..];
        int? cadenceOverride = flags is ["--checkpoint-days", var explicitCadence, ..] ? int.Parse(explicitCadence) : null;
        if (cadenceOverride.HasValue) flags = flags[2..];
        TimeSpan? wallBudget = null;
        long? outputBudget = null;
        int? retainedCheckpoints = null;
        while (flags is ["--wall-budget-seconds" or "--output-budget-mib" or "--retain-checkpoints", var budgetValue, ..])
        {
            long value = long.Parse(budgetValue);
            if (value <= 0) throw new ArgumentOutOfRangeException(nameof(budgetValue));
            if (flags[0] == "--wall-budget-seconds" && wallBudget is null) wallBudget = TimeSpan.FromSeconds(value);
            else if (flags[0] == "--output-budget-mib" && outputBudget is null) outputBudget = checked(value * 1024 * 1024);
            else if (flags[0] == "--retain-checkpoints" && retainedCheckpoints is null) retainedCheckpoints = checked((int)value);
            else throw new ArgumentException($"Duplicate soak run option: {flags[0]}");
            flags = flags[2..];
        }
        var budget = wallBudget is not null || outputBudget is not null ? new DemoSoakBudget(wallBudget, outputBudget) : null;
        bool compressCheckpoints = flags.LastOrDefault() == "--compress-checkpoints";
        if (compressCheckpoints) flags = flags[..^1];
        bool compactDecisions = flags.LastOrDefault() == "--compact-decisions";
        if (compactDecisions) flags = flags[..^1];
        bool diagnostics = flags is ["--diagnostics"] or ["--stop-after-day", _, "--diagnostics"];
        int? limit = flags switch
        {
            [] or ["--diagnostics"] => null,
            ["--stop-after-day", var day] => int.Parse(day),
            ["--stop-after-day", var day, "--diagnostics"] => int.Parse(day),
            _ => throw new ArgumentException("Expected [--checkpoint-days <1-120>] [--retain-checkpoints <1-3>] [--wall-budget-seconds <seconds>] [--output-budget-mib <MiB>] [--stop-after-day <day>] [--diagnostics] [--compact-decisions] [--compress-checkpoints].")
        };
        if (args[0] == "--demo-soak-resume-identity")
        {
            if (limit is not null || diagnostics || budget is not null || retainedCheckpoints is not null)
                throw new ArgumentException("Identity audit accepts only the original level, cadence and storage flags.");
            ulong identitySeed = ulong.Parse(args[2]);
            string root = Path.Combine(Path.GetFullPath(args[1]), $"seed-{identitySeed}");
            string checkpoint = Path.Combine(root, "d11-current.sqlite");
            if (!File.Exists(checkpoint)) throw new FileNotFoundException("The active soak checkpoint is missing.", checkpoint);
            var level = DemoSoakLevel.ForRun(args[3], cadenceOverride, compressCheckpoints);
            level.VerifyManifest(root, identitySeed, GameConfiguration.Find(), hasCheckpoint: true,
                compactDecisions: compactDecisions, existingOnly: true);
            Console.WriteLine($"D11_RESUME_IDENTITY_PASS seed={identitySeed} level={level.Name}");
            return 0;
        }
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler stopAtCheckpoint = (_, signal) =>
        {
            signal.Cancel = true;
            stop.Cancel();
        };
        Console.CancelKeyPress += stopAtCheckpoint;
        try
        {
            DemoSoak.RunLevel(args[1], ulong.Parse(args[2]), args[3], limit, diagnostics, compactDecisions, cadenceOverride,
                stop.Token, compressCheckpoints, budget, retainedCheckpoints ?? 1);
        }
        finally { Console.CancelKeyPress -= stopAtCheckpoint; }
        return 0;
    }
    if (args.Length == 4 && args[0] == "--demo-soak")
    {
        DemoSoak.Run(args[1], ulong.Parse(args[2]), int.Parse(args[3]));
        return 0;
    }
    if (args is ["--demo-soak", var soakOutput, var soakSeed, var soakYears, "--checkpoint-days", var checkpointDays])
    {
        DemoSoak.Run(soakOutput, ulong.Parse(soakSeed), int.Parse(soakYears), int.Parse(checkpointDays));
        return 0;
    }
    if (args is ["--demo-soak", var boundedOutput, var boundedSeed, var boundedYears, "--stop-after-day", var stopDay])
    {
        DemoSoak.Run(boundedOutput, ulong.Parse(boundedSeed), int.Parse(boundedYears), stopAfterDay: int.Parse(stopDay));
        return 0;
    }
    if (args is ["--demo-soak", var sparseOutput, var sparseSeed, var sparseYears, "--checkpoint-days", var cadence,
        "--stop-after-day", var sparseStopDay])
    {
        DemoSoak.Run(sparseOutput, ulong.Parse(sparseSeed), int.Parse(sparseYears), int.Parse(cadence), int.Parse(sparseStopDay));
        return 0;
    }
    if (args.Length == 3 && args[0] == "--w9-render-fixture")
    {
        var configuration = GameConfiguration.Find();
        var rules = configuration.Read<DiscreteBenchmarkRules>("testing/r7-benchmark.json");
        int count = int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture);
        var renderCounts = configuration.Read<Dictionary<string, int[]>>("testing/w9-acceptance.json")["RenderNpcCounts"];
        if (!renderCounts.Contains(count) || File.Exists(args[2]))
            throw new ArgumentException("Choose a configured NPC tier and a new fixture path.");
        var world = DiscretePerformanceBenchmark.Create(count, rules, configuration);
        var map = world.HexMap!;
        var crossing = map.Regional!.Routes.First(route => route.Open);
        map.Ecology = new HexEcology([new("west", "wolf", crossing.From, 4, 8),
            new("east", "wolf", crossing.To, 1, 8)], []).Snapshot();
        var fixtureEngine = new SimulationEngine(world);
        fixtureEngine.ScheduleEcologyMigration("w9-render", DiscreteTime.SecondsPerStep(world), "west", "east", 2);
        new SqliteWorldStore().Save(args[2], fixtureEngine.Snapshot());
        return 0;
    }
    if (args.Length == 1 && args[0] == "--w9-new-world-audit")
    {
        foreach (var (entry, world) in new[]
        {
            ("default", TestScenarioCatalog.CreateDefault()),
            ("regional", RegionalWorldScenario.Create()),
            ("life-event", LifeEventScenario.Create())
        })
        {
            WorldIntegrity.Validate(world);
            Console.WriteLine("W9_NEW_WORLD " + System.Text.Json.JsonSerializer.Serialize(new
            {
                Entry = entry, Seed = world.HexMap?.Regional?.Seed,
                Monsters = world.Characters.Count(actor => actor.MonsterKind != MonsterKind.None),
                Bindings = world.HexMap?.EcologyCombatants?.Count ?? 0
            }));
        }
        return 0;
    }
    if (args.Length is >= 2 and <= 4 && args[0] == "--r7-benchmark")
    {
        DiscretePerformanceBenchmark.Run(args[1], args.Length >= 3 ? int.Parse(args[2]) : null,
            args.Length == 4 ? double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) : null);
        return 0;
    }
    if (args.Length is 2 or 3 && args[0] == "--r7-soak")
    {
        DiscretePerformanceBenchmark.Run(args[1], wallSeconds: args.Length == 3
            ? double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture)
            : null, soakOnly: true);
        return 0;
    }
    if (args.Length is 3 or 4 && args[0] == "--r7-resume")
    {
        DiscretePerformanceBenchmark.Run(args[1], wallSeconds: args.Length == 4
            ? double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture)
            : null, checkpoint: args[2]);
        return 0;
    }
    if (args.Length == 3 && args[0] == "--settlement-organization-report")
    { SettlementGrowthReport.Run(int.Parse(args[1]), args[2], residentOrganization:true); return 0; }
    if (args.Length == 3 && args[0] == "--settlement-growth-report")
    { SettlementGrowthReport.Run(int.Parse(args[1]), args[2]); return 0; }
    if (args.Length >= 3 && args[0] == "--specialist-years-resume")
    { SpecialistLongRunReport.Run(args[1], resumePath: args[2]); return 0; }
    if (args.Length >= 2 && args[0] == "--specialist-years")
    { SpecialistLongRunReport.Run(args[1], args.Length > 2 ? long.Parse(args[2]) : null); return 0; }
    if (args.Length >= 2 && args[0] == "--fighter-economy-report")
    { FighterEconomyReport.Run(int.Parse(args[1]), args.Length > 2 ? ulong.Parse(args[2]) : 12345, args.Length > 3 ? args[3] : "growth"); return 0; }
    if (args.Length >= 3 && args[0] == "--soak")
    { LongRunProbe.Run(int.Parse(args[1]), ulong.Parse(args[2]), args.Length > 3 ? args[3] : null); return 0; }
    if (args.Length >= 3 && args[0] == "--benchmark")
    { PerformanceBenchmark.Run(int.Parse(args[1]), int.Parse(args[2]), args.Length > 3 ? args[3] : null); return 0; }
    if (args.Length >= 2 && args[0] == "--economy-report")
    { EconomyReport.Run(int.Parse(args[1]), args.Length > 2 ? ulong.Parse(args[2]) : 12345, args.Length > 3 && args[3] == "hex"); return 0; }
    ulong seed = 12345;
    int ticks = 10;
    string? load = null, save = null;
    bool autonomous = false;
    bool missions = false;
    bool advancement = false;
    bool combat = false;
    bool social = false;
    for (int i = 0; i < args.Length; i++)
    {
        if (i + 1 >= args.Length) throw new ArgumentException("Each option needs a value.");
        switch (args[i])
        {
            case "--seed": seed = ulong.Parse(args[++i]); break;
            case "--ticks": ticks = int.Parse(args[++i]); break;
            case "--load": load = args[++i]; break;
            case "--save": save = args[++i]; break;
            case "--mode":
                string mode = args[++i];
                if (mode is not ("autonomous" or "missions" or "growth" or "combat" or "social" or "demo")) throw new ArgumentException("Unknown mode: " + mode);
                autonomous = mode != "demo"; missions = mode == "missions"; social = mode == "social"; combat = mode is "combat" or "social"; advancement = mode is "growth" or "combat" or "social"; break;
            default: throw new ArgumentException("Unknown option: " + args[i]);
        }
    }
    if (ticks < 0) throw new ArgumentOutOfRangeException(nameof(ticks));
    IWorldStore StoreFor(string path) => Path.GetExtension(path).ToLowerInvariant() is ".sqlite" or ".db"
        ? WorldStores.ForPath(path) : new JsonWorldStore();
    var engine = new SimulationEngine(load is null ? MedicineOnlyProfile.ApplyFresh(social ? SocialScenario.Create(seed) : combat ? CombatScenario.Create(seed) : advancement ? AdvancementScenario.Create(seed) : missions ? MissionScenario.Create(seed) : autonomous ? AutonomousWorld.Create(seed) : DemoWorld.Create(seed)) : StoreFor(load).Load(load));
    if (load is null && social) engine.Submit(new("social-demo", "player", "npc:04", "social", 1, 0, DecisionSource.Player, ActionKind.InviteRecruit));
    if (load is null && missions) engine.Submit(MissionScenario.Publish(engine.Snapshot()));
    if (load is null && !autonomous)
    {
        engine.Submit(new("player-demo", "player", "sect", "spirit-stone", 10, 2, DecisionSource.Player));
        var snapshot = engine.Snapshot();
        var intent = new TransferProbe("sect").Decide(new("npc", snapshot.Clock.Tick,
            Inventory.Balance(snapshot, "npc", "spirit-stone")));
        if (intent is not null) engine.Submit(intent);
    }
    for (int i = 0; i < ticks; i++)
        if (autonomous) AutonomousRunner.Step(engine); else engine.Step();
    var final = engine.Snapshot();
    if (save is not null) StoreFor(save).Save(save, final);
    Console.WriteLine($"Tick={final.Clock.Tick} Scheduled={final.Scheduled.Count} Ledger={final.Ledger.Count}");
    Console.WriteLine($"SHA256={WorldCodec.Digest(final)}");
    if (autonomous)
        Console.WriteLine($"NPC={final.Characters.Count - 1} Trades={final.Events.Count(e => e.Kind == "Trade")} Brewed={final.Events.Count(e => e.Kind == "BrewSucceeded")} Failed={final.Events.Count(e => e.Kind == "BrewFailed")} Growth={final.Characters.Sum(c => c.Cultivation)}");
    foreach (var mission in final.Missions)
        Console.WriteLine($"Mission={mission.Id} Status={mission.Status} Delivered={mission.Delivered}/{mission.Required} Paid={mission.Delivered * mission.UnitPrice}/{mission.ReservedBudget} Participants={mission.Participants.Count}");
    if (missions)
        Console.WriteLine($"HerbQuote={MarketPricing.Quote(final, "herb").BuyPrice} RecoveryQuote={MarketPricing.Quote(final, final.RecoveryResourceId).BuyPrice} PriceChanges={final.Events.Count(e => e.Kind == "PriceChanged")}");
    if (advancement)
        Console.WriteLine($"Methods={final.Characters.Count(c => c.MethodId is not null)} TotalRealm={final.Characters.Sum(c => c.Realm)} Equipped={final.Characters.Count(c => c.EquippedWeaponId is not null)}");
    if (combat)
        Console.WriteLine($"Combats={final.Combats.Count} Victories={final.Combats.Count(c => c.Status == CombatStatus.Victory)} Retreated={final.Combats.Count(c => c.Status == CombatStatus.Retreated)} LootEntries={final.Loot.Count}");
    if (social) Console.WriteLine($"Relationships={final.Relationships.Count} Offers={final.SocialOffers.Count} Accepted={final.SocialOffers.Count(o => o.Status == SocialOfferStatus.Accepted)} Mentored={final.Characters.Count(c => c.MentorId is not null)}");
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

