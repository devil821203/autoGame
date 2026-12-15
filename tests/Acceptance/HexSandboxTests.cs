using System.Text.Json;
using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

internal static class HexSandboxTests
{
    internal static (string Name, Action Body) Ecology => ("W4 migration and combat conserve populations across snapshot restore", () =>
    {
        var world = RegionalWorldScenario.Create();
        var map = world.HexMap!;
        var route = map.Regional!.Routes.First(r => r.Open);
        var elite = new EliteMonster("elite", "wolf", route.From, 20);
        var ecology = new HexEcology(
            [new("west", "wolf", route.From, 5, 8), new("east", "wolf", route.To, 1, 8)], [elite]);
        Check(ecology.ReserveCombat("fight", "west", 3) && !ecology.ReserveCombat("second", "west", 3), "Combat overbooking");
        Check(!ecology.Migrate(map, "west", "east", 3) && ecology.Migrate(map, "west", "east", 2), "Reserved migration");
        Check(ecology.Population("west").Count + ecology.Population("east").Count == 6, "Migration lost monsters");
        var snapshot = JsonSerializer.Deserialize<HexEcologySnapshot>(JsonSerializer.Serialize(ecology.Snapshot()))!;
        ecology = new(snapshot);
        Check(ecology.Individual("elite") == elite && ecology.ResolveCombat("fight", 1) &&
            !ecology.ResolveCombat("fight", 1) && !ecology.ReserveCombat("fight", "west", 1), "Combat replay or elite loss");
        Check(ecology.ReserveCombat("cancel", "west", 2) && ecology.CancelCombat("cancel") &&
            ecology.UpdateNumbers("west", 1, 0) && ecology.Population("west").Count == 3, "Cancellation or births incorrect");
    });

    internal static (string Name, Action Body) EcologySchedule => ("W4 scheduled migration and births resume with the same order", () =>
    {
        var world = RegionalWorldScenario.Create();
        var map = world.HexMap!;
        var route = map.Regional!.Routes.First(r => r.Open);
        var ecology = new HexEcology(
            [new("west", "wolf", route.From, 5, 8), new("east", "wolf", route.To, 1, 8)],
            [new("elite", "wolf", route.From, 20)]);
        Check(ecology.ReserveCombat("fight", "west", 3), "Missing initial reservation");
        var rules = GameConfiguration.Find().Read<EventQueueRules>("time/discrete-events.json");
        var scenario = new HexEcologyScenario(map, ecology.Snapshot(), rules);
        scenario.ScheduleMigration("blocked", 10, "west", "east", 3);
        scenario.SchedulePopulationChange("births", 20, "west", 2, 0);
        scenario.ScheduleMigration("migration", 20, "west", "east", 4);
        var first = new List<EcologyEventResult>();
        scenario.AdvanceTo(10, first);
        Check(first.SequenceEqual(new[] { new EcologyEventResult("blocked", 10, false) }), "Reserved units migrated");
        var checkpoint = JsonSerializer.Deserialize<HexEcologyScenarioSnapshot>(JsonSerializer.Serialize(scenario.Snapshot()))!;
        var restored = new HexEcologyScenario(map, checkpoint);
        var uninterrupted = new List<EcologyEventResult>();
        var resumed = new List<EcologyEventResult>();
        scenario.AdvanceTo(20, uninterrupted);
        restored.AdvanceTo(20, resumed);
        restored.AdvanceTo(20, resumed);
        Check(uninterrupted.SequenceEqual(resumed) && resumed.Count == 2 && resumed.All(r => r.Applied) &&
            restored.Ecology.Population("west").Count == 3 && restored.Ecology.Population("east").Count == 5 &&
            restored.Ecology.Individual("elite") == ecology.Individual("elite") &&
            restored.Ecology.Snapshot().ActiveCombat["fight"].Count == 3, "Resumed schedule diverged");
        bool duplicateRejected = false;
        try { restored.ScheduleMigration("migration", 21, "west", "east", 1); }
        catch (ArgumentException) { duplicateRejected = true; }
        Check(duplicateRejected, "Consumed schedule ID was reused");
    });

