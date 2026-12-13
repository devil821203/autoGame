using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

internal static class HexIntegrationTests
{
    private const string Construction = "w9-construction";
    private const string Travel = "w9-travel";
    private const string Gather = "w9-gather";

    internal static IEnumerable<(string Name, Action Body)> Cases =>
    [
        ("W9 current-version JSON and SQLite resume active work across two successive saves", () =>
            VerifyActiveWork(segmented: false)),
        ("S01 segmented SQLite resumes travel construction and gathering across successive saves", () =>
            VerifyActiveWork(segmented: true)),
        ("W9 live board battle reserves local population and settles once after restore", () =>
        {
            VerifyBattle(defeat: true, segmented: false);
            VerifyBattle(defeat: false, segmented: false);
        }),
        ("S01 segmented SQLite resumes live board battles with single settlement", () =>
        {
            VerifyBattle(defeat: true, segmented: true);
            VerifyBattle(defeat: false, segmented: true);
        })
    ];

    private static void VerifyActiveWork(bool segmented)
    {
        var (checkpoint, deadline) = Start();
        var (replayed, replayDeadline) = Start();
        if (segmented)
        {
            PadSnapshot(checkpoint);
            PadSnapshot(replayed);
        }
        Check(deadline == replayDeadline && WorldCodec.Digest(checkpoint) == WorldCodec.Digest(replayed),
            "Same seed and input did not recreate the same checkpoint.");
        var runtime = checkpoint.Time!.ActionRuntime!;
        Check(new[] { Construction, Travel, Gather }.All(id => runtime.Actions[id].Phase == ActionPhase.Running),
            "The checkpoint must contain three concurrent in-progress actions.");
        Check(runtime.Reservations[Gather + ":gather-resource"].Remaining == 1 &&
            checkpoint.HexMap!.Journeys.Any(j => j.IntentId == Travel) &&
            runtime.Reservations[Construction + ":building-material:wood"].Remaining > 0,
            "Missing live itinerary or reservation.");

        var continuous = new SimulationEngine(checkpoint);
        continuous.AdvanceTo(deadline);
        var expected = continuous.Snapshot();
        Check(new[] { Construction, Travel, Gather }.All(id =>
            expected.Time!.ActionRuntime!.Actions[id].Phase == ActionPhase.Completed), "An action did not finish.");
        Check(expected.Ledger.Count(e => e.ActionId == Gather && e.Reason == "Gathered") == 1 &&
            expected.Ledger.Count(e => e.ActionId == Construction && e.Reason == "BuildingConsumed") == 3 &&
            expected.Events.Count(e => e.ActionId == Travel && e.Kind == "TravelCompleted") == 1,
            "A transfer, material or arrival was duplicated or lost.");
        var finalMap = expected.HexMap!;
        Check(finalMap.Ecology!.Populations.Single(p => p.Id == "east").Count == 3 &&
            finalMap.Ecology.Individuals.Single().Id == "w9-elite" &&
            finalMap.Ecology.ActiveCombat["w9-battle"].Count == 2 &&
            expected.Events.Count(e => e.Kind == "EcologyMigrated") == 1 &&
            finalMap.NodeHistory!.Single().ClosureEvent == "w9-den-close" &&
            new LocalConstruction(expected, finalMap.LocalSites!.Single()).CanUse(expected, Construction),
            "Ecology, node history or local construction did not continue.");
        string expectedDigest = WorldCodec.Digest(expected);

        string directory = Path.Combine(Path.GetTempPath(), "w9-integration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            IWorldStore[] stores = segmented ? [new SqliteWorldStore()] : [new JsonWorldStore(), new SqliteWorldStore()];
            foreach (IWorldStore store in stores)
            {
                string path = Path.Combine(directory, store.GetType().Name);
                store.Save(path, checkpoint);
                if (segmented) CheckSegmented(path);
                var loaded = store.Load(path);
                Check(WorldCodec.Digest(loaded) == WorldCodec.Digest(checkpoint), "Checkpoint changed during load.");
                var resumed = new SimulationEngine(loaded);
                long middle = loaded.Time!.DiscreteEvents!.WorldTime +
                    (deadline - loaded.Time.DiscreteEvents.WorldTime) / 2;
                resumed.AdvanceTo(middle);
                var intermediate = resumed.Snapshot();
                Check(intermediate.Events.Count(e => e.Kind == "EcologyMigrated") == 1 &&
                    intermediate.HexMap!.Journeys.Any(j => j.IntentId == Travel),
                    "Second save must contain both a resolved migration and a pending journey.");
                string secondPath = path + ".second";
                store.Save(secondPath, intermediate);
                if (segmented) CheckSegmented(secondPath);
                var reloaded = store.Load(secondPath);
                string savedDigest = WorldCodec.Digest(intermediate);
                Check(WorldCodec.Digest(reloaded) == savedDigest, "Second save changed during load.");
                var continued = new SimulationEngine(reloaded);
                bool rejectedDuplicate = false;
                try { continued.ScheduleEcologyMigration("w9-move", deadline, "west", "east", 2); }
                catch (ArgumentException) { rejectedDuplicate = true; }
                Check(rejectedDuplicate && WorldCodec.Digest(continued.Snapshot()) == savedDigest,
                    "Reusing a completed migration ID mutated the restored world.");
                continued.AdvanceTo(deadline);
                var actual = continued.Snapshot();
                WorldIntegrity.Validate(actual);
                Check(WorldCodec.Digest(actual) == expectedDigest, "Restored execution diverged from continuous execution.");
            }
        }
        finally
        {
            foreach (var file in Directory.GetFiles(directory)) File.Delete(file);
            Directory.Delete(directory);
        }
    }