    internal static (string Name, Action Body) Nodes => ("W5 registered nodes retain identity and closure history", () =>
    {
        var world = HexWorldScenario.Create();
        var site = world.HexMap!.Sites.First(s => s.OrganizationId is not null);
        var nodes = new HexWorldNodes();
        var population = new MonsterPopulation("pack", "wolf", site.Anchor, 3, 4);
        Check(nodes.EstablishDen(world, population, "den", "create-den") &&
            !nodes.EstablishDen(world, population, "other", "create-den"), "Duplicate den event");
        Check(nodes.RegisterSite(world, site.Id, "create-site") && !nodes.Close(world, site.Id, "close-site"),
            "Live scene closed");
        Check(nodes.Close(world, "den", "close-den") && !nodes.Close(world, "den", "close-den") &&
            !nodes.EstablishDen(world, population, "den", "recreate-den") &&
            nodes.Find("den")?.ClosureEvent == "close-den", "Closure history missing");
        Check(population.Count == 3, "Den closure altered population");
    });

    internal static (string Name, Action Body) SiteClosure => ("W5 site closure waits for evacuation and mission refund without taking assets", () =>
    {
        var world = LifeEventScenario.Create();
        world.SectDuty = null;
        WorldPeriodFixture.Reset(world);
        var map = world.HexMap!;
        int playerIndex = world.Characters.FindIndex(actor => actor.Id == "player");
        var player = world.Characters[playerIndex];
        var template = map.Sites.First(s => s.OrganizationId == "sect");
        var anchor = map.Tiles.First(tile => tile.LocalOrganizationId == "sect" && HexNavigation.Passable(tile) &&
            !map.Sites.Any(site => site.Anchor == tile.Coord) && !world.Characters.Any(actor => actor.HexPosition == tile.Coord)).Coord;
        var site = template with { Id = "w5-outpost", Anchor = anchor };
        world.Characters[playerIndex] = player with { HexPosition = anchor, DemoLocationId = anchor.ToString() };
        var setup = new SimulationEngine(world);
        Check(!setup.EstablishHexSite(site, "w5-register", "npc:03") &&
            setup.EstablishHexSite(site, "w5-register", player.Id) &&
            !setup.EstablishHexSite(site, "w5-register", player.Id),
            "Independent organization site authority or creation failed");
        world = setup.Snapshot();
        var nodes = new HexWorldNodes(world.HexMap!.NodeHistory);
        string digest = WorldCodec.Digest(world);
        Check(nodes.CloseOrganizationSite(world, site.Id, "w5-close", player.Id) == "Evacuate characters from the site." &&
            WorldCodec.Digest(world) == digest, "Occupied site changed");
        world.Characters[playerIndex] = player with { HexPosition = template.Anchor, DemoLocationId = "sect" };
        var travelling = new SimulationEngine(world);
        travelling.Submit(new ActionIntent("w5-travel", "player", anchor.ToString(), "travel", 1, 0,
            DecisionSource.Player, ActionKind.Travel));
        travelling.AdvanceTo(0);
        Check(nodes.CloseOrganizationSite(travelling.Snapshot(), site.Id, "w5-close", player.Id) ==
            "Resolve journeys to the site.", "Inbound trip did not block closure");
        var engine = new SimulationEngine(world);
        var publish = new ActionIntent("w5-publish", "player", "sect", "herb", 3, 0, DecisionSource.Player,
            ActionKind.PublishMission, Offer: new("w5-mission", 3, 4, 8, 12));
        Check(engine.ExecutePlayerActivity(publish).Accepted, "Mission could not reserve funds");
        var active = engine.Snapshot();
        Check(nodes.CloseOrganizationSite(active, site.Id, "w5-close", player.Id) ==
            "Complete or cancel the organization's active missions.", "Active mission did not block closure");
        var cancel = new ActionIntent("w5-cancel", "player", "sect", "herb", 1, 0, DecisionSource.Player,
            ActionKind.CancelMission, MissionId: "w5-mission");
        Check(engine.ExecutePlayerActivity(cancel).Accepted, "Mission cancellation failed");
        var settled = engine.Snapshot();
        Check(settled.Ledger.Count(entry => entry.ActionId == cancel.Id && entry.Reason == "MissionRefund") == 1,
            "Mission refund missing");
        long assets = Inventory.Balance(settled, "sect", "spirit-stone");
        int ledgerCount = settled.Ledger.Count;
        Check(engine.CloseHexSite(site.Id, "w5-close", "npc:03") is not null &&
            engine.CloseHexSite(site.Id, "w5-close", player.Id) is null &&
            engine.CloseHexSite(site.Id, "w5-close", player.Id) is not null,
            "Authority or closure deduplication failed");
        settled = engine.Snapshot();
        Check(!settled.HexMap!.Sites.Any(s => s.Id == site.Id) && settled.Organizations.Any(o => o.Id == "sect") &&
            new HexWorldNodes(settled.HexMap.NodeHistory).Find(site.Id)?.ClosureEvent == "w5-close" &&
            Inventory.Balance(settled, "sect", "spirit-stone") == assets && settled.Ledger.Count == ledgerCount,
            "Closing the site lost history or moved assets");
        WorldIntegrity.Validate(settled);
    });

    internal static (string Name, Action Body) Territory => ("W6 overlapping influence leaves control and assets unchanged", () =>
    {
        var world = HexWorldScenario.Create();
        var current = world.HexMap!.Tiles.First(t => t.LocalOrganizationId == "sect");
        var unowned = world.HexMap.Tiles.First(t => t.LocalOrganizationId is null);
        string digest = WorldCodec.Digest(world);
        var state = new HexTerritoryState();
        Check(state.RecordInfluence(world, current.Coord, "sect", 1) &&
            state.RecordInfluence(world, current.Coord, "gang", 4) &&
            state.RecordInfluence(world, unowned.Coord, "gang", 4), "Influence rejected");
        Check(state.InfluenceAt(current.Coord).Count == 2 &&
            HexTerritoryState.ReadControl(world, current.Coord)?.OrganizationId == "sect" &&
            HexTerritoryState.ReadControl(world, unowned.Coord)?.OrganizationId is null &&
            WorldCodec.Digest(world) == digest, "Influence replaced control or changed world assets");
        Check(state.RecordInfluence(world, current.Coord, "gang", 0) &&
            state.InfluenceAt(current.Coord).Count == 1, "Influence removal failed");
    });

    internal static (string Name, Action Body) TerritoryTransfer => ("W6 authorized control transfer leaves residents, influence and assets unchanged", () =>
    {
        var world = HexWorldScenario.Create();
        var map = world.HexMap!;
        int gang = world.Organizations.FindIndex(o => o.Id == "gang");
        int member = world.Characters.FindIndex(c => c.Id == "npc:03");
        world.Organizations[gang] = world.Organizations[gang] with { LeaderId = "npc:03" };
        world.Characters[member] = world.Characters[member] with { OrganizationId = "gang" };
        var land = map.Tiles.First(t => t.LocalOrganizationId == "sect" && t.PlaceId is null &&
            t.Settlement is null && HexNavigation.Passable(t) && !map.Sites.Any(s => s.Anchor == t.Coord) &&
            !map.Buildings.Any(b => b.Coord == t.Coord));
        int player = world.Characters.FindIndex(c => c.Id == "player");
        world.Characters[player] = world.Characters[player] with { HexPosition = land.Coord, DemoLocationId = land.Coord.ToString() };
        var ledger = world.Ledger.ToArray();
        string residents = JsonSerializer.Serialize(world.Characters);
        var territory = new HexTerritoryState();
        Check(territory.RecordInfluence(world, land.Coord, "sect", 4) &&
            territory.RecordInfluence(world, land.Coord, "gang", 1), "Influence fixture rejected");
        var transfer = new HexControlTransfer("w6-transfer", land.Coord, "sect", "gang", "player", "npc:03");
        string before = WorldCodec.Digest(world);
        var engine = new SimulationEngine(world);
        Check(engine.TransferHexControl(transfer with { ToLeaderId = "player" }) is not null &&
            WorldCodec.Digest(engine.Snapshot()) == before, "Unauthorized transfer changed world");
        Check(engine.TransferHexControl(transfer) is null, "Authorized transfer failed");
        world = engine.Snapshot();
        Check(
            HexTerritoryState.ReadControl(world, land.Coord) == new HexControl("gang", transfer.Id, world.Clock.Tick) &&
            territory.InfluenceAt(land.Coord).Single(i => i.OrganizationId == "sect").Value == 4 &&
            world.Ledger.SequenceEqual(ledger) && JsonSerializer.Serialize(world.Characters) == residents,
            "Authorized transfer changed residents, influence or assets");
        var restored = WorldCodec.Clone(world);
        Check(new SimulationEngine(restored).TransferHexControl(transfer) is not null &&
            restored.Events.Count(e => e.ActionId == transfer.Id) == 1 &&
            HexTerritoryState.ReadControl(restored, land.Coord)?.Source == transfer.Id,
            "Control event lost attribution or deduplication on restore");
    });