    private static void VerifyBattle(bool defeat, bool segmented)
    {
        var world = LifeEventScenario.Create();
        var map = world.HexMap!;
        var tile = map.Tiles.Single(t => t.PlaceId == "town").Coord;
        string opponent = "npc:03";
        world.Characters = world.Characters.Select(actor => actor.Id == "player"
            ? actor with { Health = 100, BaseAttack = defeat ? 100 : 0, DemoLocationId = "town", HexPosition = tile }
            : actor.Id == opponent ? actor with { Hostile = true, Health = 40, BaseAttack = 0,
                DemoLocationId = "town", HexPosition = tile } : actor).ToList();
        if (!defeat) world.Time!.Rules = world.Time.Rules with { MaximumBattleRounds = 1 };
        map.Ecology = new HexEcology([new("local", "test", tile, 1, 1)], []).Snapshot();
        map.EcologyCombatants = new(StringComparer.Ordinal) { [opponent] = "local" };
        var engine = new SimulationEngine(world);
        engine.AdvanceTo(1020);
        engine.Submit(new("w9-board-ecology", "player", opponent, "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
        engine.AdvanceTo(1020);
        var battle = engine.Snapshot();
        Check(battle.BoardBattle?.Phase == BoardBattlePhase.Active &&
            battle.HexMap!.Ecology!.ActiveCombat["w9-board-ecology"].Count == 1, "Live battle did not reserve population.");
        battle.BoardBattle!.PlayerAutoCombat = true;
        if (segmented) PadSnapshot(battle);
        IWorldStore store = defeat && !segmented ? new JsonWorldStore() : new SqliteWorldStore();
        string path = Path.Combine(Path.GetTempPath(), "w9-board-" + Guid.NewGuid().ToString("N"));
        try
        {
            store.Save(path, battle);
            if (segmented) CheckSegmented(path);
            engine = new SimulationEngine(store.Load(path));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
        for (int round = 0; round < battle.Time!.Rules.MaximumBattleRounds &&
            engine.Snapshot().BoardBattle?.Phase == BoardBattlePhase.Active; round++) engine.Step(true);
        var settled = engine.Snapshot();
        Check(settled.BoardBattle?.Phase == BoardBattlePhase.Finished &&
            settled.HexMap!.Ecology!.ActiveCombat.Count == 0 &&
            settled.HexMap.Ecology.Populations.Single().Count == (defeat ? 0 : 1) &&
            settled.Events.Count(e => e.Kind == "EcologyCombatSettled") == 1,
            "Defeat or surviving combatants were not settled exactly once.");
        engine = new SimulationEngine(WorldCodec.Clone(settled));
        engine.AdvanceTo(1020 + battle.Time.Rules.BattleActionPoints * DiscreteTime.SecondsPerStep(battle));
        Check(engine.Snapshot().Events.Count(e => e.Kind == "EcologyCombatSettled") == 1,
            "Restoring and replaying battle catch-up repeated settlement.");
    }

    private static void PadSnapshot(WorldState world) =>
        world.Events.Add(new(world.NextSequence++, world.Clock.Tick, "segmented-save-fixture", "Probe", new string('界', 850_000)));

    private static void CheckSegmented(string path)
    {
        using var database = new NativeSqlite(path, readOnly: true);
        Check(database.Scalar("PRAGMA user_version;") == "2", "Fixture did not use the segmented container.");
    }

    private static (WorldState Checkpoint, long Deadline) Start()
    {
        var world = LifeEventScenario.Create();
        var map = world.HexMap!;
        var home = map.Regional!.Regions[0];
        var remote = map.Regional.Regions[1];
        var crossing = map.Regional.Routes.First(r => r.Open && r.FromRegion == home.Id && r.ToRegion == remote.Id);
        var pack = new MonsterPopulation("west", "wolf", crossing.From, 4, 8);
        var ecology = new HexEcology([pack, new("east", "wolf", crossing.To, 1, 8)],
            [new("w9-elite", "wolf", crossing.From, 20)]);
        Check(ecology.ReserveCombat("w9-battle", pack.Id, 2), "Cannot reserve fixture combat.");
        map.Ecology = ecology.Snapshot();
        map.NodeHistory = [];
        var nodes = new HexWorldNodes();
        Check(nodes.EstablishDen(world, pack, "w9-den", "w9-den-create") &&
            nodes.Close(world, "w9-den", "w9-den-close"), "Cannot create closed node history.");
        Place(world, "npc:03", remote, remote.Resource, "grove");
        Place(world, "npc:04", home, home.Town, "town");
        var plot = map.Tiles.First(t => t.LocalOrganizationId == "sect" && HexNavigation.Passable(t) &&
            !map.Buildings.Any(b => b.Coord == t.Coord));
        var config = GameConfiguration.Find();
        var definition = config.Read<BuildingDefinition>("buildings/w8-construction-test.json");
        foreach (var item in config.Read<List<ItemDefinition>>("settlements/items.json"))
            if (definition.Materials!.ContainsKey(item.Id) && !world.Items.Any(existing => existing.Id == item.Id))
                world.Items.Add(item);
        foreach (var (material, amount) in definition.Materials!)
            world.Ledger.Add(new(world.NextSequence++, 0, "w9-fixture-materials", "$genesis", "sect", material, amount, "Genesis"));
        map.BuildingDefinitions.Add(definition);
        world.Time!.Costs[ActionKind.ConstructBuilding] = checked((int)definition.Ticks);

        var build = new ActionIntent(Construction, "player", plot.Coord.ToString(), "spirit-stone", definition.Cost, 0,
            DecisionSource.Player, ActionKind.ConstructBuilding, MissionId: definition.Id, OrganizationId: "sect");
        var collect = new ActionIntent(Gather, "npc:03", "grove", "herb", 1, 0, DecisionSource.Npc, ActionKind.Gather);
        var travel = new ActionIntent(Travel, "npc:04", RegionGeometry.PlaceId(map, remote.Id, "town"), "travel", 1, 0,
            DecisionSource.Npc, ActionKind.Travel);
        long travelSteps = HexNavigation.Duration(world, world.Characters.Single(c => c.Id == travel.ActorId), travel.TargetId);
        var engine = new SimulationEngine(world);
        long step = DiscreteTime.SecondsPerStep(world);
        engine.ScheduleEcologyMigration("w9-move", step * 2, "west", "east", 2);
        engine.AdvanceTo(step);
        foreach (var intent in new[] { build, collect, travel })
        {
            string? rejected = ActionValidator.Validate(engine.Snapshot(), intent);
            Check(rejected is null, $"{intent.Id}: {rejected}");
            engine.Submit(intent);
        }
        engine.AdvanceTo(step);
        var pending = engine.Snapshot();
        var site = map.Sites.First(s => s.OrganizationId == "sect");
        var entrance = new LocalCell(0, 0);
        var local = new LocalConstruction(site.Id, [entrance, new(1, 0), new(2, 0)], entrance);
        Check(local.Register(pending, new(Construction, definition.Id, plot.Coord, new(1, 0), [new(2, 0)])),
            "Cannot register pending construction.");
        engine.SaveLocalConstruction(local.Snapshot());
        var checkpoint = engine.Snapshot();
        long due = checkpoint.Scheduled.Where(t => t.Intent.Id is Construction or Gather or Travel)
            .Max(t => t.DueAtSeconds!.Value);
        return (checkpoint, Math.Max(due, checked(step + travelSteps * step)));
    }

    private static void Place(WorldState world, string actorId, WorldRegion region, HexCoord coordinate, string location)
    {
        int index = world.Characters.FindIndex(actor => actor.Id == actorId);
        world.Characters[index] = world.Characters[index] with
        {
            RegionId = region.Id,
            HexPosition = coordinate,
            DemoLocationId = location
        };
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