    internal static (string Name, Action Body) DemoTerritoryTransfer => ("QT-E03 formal Demo transfers cannot extend beyond the original center", () =>
    {
        var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
            .Single(item => item.Id == "sect-leader");
        var world = PlayableDemoScenario.Create("Territory radius", 73419, role);
        var map = world.HexMap!;
        const string recipient = "gang";
        const string receiver = "npc:03";
        int organizationIndex = world.Organizations.FindIndex(organization => organization.Id == recipient);
        world.Organizations[organizationIndex] = world.Organizations[organizationIndex] with { LeaderId = receiver };
        int receiverIndex = world.Characters.FindIndex(actor => actor.Id == receiver);
        world.Characters[receiverIndex] = world.Characters[receiverIndex] with
        {
            OrganizationId = recipient, Position = OrganizationPosition.Leader
        };
        world.MemberDuties.RemoveAll(duty => duty.ActorId == receiver);
        var founding = map.Sites.Single(site => site.OrganizationId == recipient);
        var center = founding.Anchor;
        var sites = map.Sites.Select(site => site.Anchor).ToHashSet();
        var owned = world.Settlements.SelectMany(settlement => settlement.Territory).ToHashSet();
        HexTile Pick(int distance) => map.Tiles.First(tile => tile.Coord.DistanceTo(center) == distance &&
            tile.PlaceId is null && tile.Settlement is null && HexNavigation.Passable(tile) &&
            tile.LocalOrganizationId != recipient && !sites.Contains(tile.Coord) && !owned.Contains(tile.Coord) &&
            !map.Buildings.Any(building => building.Coord == tile.Coord));
        var third = Pick(3);
        var fourth = Pick(4);
        foreach (var cell in new[] { third, fourth })
            map.Tiles[map.Tiles.IndexOf(cell)] = cell with { LocalOrganizationId = "sect" };
        var outpost = map.Tiles.First(tile => tile.Coord != third.Coord && tile.Coord != fourth.Coord &&
            tile.Coord.DistanceTo(fourth.Coord) <= 3 && HexNavigation.Passable(tile) &&
            SceneSites.AllowsIndependentCenter(tile.Coord, sites) && !owned.Contains(tile.Coord));
        map.Sites.Add(founding with { Id = "fixture-secondary-site", Anchor = outpost.Coord });
        var history = new HexWorldNodes(map.NodeHistory);
        Check(history.RegisterSite(world, "fixture-secondary-site", "fixture-secondary-open"), "Could not establish the additional site fixture");
        map.NodeHistory = history.Snapshot();

        var engine = new SimulationEngine(world);
        string before = WorldCodec.Digest(engine.Snapshot());
        var transfer = new HexControlTransfer("demo-territory-radius", fourth.Coord, "sect", recipient, world.ControlledCharacterId, receiver);
        Check(engine.TransferHexControl(transfer) is not null && WorldCodec.Digest(engine.Snapshot()) == before,
            "A fourth-ring transfer changed control or consumed its identifier");
        Check(engine.TransferHexControl(transfer with { Cell = third.Coord }) is null, "An otherwise legal third-ring transfer was blocked");
        var after = engine.Snapshot();
        Check(HexTerritoryState.ReadControl(after, third.Coord)?.OrganizationId == recipient &&
            HexTerritoryState.ReadControl(after, fourth.Coord)?.OrganizationId == "sect" &&
            world.Ledger.SequenceEqual(after.Ledger) &&
            JsonSerializer.Serialize(world.Characters) == JsonSerializer.Serialize(after.Characters),
            "The transfer changed assets, population or an unrelated cell");
    });

    internal static (string Name, Action Body) TravelKnowledge => ("W7 only the actor's own arrivals expose remote cells", () =>
    {
        var world = RegionalWorldScenario.Create();
        var player = world.Characters.Single(c => c.Id == world.ControlledCharacterId);
        var map = world.HexMap!;
        var remote = map.Regional!.Regions[1].Town;
        var origin = HexNavigation.Position(map, player);
        var adjacent = origin.Neighbors().First();
        var initial = HexTravelKnowledge.Observe(world, player.Id);
        Check(initial.Contains(origin) && !initial.Contains(remote), "Initial role knowledge was too broad");
        world.Events.Add(new(world.NextSequence++, world.Clock.Tick, "npc-route", "HexArrived", $"npc:03:{remote}"));
        Check(!HexTravelKnowledge.Observe(world, player.Id).Contains(remote) &&
            HexTravelKnowledge.KnowsRoute(world, player.Id, origin, [adjacent]) &&
            !HexTravelKnowledge.KnowsRoute(world, player.Id, origin, [adjacent, remote]), "Another actor disclosed a cell");
        world.Events.Add(new(world.NextSequence++, world.Clock.Tick, "player-route", "HexArrived", $"{player.Id}:{remote}"));
        var restored = WorldCodec.Clone(world);
        Check(HexTravelKnowledge.Observe(restored, player.Id).Contains(remote) &&
            HexTravelKnowledge.KnowsRoute(restored, player.Id, origin, [adjacent, remote]), "Own travel memory was lost");
    });

    internal static (string Name, Action Body) Construction => ("W8 local blueprints preview without debiting, then complete or refund through existing actions", () =>
    {
        var world = LifeEventScenario.Create();
        var map = world.HexMap!;
        var site = map.Sites.First(s => s.OrganizationId == "sect");
        var worksite = map.Tiles.First(t => t.LocalOrganizationId == "sect" && HexNavigation.Passable(t) &&
            !map.Buildings.Any(b => b.Coord == t.Coord));
        var config = GameConfiguration.Find();
        var definition = config.Read<BuildingDefinition>("buildings/w8-construction-test.json");
        var materials = definition.Materials!;
        foreach (var item in config.Read<List<ItemDefinition>>("settlements/items.json").Where(item => materials.ContainsKey(item.Id)))
            if (!world.Items.Any(existing => existing.Id == item.Id)) world.Items.Add(item);
        map.BuildingDefinitions.Add(definition);
        world.Time!.Costs[ActionKind.ConstructBuilding] = checked((int)definition.Ticks);
        var entrance = new LocalCell(0, 0);
        var construction = new LocalConstruction(site.Id,
            [entrance, new(1, 0), new(2, 0), new(1, 1)], entrance);
        var blueprint = new LocalBlueprint("w8-build", definition.Id, worksite.Coord, new(1, 0), [new(1, 1)]);
        var unfunded = new ActionIntent(blueprint.Id, "player", worksite.Coord.ToString(), "spirit-stone", definition.Cost, 0,
            DecisionSource.Player, ActionKind.ConstructBuilding, MissionId: definition.Id, OrganizationId: "sect");
        string missingMaterials = WorldCodec.Digest(world);
        Check(ActionValidator.Validate(world, unfunded) is not null &&
            WorldCodec.Digest(world) == missingMaterials, "Missing materials were accepted or debited");
        foreach (var (material, amount) in materials)
            world.Ledger.Add(new(world.NextSequence++, 0, "w8-materials", "$genesis", "sect", material, amount, "Genesis"));
        var startingStock = materials.Keys.ToDictionary(id => id, id => Inventory.Balance(world, "sect", id));
        string digest = WorldCodec.Digest(world);
        Check(construction.Preview(world, blueprint) is null &&
            construction.Preview(world, blueprint with { Footprint = [entrance] }) is not null &&
            construction.Preview(world, blueprint with { Footprint = [new(20, 20)] }) is not null, "Invalid blueprint accepted");
        var intent = construction.Propose(world, blueprint, "player", DecisionSource.Player);
        Check(WorldCodec.Digest(world) == digest, "Preview or proposal changed assets");
        var engine = new SimulationEngine(world);
        engine.AdvanceTo(1020);
        engine.Submit(intent);
        engine.AdvanceTo(1020);
        var pending = engine.Snapshot();
        Check(construction.Register(pending, blueprint) && !construction.CanUse(pending, blueprint.Id) &&
            pending.Time!.ActionRuntime!.Reservations[intent.Id + ":building-funds"].Remaining == definition.Cost &&
            materials.All(m => pending.Time.ActionRuntime.Reservations[intent.Id + ":building-material:" + m.Key].Remaining == m.Value),
            "Blueprint not linked to pending escrow");
        var blocked = new LocalBlueprint("blocked", definition.Id, new(99, 99), entrance, [new(1, 0)]);
        Check(construction.Preview(pending, blocked) is not null, "An existing entrance could be blocked");
        long due = pending.Scheduled.Single(task => task.Intent.Id == intent.Id).DueAtSeconds!.Value;
        engine.AdvanceTo(due);
        var complete = engine.Snapshot();
        Check(construction.CanUse(complete, blueprint.Id) &&
            complete.Ledger.Count(e => e.ActionId == intent.Id && e.Reason == "BuildingConsumed") == materials.Count + 1,
            "Offscreen construction did not enable use or consume materials once");
        var cancelEngine = new SimulationEngine(pending);
        var cancel = construction.RequestCancellation(pending, blueprint.Id, "w8-cancel", "player", DecisionSource.Player);
        cancelEngine.Submit(cancel);
        cancelEngine.AdvanceTo(due);
        var cancelled = cancelEngine.Snapshot();
        Check(construction.Status(cancelled, blueprint.Id) == BuildingStatus.Cancelled &&
            cancelled.Ledger.Count(entry => entry.ActionId == intent.Id && entry.Reason == "BuildingRefund") == materials.Count + 1 &&
            cancelled.Ledger.Any(entry => entry.ActionId == intent.Id && entry.Reason == "BuildingRefund" &&
                entry.ResourceId == "spirit-stone" && entry.Quantity == definition.Cost && entry.To == "sect") &&
            startingStock.All(item => Inventory.Balance(cancelled, "sect", item.Key) == item.Value),
            "Cancellation did not refund exactly once: " + string.Join(" | ", cancelled.Events
                .Where(entry => entry.ActionId == cancel.Id || entry.ActionId == intent.Id)
                .Select(entry => $"{entry.Tick} {entry.Kind} {entry.Detail}")));
    });

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static (string Name, Action Body) ConstructionNpc =>
        ("W8 an NPC leader selects feasible construction and starts through the shared engine", () => BuildAsNpc(false));

    internal static (string Name, Action Body) ScheduledConstructionNpc =>
        ("W9 restored construction offers are dispatched autonomously and consumed once", () => BuildAsNpc(true));

    private static void BuildAsNpc(bool scheduled)
    {
        var world = LifeEventScenario.Create();
        var map = world.HexMap!;
        var site = map.Sites.First(s => s.OrganizationId == "sect");
        int leader = world.Organizations.FindIndex(o => o.Id == "sect");
        int npc = world.Characters.FindIndex(c => c.Id == "npc:03");
        world.Organizations[leader] = world.Organizations[leader] with { LeaderId = "npc:03" };
        world.Characters[npc] = world.Characters[npc] with { OrganizationId = "sect", Position = OrganizationPosition.Leader };
        int player = world.Characters.FindIndex(c => c.Id == world.ControlledCharacterId);
        world.Characters[player] = world.Characters[player] with { Position = OrganizationPosition.Member };
        var tile = map.Tiles.First(t => t.LocalOrganizationId == "sect" && HexNavigation.Passable(t) &&
            !map.Buildings.Any(b => b.Coord == t.Coord));
        var definition = map.BuildingDefinitions.First(d => d.Kind == OrganizationKind.Sect);
        var entrance = new LocalCell(0, 0);
        var planner = new LocalConstruction(site.Id, [entrance, new(1, 0), new(2, 0)], entrance);
        var blueprint = new LocalBlueprint("w8-npc-build", definition.Id, tile.Coord, new(1, 0), [new(2, 0)]);
        var actor = world.Characters[npc];
        double positiveBenefit = (definition.Ticks * actor.Caution + 1) / actor.SectAffinity;
        var offers = new[]
        {
            new LocalConstructionOffer(blueprint with { Id = "w8-invalid", Footprint = [entrance] }, positiveBenefit * 2),
            new LocalConstructionOffer(blueprint, positiveBenefit)
        };
        string digest = WorldCodec.Digest(world);
        Check(planner.ChooseWork(world, "player", offers) is null &&
            planner.ChooseWork(world, actor.Id, [new(blueprint, 0)]) is null, "Ineligible or unprofitable work was accepted");
        var intent = planner.ChooseWork(world, actor.Id, offers);
        Check(intent is { Source: DecisionSource.Npc } && intent.Id == blueprint.Id &&
            WorldCodec.Digest(world) == digest, "NPC choice changed world or selected an invalid blueprint");
        if (scheduled)
        {
            map.LocalSites = [planner.Snapshot()];
            CheckBatch(world,site.Id,actor.Id,offers[1]);
        }
        var engine = new SimulationEngine(world);
        if (scheduled)
        {
            Check(!engine.PublishConstructionOffer(site.Id, "player", offers[1]) &&
                !engine.PublishConstructionOffer(site.Id, actor.Id, offers[0]) &&
                engine.PublishConstructionOffer(site.Id, actor.Id, offers[1]) &&
                !engine.PublishConstructionOffer(site.Id, actor.Id, offers[1]),
                "Offer authorization, geometry or duplicate protection failed");
            engine = new SimulationEngine(WorldCodec.Clone(engine.Snapshot()));
        }
        if (!scheduled) engine.Submit(intent!);
        engine.AdvanceTo(0, autonomous: scheduled);
        var pending = engine.Snapshot();
        if (scheduled)
        {
            Check(pending.HexMap!.ConstructionOffers!.Count == 0 &&
                pending.HexMap.LocalSites!.Single().Blueprints.Single().Id == blueprint.Id,
                "NPC offer was not consumed and saved with construction");
            planner = new LocalConstruction(pending, pending.HexMap.LocalSites!.Single());
            engine = new SimulationEngine(WorldCodec.Clone(pending));
        }
        else Check(planner.Register(pending, blueprint), "NPC did not start construction");
        long due = pending.Scheduled.Single(task => task.Intent.Id == blueprint.Id).DueAtSeconds!.Value;
        engine.AdvanceTo(due);
        Check(planner.CanUse(engine.Snapshot(), blueprint.Id), "NPC construction did not finish");
    }

    private static void CheckBatch(WorldState source,string siteId,string leader,LocalConstructionOffer first)
    {
        var world=WorldCodec.Clone(source);
        var map=world.HexMap!;
        var cells=from x in Enumerable.Range(0,4) from y in Enumerable.Range(0,3) select new LocalCell(x,y);
        map.LocalSites=[new LocalConstruction(siteId,cells,new(0,0)).Snapshot()];
        var nextTile=map.Tiles.First(t=>t.LocalOrganizationId=="sect" && HexNavigation.Passable(t) &&
            t.Coord!=first.Blueprint.Worksite && !map.Buildings.Any(b=>b.Coord==t.Coord));
        var second=first with {Blueprint=first.Blueprint with {Id="batch-second",Worksite=nextTile.Coord,
            Entry=new(1,1),Footprint=[new(2,1)]}};
        var engine=new SimulationEngine(world);
        string before=WorldCodec.Digest(engine.Snapshot());
        var overlap=second with {Blueprint=second.Blueprint with {Footprint=first.Blueprint.Footprint,Entry=first.Blueprint.Entry}};
        Check(!engine.PublishConstructionOffers(siteId,leader,[first,overlap]) &&
            !engine.PublishConstructionOffers(siteId,leader,[first,first]) &&
            WorldCodec.Digest(engine.Snapshot())==before,"Rejected batch partially changed the world");
        Check(engine.PublishConstructionOffers(siteId,leader,[first,second]),"Valid pair was rejected");
        var restored=new SimulationEngine(WorldCodec.Clone(engine.Snapshot()));
        string published=WorldCodec.Digest(restored.Snapshot());
        Check(restored.Snapshot().HexMap!.ConstructionOffers!.Select(o=>o.Offer.Blueprint.Id)
            .SequenceEqual(new[]{first.Blueprint.Id,second.Blueprint.Id}) &&
            !restored.PublishConstructionOffers(siteId,leader,[first,second]) &&
            WorldCodec.Digest(restored.Snapshot())==published,"Batch order or replay protection lost on restore");
    }
}
