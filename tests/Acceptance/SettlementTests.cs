using Cultivation.Domain;
using Cultivation.Simulation;

internal static class SettlementTests
{
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static WorldState Create()
    {
        var w = HexWorldScenario.Create();
        var site = w.HexMap!.Sites.First(s => s.Kind == SiteKind.Village);
        var plains = w.HexMap.Tiles.First(t => t.Terrain == HexTerrain.Plains && !t.Forest && !t.Mountain);
        w.SettlementBuildingRules = SettlementIntegrity.ReadRules(GameConfiguration.Find());
        w.Settlements.Add(new()
        {
            Id = "settlement-test", SiteId = site.Id, OrganizationId = "sect", Level = 1,
            Happiness = 50, Population = 10, WorkingPopulation = 6, PopulationCapacity = 20,
            Territory = w.HexMap.Tiles.Select(t => t.Coord).ToList(),
            Buildings = [new("farm-test", SettlementBuildingKind.Farm, plains.Coord, 2, 5)]
        });
        return w;
    }
    private static void Reject(WorldState w)
    {
        try { WorldIntegrity.Validate(w); } catch (InvalidDataException) { return; }
        throw new Exception("Invalid settlement was accepted");
    }

    private static void VerifyHiredAttachedResidence(WorldState original, DemoAttachedVillage village, CharacterState leader)
    {
        var world = WorldCodec.Clone(original);
        var map = world.HexMap!;
        var town = world.Settlements.Single(settlement =>
            map.Sites.Any(site => site.Id == settlement.SiteId && site.Anchor == map.Regional!.Regions[0].Town));
        var anchor = map.Sites.Single(site => site.Id == town.SiteId).Anchor;
        string employer = village.ParentOrganizationId;
        int leaderIndex = world.Characters.FindIndex(actor => actor.Id == leader.Id);
        world.Characters[leaderIndex] = world.Characters[leaderIndex] with { HexPosition = anchor, DemoLocationId = "town" };
        var workplace = town.Buildings.First(item => item.EmployeeCount > 1);
        town.Buildings[town.Buildings.IndexOf(workplace)] = workplace with { EmployeeCount = workplace.EmployeeCount - 2 };
        var housing = map.DemoAttachedVillages!;
        map.DemoAttachedVillages = new()
        {
            Rules = housing.Rules with { PopulationCapacity = 1, RecruitmentSlotsPerPeriod = 1 },
            Villages = housing.Villages
        };
        ActionIntent Order(string id, ActionKind kind, string item, long quantity = 1) =>
            new(id, leader.Id, town.Id, item, quantity, 0, DecisionSource.Player, kind, OrganizationId: employer);
        var engine = new SimulationEngine(world);
        long support = 1 + 4 * (town.AutonomousInfluence + town.Influence.Values.Sum()) / world.SettlementRules!.MaterialInfluence;
        var aid = engine.ExecutePlayerActivity(Order("homes-support", ActionKind.SupportSettlement, "wood", support));
        Check(aid.Accepted, "Village support: " + aid.Reason);
        var branch = engine.ExecutePlayerActivity(Order("homes-branch", ActionKind.CreateOrganizationSite, "Branch"));
        Check(branch.Accepted, "Local branch: " + branch.Reason);
        var hire = Order("homes-hire", ActionKind.RecruitOrganizationLabor, "recruit");
        var before = engine.Snapshot();
        Check(OrganizationCapacity.DormitoryLimit(before, employer) == 0 &&
            OrganizationCapacity.LaborLimit(before, employer) == 1 && DemoAttachedVillages.Residents(before, village) == 0,
            "The empty attached village did not supply one bed without inventing a worker");
        var result = engine.ExecutePlayerActivity(hire);
        Check(result.Accepted, result.Reason);
        var saved = WorldCodec.Deserialize(WorldCodec.Serialize(engine.Snapshot()));
        Check(saved.LaborRecruitments.Single(item => item.Id == hire.Id) is { Source: not null } receipt &&
            receipt.AttachedVillageId == village.BuildingId && DemoAttachedVillages.Residents(saved, village) == 1 &&
            saved.Settlements.Single(item => item.Id == town.Id).Population ==
                before.Settlements.Single(item => item.Id == town.Id).Population - 1 &&
            saved.Characters.Count == before.Characters.Count && saved.Settlements.Count == before.Settlements.Count &&
            saved.Organizations.Count == before.Organizations.Count + 1,
            "Housing an employed resident duplicated a person, created a market or lost the true population source");
        var overflow = Order("homes-overflow", ActionKind.RecruitOrganizationLabor, "recruit");
        Check(ActionValidator.Validate(saved, overflow)?.Contains("床位", StringComparison.Ordinal) == true,
            "The employer hired a second abstract resident into the last used bed");
        var wrongAddress = WorldCodec.Clone(saved);
        wrongAddress.LaborRecruitments[0] = wrongAddress.LaborRecruitments[0] with { AttachedVillageId = "wrong-village" };
        Reject(wrongAddress);
    }

    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("QT-F05 ordinary pouch carries one authoritative stock without reducing travel weight", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Storage pouch", 73419, role, config);
            var map = world.HexMap!;
            var setup = config.Read<DemoStoragePouchSetup>(DemoStoragePouchSetup.ConfigurationPath);
            string player = world.ControlledCharacterId;
            int index = world.Characters.FindIndex(actor => actor.Id == player);
            world.Characters[index] = world.Characters[index] with { HexPosition = map.Regional!.Regions[0].Town, DemoLocationId = "town" };
            world.Ledger.Add(new(world.NextSequence++, 0, "pouch-fixture-hide", "$genesis", player, "beast-hide", 1, "Genesis"));
            int woodWeight = map.TravelLoadRules!.ItemWeight["wood"];
            long overLimitWood = map.TravelLoadRules.MaximumWeight / woodWeight + 1;
            world.Ledger.Add(new(world.NextSequence++, 0, "pouch-fixture-wood", "$genesis", player, "wood", overLimitWood, "Genesis"));
            var deposit = new ActionIntent("pouch-deposit", player, player, "wood", 10, 0, DecisionSource.Player, ActionKind.StoreInPouch);
            Check(ActionValidator.Validate(world, deposit) is not null, "Storage was usable before crafting a pouch");
            Check(!LifeDecisions.Evaluate(world, world.Characters[index], DecisionSource.Player).Any(
                candidate => candidate.Intent.Kind == ActionKind.CraftLifeItem && candidate.Intent.ResourceId == setup.Recipe.Id),
                "Autonomous routine spent hides on a personal pouch");
            var old = WorldCodec.Clone(world);
            old.HexMap!.DemoStoragePouch = null;
            Check(ActionValidator.Validate(WorldCodec.Clone(old), deposit) is not null, "Old saves acquired pouch capacity on load");

            var engine = new SimulationEngine(world);
            var craft = engine.ExecutePlayerActivity(deposit with { Id = "pouch-craft", Kind = ActionKind.CraftLifeItem,
                ResourceId = setup.Recipe.Id, Quantity = 1 });
            Check(craft.Accepted, craft.Reason);
            var crafted = engine.Snapshot();
            Check(Inventory.Balance(crafted, player, setup.Item.Id) == 1 &&
                Inventory.Balance(crafted, player, "beast-hide") == Inventory.Balance(world, player, "beast-hide") - 1,
                "Crafting did not consume the hide or produce the pouch");
            var before = DemoTravelLoad.For(crafted, crafted.Characters[index]);
            Check(before is { Overloaded: true }, "The fixture did not reach the real travel limit.");
            long carriedWood = Inventory.Balance(crafted, player, "wood");
            Check(ActionValidator.Validate(crafted, deposit with { Quantity = setup.Rules.Capacity + 1 }) is not null &&
                ActionValidator.Validate(crafted, deposit with { ResourceId = setup.Item.Id, Quantity = 1 }) is not null,
                "Pouch allowed oversize or a nested container");
            var stored = engine.ExecutePlayerActivity(deposit);
            Check(stored.Accepted, stored.Reason);
            var saved = WorldCodec.Clone(engine.Snapshot());
            string account = DemoStoragePouchRules.Account(player);
            Check(DemoStoragePouchActions.Stored(saved, player) == 10 && Inventory.Balance(saved, account, "wood") == 10 &&
                Inventory.Balance(saved, player, "wood") == carriedWood - 10 &&
                DemoTravelLoad.For(saved, saved.Characters[index]) == before &&
                Cultivation.Headless.DemoResourceAudit.ResourceReport(saved).Single(item => item.Item == "wood").InPouches == 10,
                "Save duplicated the stored stock, lost weight, or hid it from the resource audit");
            Inventory.BeginFrame(saved);
            Check(DemoTravelLoad.For(saved, saved.Characters[index]) == before, "Indexed travel changed weight");
            Inventory.EndFrame(saved);
            var nearby = map.Regional!.Regions[0].Town.Neighbors().First(cell => map.Tiles.Any(tile =>
                tile.Coord == cell && HexNavigation.Passable(tile)));
            var travel = deposit with { Id = "pouch-overloaded-travel", Kind = ActionKind.Travel, TargetId = nearby.ToString(),
                ResourceId = "travel", Quantity = 1 };
            Check(ActionValidator.Validate(saved, travel)?.Contains("負重", StringComparison.Ordinal) == true,
                "Storing the heaviest goods in an ordinary container bypassed normal travel validation.");
            string path = Path.Combine(Path.GetTempPath(), "demo-pouch-" + Guid.NewGuid().ToString("N") + ".sqlite");
            try
            {
                var store = new Cultivation.Persistence.SqliteWorldStore();
                store.Save(path, saved);
                var loaded = store.Load(path);
                Check(WorldCodec.Digest(loaded) == WorldCodec.Digest(saved) &&
                    DemoStoragePouchActions.Stored(loaded, player) == 10, "SQLite did not preserve the physical pouch stock");
                saved = loaded;
            }
            finally { File.Delete(path); }
            string other = saved.Characters.First(actor => actor.Id != player).Id;
            var sale = deposit with { Id = "pouch-transfer", Kind = ActionKind.Transfer, ResourceId = setup.Item.Id, Quantity = 1, TargetId = other };
            var take = deposit with { Id = "pouch-withdraw", Kind = ActionKind.TakeFromPouch };
            Check(ActionValidator.Validate(saved, sale)?.Contains("最後一個儲物袋") == true && ActionValidator.Validate(saved,
                take with { ActorId = other, Source = DecisionSource.Npc }) is not null,
                "A loaded pouch could be lost or another actor could access it");
            var bad = WorldCodec.Clone(saved);
            int posting = bad.Ledger.FindIndex(entry => entry.ActionId == deposit.Id);
            bad.Ledger[posting] = bad.Ledger[posting] with { To = DemoStoragePouchRules.Account(other) };
            Reject(bad);
            engine = new SimulationEngine(saved);
            var recovered = engine.ExecutePlayerActivity(take);
            Check(recovered.Accepted && DemoStoragePouchActions.Stored(engine.Snapshot(), player) == 0 &&
                Inventory.Balance(engine.Snapshot(), player, "wood") == carriedWood, "Pouch withdrawal did not conserve inventory: " + recovered.Reason);
        }),
        ("QT-F04 frontier dispatch reports real unfunded candidates without adding cargo or transactions", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Frontier order blockers", 73419, role, config);
            var topology = world.HexMap!.Regional!;
            var original = topology.Frontier!.Commerce!;
            var commerce = new DemoFrontierCommerce
            {
                Rules = original.Rules with { Caravans = original.Rules.Caravans! with { LocalReservePerResident = 100 } },
                Points = original.Points
            };
            topology.Frontier.Commerce = commerce;
            var point = commerce.Points[0];
            var town = world.Settlements.Single(settlement =>
                world.HexMap.Sites.Single(site => site.Id == settlement.SiteId).Anchor == topology.Regions[0].Town);
            foreach (string owner in new[] { point.AccountId, town.OrganizationId })
            {
                long funds = Inventory.Balance(world, owner, "spirit-stone");
                if (funds > 0)
                    world.Ledger.Add(new(world.NextSequence++, 0, "budget-test-spend", owner, "consumed", "spirit-stone", funds, "BudgetTestSpend"));
            }
            var industry = commerce.Rules.Industries.Single(item => item.BiomeId == point.BiomeId);
            int ledgerCount = world.Ledger.Count;
            const string period = "budget-test-frontier-order";
            DemoFrontierCaravans.TryDispatch(world, commerce, point, industry, period);
            var report = world.Events.Single(item => item.ActionId == period + ":caravan");
            var fields = report.Detail.Split('|');
            Check(report.Kind == "FrontierCaravanNoFeasibleOrder" && fields[0] == town.Id &&
                fields.Skip(1).Sum(int.Parse) == 2 * industry.Commodities.Length && int.Parse(fields[4]) > 0 &&
                world.Ledger.Count == ledgerCount && commerce.Caravans is null,
                "The no-order diagnostic missed real budget depletion or changed actual commerce");
        }),
        ("QT-E02 an attached village uses real parent construction without creating an independent economy", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "sect-leader");
            var world = PlayableDemoScenario.Create("Attached village", 73419, role, config);
            var map = world.HexMap!;
            var parent = SceneSites.PlayerManagedSite(world)!;
            string owner = parent.OrganizationId!;
            var definition = map.DemoAttachedVillages!.Rules.Building;
            Check(Enum.GetValues<OrganizationKind>().Length == 6 && Enum.GetValues<OrganizationKind>().All(definition.AllowsOrganization),
                "An approved organization category cannot build the dependent site");
            var location = map.Tiles.First(tile => tile.LocalOrganizationId == owner && HexNavigation.Passable(tile) &&
                tile.Coord.DistanceTo(parent.Anchor) <= HexTerritoryState.MaximumDistanceFromOriginalCenter &&
                !map.Buildings.Any(building => building.Coord == tile.Coord));
            foreach (var (item, quantity) in definition.Materials!.Prepend(new("spirit-stone", definition.Cost)))
            {
                long needed = quantity - Inventory.Balance(world, owner, item);
                if (needed > 0) world.Ledger.Add(new(world.NextSequence++, 0, "attached-village-test-funds",
                    "$genesis", owner, item, needed, "Genesis"));
            }
            world.Ledger.Add(new(world.NextSequence++, 0, "attached-work-funds", "$genesis", owner, "spirit-stone", 200, "Genesis"));
            world.Ledger.Add(new(world.NextSequence++, 0, "attached-work-material", "$genesis", owner, "wood", 1000, "Genesis"));
            world.Ledger.Add(new(world.NextSequence++, 0, "attached-storage-test-stock", "$genesis", world.ControlledCharacterId,
                "herb", 45, "Genesis"));
            var layout = map.LocalSites!.Single(item => item.SiteId == parent.Id);
            var planner = new LocalConstruction(world, layout);
            var blueprint = (from cell in layout.Walkable from entry in layout.Walkable
                select new LocalBlueprint("construct-attached-village", definition.Id, location.Coord, entry, [cell]))
                .First(choice => planner.Preview(world, choice) is null);
            var player = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
            var engine = new SimulationEngine(world);
            Check(engine.PublishConstructionOffer(parent.Id, player.Id, new(blueprint, 100)), "The parent could not publish the paid village construction");
            var build = new ActionIntent(blueprint.Id, player.Id, blueprint.Worksite.ToString(), "spirit-stone", definition.Cost,
                0, DecisionSource.Player, ActionKind.ConstructBuilding, MissionId: definition.Id, OrganizationId: owner);
            engine.Submit(build);
            engine.AdvanceTo(DiscreteTime.SecondsPerStep(world) * world.Time!.Rules.TicksPerDay);
            var saved = WorldCodec.Clone(engine.Snapshot());
            var attached = saved.HexMap!.DemoAttachedVillages!.Villages.Single();
            Check(attached.BuildingId == build.Id && attached.ParentOrganizationId == owner && attached.ParentSiteId == parent.Id &&
                attached.Position == location.Coord &&
                saved.Ledger.Count(row => row.ActionId == build.Id && row.Reason == "BuildingConsumed" && row.To == "consumed") == 2 &&
                saved.Settlements.Select(item => item.Id).SequenceEqual(world.Settlements.Select(item => item.Id)) &&
                saved.Organizations.Count == world.Organizations.Count,
                "An attached village bypassed normal building payment, became an independent market or created a synthetic account");
            var stripped = WorldCodec.Clone(saved);
            stripped.HexMap!.DemoAttachedVillages!.Villages.Clear();
            Reject(stripped);
            VerifyHiredAttachedResidence(saved, attached, player);
            saved.HexMap.DemoAttachedVillages = new()
            {
                Rules = saved.HexMap.DemoAttachedVillages.Rules with { PopulationCapacity = 1, RecruitmentSlotsPerPeriod = 1 },
                Villages = [attached]
            };
            int leaderIndex = saved.Characters.FindIndex(actor => actor.Id == player.Id);
            int memberIndex = saved.Characters.FindIndex(actor => actor.Id != player.Id && actor.OrganizationId == owner && actor.Health > 0);
            foreach (int resident in new[] { leaderIndex, memberIndex })
                saved.Characters[resident] = saved.Characters[resident] with
                {
                    HexPosition = attached.Position, DemoLocationId = RegionGeometry.LocalPlace(saved.HexMap, attached.Position)
                };
            var housing = new ActionIntent("move-to-attached-village", player.Id, attached.BuildingId, "housing", 1, 0,
                DecisionSource.Player, ActionKind.ChangeAttachedResidence);
            engine = new(saved);
            var moved = engine.ExecutePlayerActivity(housing);
            Check(moved.Accepted, moved.Reason);
            var housed = WorldCodec.Clone(engine.Snapshot());
            var member = housed.Characters[memberIndex];
            Check(DemoAttachedVillages.Residents(housed, attached) == 1 &&
                StaminaCalculator.InAttachedVillageBed(housed, housed.Characters[leaderIndex]) &&
                ActionValidator.Validate(housed, housing with { Id = "another-tenant", ActorId = member.Id, Source = DecisionSource.Npc }) is not null &&
                housed.Settlements.Sum(item => item.Population) == saved.Settlements.Sum(item => item.Population) &&
                housed.Characters.Count == saved.Characters.Count,
                "Housing duplicated a bed, NPC or independent resident");
            var store = housing with { Id = "store-private-herbs", Kind = ActionKind.StoreAtHome, ResourceId = "herb", Quantity = 2 };
            var notAtHome = WorldCodec.Clone(housed);
            notAtHome.Characters[leaderIndex] = notAtHome.Characters[leaderIndex] with
            {
                HexPosition = attached.Position.Neighbors().First()
            };
            Check(ActionValidator.Validate(notAtHome, store) is not null &&
                ActionValidator.Validate(housed, store with { Quantity = 41 }) is not null,
                "Private storage allowed remote deposits or overfilled capacity");
            long carriedHerbs = Inventory.Balance(housed, player.Id, "herb");
            engine = new(housed);
            var deposit = engine.ExecutePlayerActivity(store);
            Check(deposit.Accepted, deposit.Reason);
            housed = WorldCodec.Clone(engine.Snapshot());
            Check(DemoHomeStorage.Stored(housed, player.Id, attached.BuildingId) == 2 &&
                Inventory.Balance(housed, player.Id, "herb") == carriedHerbs - 2 &&
                Cultivation.Headless.DemoResourceAudit.ResourceReport(housed).Single(item => item.Item == "herb").InPrivateStorage == 2 &&
                ActionValidator.Validate(housed, store with { Id = "visitor-takes-private-stock",
                    Kind = ActionKind.TakeFromHome, ActorId = member.Id, Source = DecisionSource.Npc }) is not null,
                "Stored stock was double-counted, or a second character could take it");
            var directRows = DemoHomeStorage.ItemsAt(housed, player.Id, attached.BuildingId).ToArray();
            Inventory.BeginFrame(housed);
            Check(directRows.SequenceEqual(DemoHomeStorage.ItemsAt(housed, player.Id, attached.BuildingId)) &&
                DemoHomeStorage.Stored(housed, player.Id, attached.BuildingId) == 2,
                "Indexed home storage did not match the carried and stored balances from the ledger");
            Inventory.EndFrame(housed);
            engine = new(housed);
            var leaving = engine.ExecutePlayerActivity(housing with { Id = "leave-attached-village", Quantity = 0 });
            Check(leaving.Accepted && DemoAttachedVillages.Residents(engine.Snapshot(), attached) == 0,
                "Leaving did not release the same physical bed: " + leaving.Reason);
            var returned = engine.ExecutePlayerActivity(store with { Id = "recover-private-herbs", Kind = ActionKind.TakeFromHome });
            Check(returned.Accepted && DemoHomeStorage.Stored(engine.Snapshot(), player.Id, attached.BuildingId) == 0 &&
                Inventory.Balance(engine.Snapshot(), player.Id, "herb") == carriedHerbs,
                "Leaving the residence erased assets or prevented the rightful owner from recovering them: " + returned.Reason);
            var open = engine.Snapshot();
            int policyIndex = open.OrganizationPolicies.FindIndex(policy => policy.OrganizationId == owner);
            var policy = new OrganizationPolicy(owner, OpenApplications: true);
            if (policyIndex < 0) open.OrganizationPolicies.Add(policy);
            else open.OrganizationPolicies[policyIndex] = policy;
            int applicantIndex = open.Characters.FindIndex(actor => actor.Id != player.Id && actor.OrganizationId is null &&
                actor.RegionId == open.Characters[leaderIndex].RegionId && !actor.Hostile && actor.Health > 0 &&
                actor.MonsterKind == MonsterKind.None && DemoBreakthroughActions.Life(open, actor) is { Age: >= 18 and < 60 } &&
                TimeActions.Budget(open, actor.Id).BusyThroughTick <= open.Clock.Tick &&
                !open.Pending.Any(item => item.Intent.ActorId == actor.Id) && !open.Scheduled.Any(item => item.Intent.ActorId == actor.Id) &&
                !open.LifeSystem!.Work.Any(item => item.Intent.ActorId == actor.Id || item.Service?.ClientId == actor.Id));
            Check(applicantIndex >= 0, "No available working-age applicant in the existing local population");
            var applicant = open.Characters[applicantIndex] with
            {
                HexPosition = attached.Position, DemoLocationId = RegionGeometry.LocalPlace(open.HexMap!, attached.Position),
                Stamina = open.Characters[applicantIndex].Stamina! with { Current = open.StaminaRules!.FatigueThreshold }
            };
            open.Characters[applicantIndex] = applicant;
            Check(LifeDecisions.Evaluate(open, applicant, DecisionSource.Npc)
                    .Any(choice => choice.Intent.Kind == ActionKind.ChangeAttachedResidence && choice.Intent.TargetId == attached.BuildingId),
                "An eligible tired visitor at an open village did not consider the actual bed");
            var moveIn = housing with { Id = "unaffiliated-resident", ActorId = applicant.Id, Source = DecisionSource.Npc };
            string? moveError = ActionValidator.Validate(open, moveIn);
            Check(moveError is null, "An eligible resident could not start housing: " + moveError);
            void Submit(SimulationEngine simulation, ActionIntent intent)
            {
                simulation.Submit(intent);
                for (int step = 0; step < 8; step++)
                {
                    var snapshot = simulation.Snapshot();
                    if (snapshot.Time!.ActionRuntime!.Actions.GetValueOrDefault(intent.Id) is { } action && ActionLifecycle.Terminal(action.Phase))
                        break;
                    simulation.Step(false);
                }
            }
            engine = new(open);
            Submit(engine, moveIn);
            var movedIn = engine.Snapshot();
            Check(movedIn.Characters[applicantIndex].Stamina?.HomeLocationId == attached.ResidenceId(),
                "An eligible person could not choose a bed at the open village: " + string.Join(" / ",
                    movedIn.Events.Where(item => item.ActionId == moveIn.Id).Select(item => item.Detail)));
            var invite = new ActionIntent("attached-invitation", player.Id, applicant.Id, "social", 1, 0,
                DecisionSource.Player, ActionKind.InviteRecruit);
            Submit(engine, invite);
            var offered = WorldCodec.Clone(engine.Snapshot());
            Check(offered.SocialOffers.Single(offer => offer.Id == invite.Id).AttachedRecruitment?.VillageId == attached.BuildingId,
                "The normal social offer had no attached settlement provenance");
            var reply = new ActionIntent("attached-accept", applicant.Id, player.Id, "social", 1, 0,
                DecisionSource.Npc, ActionKind.AcceptSocialOffer, SocialOfferId: invite.Id);
            var accepted = new SimulationEngine(offered);
            Submit(accepted, reply);
            var roster = WorldCodec.Clone(accepted.Snapshot());
            Check(roster.SocialOffers.Single(offer => offer.Id == invite.Id).Status == SocialOfferStatus.Accepted &&
                roster.Characters[applicantIndex].OrganizationId == owner && roster.Characters.Count == offered.Characters.Count &&
                roster.Settlements.Sum(town => town.Population) == offered.Settlements.Sum(town => town.Population),
                "The resident's voluntary recruitment spawned or deducted a second person");
            var worksite = roster.HexMap!.Tiles.First(tile => tile.LocalOrganizationId == owner && HexNavigation.Passable(tile) &&
                !roster.HexMap.Buildings.Any(building => building.Coord == tile.Coord));
            var project = roster.HexMap.BuildingDefinitions.Single(item => item.Id == "sect-herbs");
            var local = roster.HexMap.LocalSites!.Single(item => item.SiteId == parent.Id);
            var builder = new LocalConstruction(roster, local);
            var order = (from cell in local.Walkable from entry in local.Walkable
                select new LocalBlueprint("attached-resident-paid-work", project.Id, worksite.Coord, entry, [cell]))
                .First(choice => builder.Preview(roster, choice) is null);
            foreach (int worker in new[] { leaderIndex, applicantIndex })
                roster.Characters[worker] = roster.Characters[worker] with
                {
                    HexPosition = parent.Anchor, DemoLocationId = RegionGeometry.LocalPlace(roster.HexMap, parent.Anchor)
                };
            var hire = new SimulationEngine(roster);
            Check(hire.PublishConstructionOffer(parent.Id, player.Id, new(order, 100)), "The organization could not post paid work for its resident member");
            var work = new ActionIntent(order.Id, applicant.Id, worksite.Coord.ToString(), "spirit-stone", project.Cost, 0,
                DecisionSource.Npc, ActionKind.ConstructBuilding, MissionId: project.Id, OrganizationId: owner);
            hire.Submit(work);
            hire.AdvanceTo(hire.WorldTimeSeconds!.Value + DiscreteTime.SecondsPerStep(roster) * roster.Time!.Rules.TicksPerDay);
            var paid = WorldCodec.Clone(hire.Snapshot());
            Check(paid.HexMap!.Buildings.SingleOrDefault(building => building.Id == order.Id)?.Status == BuildingStatus.Complete &&
                paid.Ledger.Count(entry => entry.ActionId == order.Id && entry.To == applicant.Id && entry.Reason == "ConstructionWagePaid") == 1,
                "An attached village recruit did not receive a real construction wage");
            var declined = new SimulationEngine(offered);
            Submit(declined, reply with { Id = "attached-decline", Kind = ActionKind.DeclineSocialOffer });
            for (long step = 0; step <= offered.SocialRules!.CooldownTicks; step++) declined.Step(false);
            Check(ActionValidator.Validate(declined.Snapshot(), invite with { Id = "repeat-attached-invitation" })
                ?.Contains("名額", StringComparison.Ordinal) == true, "A refused invitation did not consume the same period quota");
        }),
        ("QT-F04 frontier caravan reserves real cargo and coins and settles or returns exactly once after loading", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var initial = PlayableDemoScenario.Create("Frontier caravan", 73419, role, config);
            foreach (var (returnRisk, cargoLossPercent) in new[] { (0, 0), (100, 0), (100, 25), (100, 100) })
            {
                var world = WorldCodec.Clone(initial);
                var frontier = world.HexMap!.Regional!.Frontier!;
                var original = frontier.Commerce!;
                var commerce = new DemoFrontierCommerce
                {
                    Rules = original.Rules with
                    {
                        Caravans = original.Rules.Caravans! with
                        {
                            ReturnRiskPercent = returnRisk, LocalReservePerResident = 20, TransitLossPercent = cargoLossPercent
                        }
                    },
                    Points = original.Points
                };
                frontier.Commerce = commerce;
                var point = commerce.Points.First();
                long step = DiscreteTime.SecondsPerStep(world);
                long dispatchTime = step * world.Time!.Rules.TicksPerDay * commerce.Rules.DaysPerPeriod;
                void Advance(SimulationEngine simulation, long until)
                {
                    for (int i = 0; i < 100 && simulation.WorldTimeSeconds < until; i++) simulation.AdvanceTo(until);
                    Check(simulation.WorldTimeSeconds == until, "The caravan acceptance world did not reach its checkpoint");
                }
                var engine = new SimulationEngine(world);
                Advance(engine, dispatchTime);
                var saved = WorldCodec.Clone(engine.Snapshot());
                var caravan = saved.HexMap!.Regional!.Frontier!.Commerce!.Caravans!
                    .Single(item => item.TradingPointId == point.AccountId);
                var town = saved.Settlements.Single(item => item.Id == caravan.SettlementId);
                string escrow = "$escrow:" + caravan.Id;
                long beforeMoney = Inventory.Balance(saved, point.AccountId, "spirit-stone");
                long beforeGoods = Inventory.Balance(saved, town.OrganizationId, caravan.ItemId);
                long shippingStock = Inventory.Balance(saved, point.AccountId, caravan.ItemId);
                Check(caravan is { Import: true, ItemId: "herb", Status: FrontierCaravanStatus.InTransit } &&
                    beforeMoney == commerce.Rules.OpeningMoney &&
                    Inventory.Balance(saved, escrow, caravan.ItemId) == caravan.Quantity &&
                    Inventory.Balance(saved, escrow, "spirit-stone") == caravan.Money &&
                    saved.Ledger.Count(row => row.ActionId == caravan.Id) == 2 &&
                    caravan.ArrivalTick > caravan.DispatchTick, "Dispatch did not reserve separate goods and funds for a real route");
                engine = new SimulationEngine(saved);
                if (returnRisk == 0)
                {
                    var map = saved.HexMap!;
                    var inward = caravan.Border.Neighbors().First(cell => cell.R == caravan.Border.R - 1 &&
                        map.Tiles.Any(tile => tile.Coord == cell && HexNavigation.Passable(tile)));
                    int playerIndex = saved.Characters.FindIndex(actor => actor.Id == saved.ControlledCharacterId);
                    var player = saved.Characters[playerIndex];
                    saved.Characters[playerIndex] = player with
                        { HexPosition = inward, RegionId = RegionGeometry.At(map, inward)!.Id, DemoLocationId = RegionGeometry.LocalPlace(map, inward) };
                    engine = new SimulationEngine(saved);
                    var journey = engine.ExecutePlayerActivity(new("publish-during-caravan", player.Id, caravan.Border.ToString(),
                        "travel", 1, 0, DecisionSource.Player, ActionKind.Travel));
                    Check(journey.Accepted && engine.Snapshot().HexMap!.Regional!.Frontier!.Commerce!.Points
                        .Single(item => item.AccountId == point.AccountId).PublishedAtSequence is not null,
                        "The normal travel entry did not expose this frontier while its caravan was in transit");
                }
                Advance(engine, caravan.ArrivalTick * step);
                var received = WorldCodec.Clone(engine.Snapshot());
                var closed = received.HexMap!.Regional!.Frontier!.Commerce!.Caravans!.Single(item => item.Id == caravan.Id);
                bool delivered = returnRisk == 0;
                long lostCargo = (caravan.Quantity * cargoLossPercent + 99) / 100;
                int totalPostings = 3 + (caravan.Quantity > lostCargo ? 1 : 0) + (lostCargo > 0 ? 1 : 0);
                Check(closed.Status == (delivered ? FrontierCaravanStatus.Arrived : FrontierCaravanStatus.Returned) &&
                    closed.ReturnReason == (delivered ? null : FrontierCaravanReturnReason.TransitRisk) &&
                    closed.CargoLost == lostCargo &&
                    Inventory.Balance(received, escrow, caravan.ItemId) == 0 && Inventory.Balance(received, escrow, "spirit-stone") == 0 &&
                    Inventory.Balance(received, town.OrganizationId, caravan.ItemId) == beforeGoods + (delivered ? caravan.Quantity : 0) &&
                    Inventory.Balance(received, point.AccountId, caravan.ItemId) == shippingStock + (delivered ? 0 : caravan.Quantity - lostCargo) &&
                    Inventory.Balance(received, point.AccountId, "spirit-stone") == beforeMoney + (delivered ? caravan.Money : 0) &&
                    received.Ledger.Count(row => row.ActionId == caravan.Id) == totalPostings &&
                    received.Ledger.Where(row => row.ActionId == caravan.Id && row.From == escrow && row.To == "consumed")
                        .Sum(row => row.Quantity) == lostCargo, "Caravan arrival or return misrouted actual assets");
                engine = new SimulationEngine(received);
                Advance(engine, (caravan.ArrivalTick + world.Time.Rules.TicksPerDay) * step);
                Check(engine.Snapshot().Ledger.Count(row => row.ActionId == caravan.Id) == totalPostings,
                    "A completed caravan settled again after resuming");
                if (delivered)
                {
                    Advance(engine, 2 * dispatchTime);
                    var physical = WorldCodec.Clone(engine.Snapshot());
                    var next = physical.HexMap!.Regional!.Frontier!.Commerce!.Caravans!
                        .Single(item => item.TradingPointId == point.AccountId && item.Id != caravan.Id);
                    Check(next.Status == FrontierCaravanStatus.InTransit && next.MaterializedDepot is not null &&
                        physical.Ledger.All(row => row.To != point.AccountId || row.Tick != 2 * caravan.DispatchTick ||
                            row.Reason != "FrontierCommodityProduced"),
                        "Traffic did not continue over real tiles, or the materialized point reproduced abstract goods");
                }
            }
        }),
        ("QT-F03 abstract frontier trade owns finite assets and publication stops abstract production", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Frontier commerce", 73419, role, config);
            var topology = world.HexMap!.Regional!;
            var frontier = topology.Frontier!;
            var commerce = frontier.Commerce!;
            frontier.Commerce = new() { Rules = commerce.Rules with { Caravans = null }, Points = commerce.Points };
            var point = commerce.Points.First();
            var industry = commerce.Rules.Industries.Single(rule => rule.BiomeId == point.BiomeId);
            var output = industry.Commodities.First(item => item.Produced > 0);
            var input = industry.Commodities.First(item => item.Produced == 0 && item.Consumed > 0);
            Check(!frontier.Published.ContainsKey(point.Address.ToString()) &&
                Inventory.Balance(world, point.AccountId, "spirit-stone") == commerce.Rules.OpeningMoney &&
                Inventory.Balance(world, point.AccountId, output.ItemId) == output.OpeningStock,
                "A logical area reserved no actual funding or exposed terrain on opening");
            long day = DiscreteTime.SecondsPerStep(world) * (long)world.Time!.Rules.TicksPerDay;
            long firstCycle = day * commerce.Rules.DaysPerPeriod;
            void Advance(SimulationEngine simulation, long target)
            {
                for (int advances = 0; advances < 100 && simulation.WorldTimeSeconds < target; advances++)
                    simulation.AdvanceTo(target);
                Check(simulation.WorldTimeSeconds == target, $"Expected {target} seconds, reached {simulation.WorldTimeSeconds}");
            }
            var engine = new SimulationEngine(world);
            Advance(engine, firstCycle);
            var produced = WorldCodec.Clone(engine.Snapshot());
            long amount = Math.Min(output.Capacity, output.OpeningStock - output.Consumed + output.Produced);
            Check(Inventory.Balance(produced, point.AccountId, output.ItemId) == amount &&
                Inventory.Balance(produced, point.AccountId, input.ItemId) == Math.Max(0, input.OpeningStock - input.Consumed) &&
                produced.HexMap?.Regional?.Frontier?.Commerce?.LastPeriod == 1 &&
                Inventory.Balance(produced, point.AccountId, "spirit-stone") == commerce.Rules.OpeningMoney,
                $"Abstract industry on period {produced.HexMap?.Regional?.Frontier?.Commerce?.LastPeriod}, " +
                $"{output.ItemId}={Inventory.Balance(produced, point.AccountId, output.ItemId)} expected {amount}, " +
                $"{input.ItemId}={Inventory.Balance(produced, point.AccountId, input.ItemId)}, " +
                $"money={Inventory.Balance(produced, point.AccountId, "spirit-stone")}");
            var map = produced.HexMap!;
            int size = frontier.Rules.ChunkSize;
            int southRow = topology.Rules.Height - 1;
            var border = map.Tiles.First(tile => tile.Coord.R == southRow && tile.Coord.Q > point.Address.Q * size &&
                tile.Coord.Q < (point.Address.Q + 1) * size - 1 && HexNavigation.Passable(tile) &&
                map.Tiles.Any(neighbor => neighbor.Coord == new HexCoord(tile.Coord.Q, southRow - 1) && HexNavigation.Passable(neighbor)));
            int playerIndex = produced.Characters.FindIndex(actor => actor.Id == produced.ControlledCharacterId);
            var player = produced.Characters[playerIndex];
            var from = new HexCoord(border.Coord.Q, southRow - 1);
            produced.Characters[playerIndex] = player with
                { HexPosition = from, RegionId = RegionGeometry.At(map, from)!.Id, DemoLocationId = RegionGeometry.LocalPlace(map, from) };
            engine = new SimulationEngine(produced);
            var travel = engine.ExecutePlayerActivity(new("frontier-commerce-edge", player.Id, border.Coord.ToString(),
                "travel", 1, 0, DecisionSource.Player, ActionKind.Travel));
            Check(travel.Accepted, travel.Reason);
            var materialized = WorldCodec.Clone(engine.Snapshot());
            var existing = materialized.HexMap!.Regional!.Frontier!.Commerce!.Points.Single(item => item.AccountId == point.AccountId);
            Check(existing.PublishedAtSequence is not null &&
                materialized.HexMap.Regional.Frontier.Published.ContainsKey(point.Address.ToString()) &&
                Inventory.Balance(materialized, existing.AccountId, output.ItemId) == amount,
                "Actual frontier publication did not preserve original trading assets");
            var resumed = new SimulationEngine(materialized);
            Advance(resumed, 2 * firstCycle);
            var final = resumed.Snapshot();
            Check(Inventory.Balance(final, point.AccountId, output.ItemId) == amount &&
                final.Ledger.Count(row => row.ActionId == point.AccountId + ":opening") == industry.Commodities.Count(item => item.OpeningStock > 0) + 1 &&
                final.HexMap!.Regional!.Frontier!.Commerce!.LastPeriod == 2,
                "Publishing or resuming recreated stock, or abstract production continued after materialization");
            int posting = final.Ledger.FindIndex(row => row.To == point.AccountId && row.Reason == "FrontierCommodityProduced");
            var original = final.Ledger[posting];
            final.Ledger[posting] = original with { Quantity = original.Quantity + 1 };
            Reject(final);
        }),
        ("QT-E01 sustained village decline preserves settled assets, residents and earlier receipts", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Village decline", 73419, role, config);
            var town = world.Settlements.Single(place => place.Id == "settlement:willow");
            var runtime = world.SettlementRules!;
            var achieved = runtime.Levels.Single(level => level.Level == 2);
            world.SettlementRules = runtime with { RankProgression = runtime.RankProgression! with { DeclineDays = 2 } };
            town.Level = achieved.Level;
            town.PopulationCapacity += runtime.HallCapacityPerLevel;
            town.Happiness = 0;
            const string originalUpgrade = "village-decline-prior-upgrade";
            town.RankUpgrades = [new(originalUpgrade, 0, achieved.Level)];
            world.Ledger.Add(new(world.NextSequence++, 0, "village-decline-stock", "$genesis", town.OrganizationId, "wood", achieved.Wood, "Genesis"));
            world.Ledger.Add(new(world.NextSequence++, 0, "village-decline-property", "$genesis", town.OrganizationId, "mineral", 17, "Genesis"));
            world.Ledger.Add(new(world.NextSequence++, 0, originalUpgrade, town.OrganizationId, "consumed", "wood", achieved.Wood, "SettlementUpgrade"));
            world.Ledger.Add(new(world.NextSequence++, 0, originalUpgrade, town.OrganizationId, "consumed", "spirit-stone", achieved.Stones, "SettlementUpgrade"));
            var player = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
            int playerIndex = world.Characters.FindIndex(actor => actor.Id == player.Id);
            var anchor = world.HexMap!.Sites.Single(site => site.Id == town.SiteId).Anchor;
            world.Characters[playerIndex] = player with
            {
                HexPosition = anchor, DemoLocationId = RegionGeometry.LocalPlace(world.HexMap, anchor),
                RegionId = RegionGeometry.At(world.HexMap, anchor)!.Id
            };
            for (int index = 0; index < town.Buildings.Count; index++)
                town.Buildings[index] = town.Buildings[index] with { EmployeeCount = 0 };
            world.DemoVillageRecruitment = new()
            {
                Rules = world.DemoVillageRecruitment!.Rules with { IdleWorkersPerSlot = 1, MaximumSlots = 1 }
            };
            var openingSlots = DemoVillageRecruitment.LocalSlots(world, player.Id, town);
            Check(openingSlots == (0, 3),
                $"The second settlement level did not raise the shared recruitment cap: {openingSlots}, {town.WorkingPopulation}");
            long day = DiscreteTime.SecondsPerStep(world) * (long)world.Time!.Rules.TicksPerDay;
            var engine = new SimulationEngine(world);
            engine.AdvanceTo(day);
            var before = WorldCodec.Clone(engine.Snapshot());
            var stressed = before.Settlements.Single(item => item.Id == town.Id);
            Check(stressed.Level == achieved.Level && stressed.RankObservation?.DecliningDays == 1,
                "A single bad day immediately reduced the village rank");
            engine = new SimulationEngine(before);
            engine.AdvanceTo(2 * day);
            var saved = WorldCodec.Clone(engine.Snapshot());
            var after = saved.Settlements.Single(item => item.Id == town.Id);
            Check(after.Level == runtime.InitialLevel && after.Population == stressed.Population &&
                after.PopulationCapacity == stressed.PopulationCapacity - runtime.HallCapacityPerLevel &&
                after.Territory.SequenceEqual(stressed.Territory) &&
                after.Buildings.Select(item => item.Id).SequenceEqual(stressed.Buildings.Select(item => item.Id)) &&
                Inventory.Balance(saved, town.OrganizationId, "mineral") == 17 &&
                saved.SettlementConsumption.Any(row => row.SettlementId == town.Id && row.SettlementLevel == achieved.Level) &&
                after.RankDeclines?.Single().Level == runtime.InitialLevel &&
                after.RankUpgrades?.Single().ActionId == originalUpgrade &&
                DemoVillageRecruitment.LocalSlots(saved, player.Id, after) == (0, 1),
                "The decline erased assets, evicted residents or invalidated earlier economic records");
        }),
        ("QT-E01 a supplied settlement constructs public housing before earning a rank without claiming land", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Village housing", 73419, role, config);
            var map = world.HexMap!;
            var town = world.Settlements.Single(place => place.Id == "settlement:willow");
            Check(town.Territory.Any(cell => FreshWater.At(map, cell) != FreshWaterLevel.Scarce),
                "The fixed village has no freshwater source in its existing territory");
            var runtime = world.SettlementRules!;
            var next = runtime.Levels.First() with { RequiredPopulation = town.Population };
            world.SettlementRules = runtime with
                { Levels = runtime.Levels.Select(level => level.Level == next.Level ? next : level).ToList() };
            town.Happiness = 80;
            foreach (string item in new[] { "food", "wood" })
                world.Ledger.Add(new(world.NextSequence++, 0, "rank-test-stock", "$genesis", town.OrganizationId, item, 600, "Genesis"));
            world.Ledger.Add(new(world.NextSequence++, 0, "rank-test-funds", "$genesis", town.ResidentsAccountId, "spirit-stone", 600, "Genesis"));
            long day = DiscreteTime.SecondsPerStep(world) * (long)world.Time!.Rules.TicksPerDay;
            var engine = new SimulationEngine(world);
            engine.AdvanceTo(day);
            var built = WorldCodec.Clone(engine.Snapshot());
            var housed = built.Settlements.Single(place => place.Id == town.Id);
            var building = housed.Buildings.Single(item => item.Kind == SettlementBuildingKind.Housing);
            Check(housed.Level == town.Level && housed.PopulationCapacity == town.PopulationCapacity + runtime.HousingCapacity &&
                built.SettlementConstruction.Single(row => row.BuildingId == building.Id) is { Points: 0 } housing &&
                housing.SponsorId == town.OrganizationId && built.Ledger.Count(row => row.ActionId == housing.Id &&
                    row.Reason == "SettlementConstruction") == 2,
                "Public construction skipped its costs, generated influence or immediately upgraded");
            engine = new SimulationEngine(built);
            engine.AdvanceTo(day * runtime.RankProgression!.UpgradeDays);
            var upgraded = WorldCodec.Clone(engine.Snapshot());
            var current = upgraded.Settlements.Single(place => place.Id == town.Id);
            Check(current.Level == next.Level && current.Territory.SequenceEqual(town.Territory) &&
                current.PopulationCapacity == housed.PopulationCapacity + runtime.HallCapacityPerLevel &&
                current.RankUpgrades!.Single() is { } transition && upgraded.Ledger.Count(row => row.ActionId == transition.ActionId &&
                    row.Reason == "SettlementUpgrade") == 2 &&
                upgraded.SettlementConstruction.Count(row => row.SettlementId == town.Id && row.Kind == SettlementBuildingKind.Housing) == 1,
                "Rank conditions did not hold continuously, funds were duplicated, or land was granted by level");
            current.RankUpgrades!.Clear();
            Reject(upgraded);
        }),
        ("QT-E01 settlement happiness changes funded birth progress while legacy growth uses the prior formula", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Population and happiness", 73419, role, config);
            var town = world.Settlements.First();
            town.Happiness = 90;
            foreach (string item in new[] { "food", "wood" })
                world.Ledger.Add(new(world.NextSequence++, 0, "birth-growth-stock", "$genesis", town.OrganizationId, item, 100, "Genesis"));
            world.Ledger.Add(new(world.NextSequence++, 0, "birth-growth-funds", "$genesis", town.ResidentsAccountId, "spirit-stone", 100, "Genesis"));
            var legacy = WorldCodec.Clone(world);
            legacy.SettlementDailyEconomy = legacy.SettlementDailyEconomy! with
                { Happiness = legacy.SettlementDailyEconomy.Happiness! with { MaximumGrowthAdjustment = 0 } };
            long day = DiscreteTime.SecondsPerStep(world) * (long)world.Time!.Rules.TicksPerDay;
            SettlementPopulationReceipt Advance(WorldState initial)
            {
                var engine = new SimulationEngine(initial);
                engine.AdvanceTo(day);
                return WorldCodec.Clone(engine.Snapshot()).SettlementPopulationGrowth.Single(row => row.SettlementId == town.Id);
            }
            var original = Advance(legacy);
            var happy = Advance(world);
            decimal factor = 1 + 0.8m * world.SettlementDailyEconomy!.Happiness!.MaximumGrowthAdjustment;
            Check(original.HappinessAtOpening is null && original.Delta > 0 &&
                happy.HappinessAtOpening == 90 && happy.ConsumedGroups == original.ConsumedGroups &&
                happy.SettlementWater == original.SettlementWater && happy.Delta == decimal.Floor(original.Delta * factor) &&
                happy.Delta > original.Delta, "The birth progression ignored happiness, overrode real supplies or changed older calculations");
        }),
        ("QT-E01 daily settlement happiness uses real supplies and funded work and continues without resetting", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Settlement happiness", 73419, role, config);
            var town = world.Settlements.First();
            var rules = world.SettlementDailyEconomy!.Happiness!;
            long seconds = DiscreteTime.SecondsPerStep(world) * (long)world.Time!.Rules.TicksPerDay;
            var engine = new SimulationEngine(world);
            engine.AdvanceTo(seconds);
            var first = WorldCodec.Clone(engine.Snapshot());
            var observed = first.Settlements.Single(place => place.Id == town.Id);
            var sample = observed.LastHappiness!;
            var food = first.SettlementConsumption.Single(row => row.SettlementId == town.Id && row.Tick == sample.Tick &&
                row.ResourceId == "food");
            long ration = first.SettlementDailyEconomy!.Consumption.Single(rule => rule.ResourceId == "food").UnitsPerResident;
            int paidWorkers = first.SettlementDays.Where(row => row.SettlementId == town.Id && row.Tick == sample.Tick &&
                row.Wages > 0).Sum(row => row.Employees);
            Check(sample.Tick == world.Time.Rules.TicksPerDay && sample.Previous == town.Happiness &&
                sample.Food == Math.Min(1, food.Quantity / ((decimal)food.Population * ration)) &&
                sample.Wages == Math.Min(1, paidWorkers / (decimal)observed.WorkingPopulation) &&
                Math.Abs(observed.Happiness - sample.Previous) <= rules.MaximumDailyChange && observed.Happiness != sample.Previous,
                "The daily quality-of-life update ignored actual resident supplies, payroll, or the configured limit");
            var legacy = WorldCodec.Clone(world);
            legacy.SettlementDailyEconomy = legacy.SettlementDailyEconomy! with { Happiness = null };
            var historical = new SimulationEngine(legacy);
            historical.AdvanceTo(seconds);
            Check(historical.Snapshot().Settlements.All(place => place.LastHappiness is null),
                "An older stored world acquired a new happiness rule");
            var resumed = new SimulationEngine(first);
            resumed.AdvanceTo(seconds * 2);
            var second = resumed.Snapshot();
            var continued = second.Settlements.Single(place => place.Id == town.Id);
            Check(continued.LastHappiness is { } next && next.Tick == 2 * sample.Tick && next.Previous == observed.Happiness,
                "A full day after loading did not continue from the previous actual happiness");
            continued.Happiness = continued.Happiness == 0 ? 1 : 0;
            Reject(second);
        }),
        ("QT-F03 village sales tax moves actual proceeds to the village without changing old purchase-only snapshots", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "sect-leader");
            var world = PlayableDemoScenario.Create("Village sales tax", 73419, role, config);
            var map = world.HexMap!;
            var townHex = map.Regional!.Regions[0].Town;
            var town = world.Settlements.Single(place => map.Sites.Any(site => site.Id == place.SiteId && site.Anchor == townHex));
            int actorIndex = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var actor = world.Characters[actorIndex];
            world.Characters[actorIndex] = actor with { HexPosition = townHex, DemoLocationId = "town" };
            const int quantity = 20;
            world.Ledger.Add(new(world.NextSequence++, 0, "sale-tax-test-stock", "$genesis", actor.Id, "wood", quantity, "Genesis"));
            var offer = new ActionIntent("taxed-sale", actor.Id, town.Id, "wood", quantity, 0, DecisionSource.Player, ActionKind.SettlementSell);
            long gross = quantity * world.SettlementRules!.Prices.Single(item => item.Item == "wood").Buy;
            long expectedTax = gross / 10;
            Check(expectedTax > 0 && SettlementShopTaxes.TradeQuote(world, offer) == (gross, expectedTax),
                "A sale did not use the shop's buying price or published local rate");
            var legacy = WorldCodec.Clone(world);
            legacy.SettlementRules = legacy.SettlementRules! with { ShopTax = legacy.SettlementRules.ShopTax! with { TaxSales = false } };
            Check(SettlementShopTaxes.TradeQuote(WorldCodec.Clone(legacy), offer) is null,
                "A purchase-only snapshot began charging for sales");
            long sellerCash = Inventory.Balance(world, actor.Id, "spirit-stone");
            long villageCash = Inventory.Balance(world, town.OrganizationId, "spirit-stone");
            var engine = new SimulationEngine(world);
            var accepted = engine.ExecutePlayerActivity(offer);
            Check(accepted.Accepted, accepted.Reason);
            for (int step = 0; step < 8 && !engine.Snapshot().Ledger.Any(row => row.ActionId == offer.Id && row.Reason == SettlementShopTaxes.PaymentReason); step++)
                engine.Step();
            var saved = WorldCodec.Clone(engine.Snapshot());
            var savedTown = saved.Settlements.Single(item => item.Id == town.Id);
            var receipt = savedTown.ShopTaxReceipts!.Single(item => item.ActionId == offer.Id);
            Check(receipt.SellerId == actor.Id && receipt.BuyerId == town.OrganizationId && receipt.Tax == expectedTax &&
                Inventory.Balance(saved, actor.Id, "spirit-stone") == sellerCash + gross - expectedTax &&
                Inventory.Balance(saved, town.OrganizationId, "spirit-stone") == villageCash - gross + expectedTax &&
                saved.Ledger.Count(row => row.ActionId == offer.Id && row.From == actor.Id && row.To == town.OrganizationId &&
                    row.Reason == SettlementShopTaxes.PaymentReason && row.Quantity == expectedTax) == 1,
                "The sale changed total cash or remitted tax from the wrong account");
            Check(!new SimulationEngine(saved).ExecutePlayerActivity(offer).Accepted, "The saved sale settled twice");
            savedTown.ShopTaxReceipts!.Clear();
            Reject(saved);
        }),
        ("QT-F03 village purchase tax is paid by the actual buyer and preserves limited local influence relief", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "sect-leader");
            var world = PlayableDemoScenario.Create("村落交易稅", 73419, role, config);
            var map = world.HexMap!;
            var town = world.Settlements.First(place => map.Sites.Any(site => site.Id == place.SiteId && site.Anchor == map.Regional!.Regions[0].Town));
            int actorIndex = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var actor = world.Characters[actorIndex];
            world.Characters[actorIndex] = actor with { HexPosition = map.Regional!.Regions[0].Town, DemoLocationId = "town" };
            void Stock(string owner, string item, long quantity) => world.Ledger.Add(new(world.NextSequence++, 0,
                "trade-tax-test-stock", "$genesis", owner, item, quantity, "Genesis"));
            Stock(actor.Id, "spirit-stone", 100);
            Stock(actor.OrganizationId!, "wood", 20);
            Stock(town.OrganizationId, "wood", 20);
            var purchase = new ActionIntent("taxed-purchase", actor.Id, town.Id, "wood", 20, 0, DecisionSource.Player, ActionKind.SettlementBuy);
            Check(SettlementShopTaxes.PurchaseQuote(world, purchase) == (60L, 6L), "The full village tax did not use the actual order subtotal");
            var old = WorldCodec.Clone(world);
            old.SettlementRules = old.SettlementRules! with { ShopTax = null };
            Check(SettlementShopTaxes.PurchaseQuote(old, purchase) is null, "An old save inherited a new purchase tax");
            var support = purchase with { Id = "local-trade-tax-influence", Kind = ActionKind.SupportSettlement, Quantity = 20,
                OrganizationId = actor.OrganizationId };
            town.AutonomousInfluence = 0;
            var engine = new SimulationEngine(world);
            var contribution = engine.ExecutePlayerActivity(support);
            Check(contribution.Accepted, contribution.Reason);
            var before = engine.Snapshot();
            Check(SettlementShopTaxes.PurchaseQuote(before, purchase) == (60L, 3L), "Full influence erased tax or earned no limited relief");
            long buyerCash = Inventory.Balance(before, actor.Id, "spirit-stone");
            long villageCash = Inventory.Balance(before, town.OrganizationId, "spirit-stone");
            engine.SavePlayerStrategy(actor.Id, AutonomousPriority.Preset(),
                [new(InventoryGoalHorizon.Long, "spirit-stone", buyerCash - 60)]);
            before = engine.Snapshot();
            Check(ActionValidator.ValidateDecision(before, purchase, before.Characters.ToDictionary(item => item.Id), null)?
                .Contains("錢財", StringComparison.Ordinal) == true && ActionValidator.Validate(before, purchase) is null,
                "The autonomous purchaser ignored the tax when protecting money, or manual purchase was blocked");
            var executed = engine.ExecutePlayerActivity(purchase);
            Check(executed.Accepted, executed.Reason);
            for (int step = 0; step < 8 && !engine.Snapshot().Ledger.Any(row => row.ActionId == purchase.Id && row.Reason == SettlementShopTaxes.PaymentReason); step++)
                engine.Step();
            var after = WorldCodec.Deserialize(WorldCodec.Serialize(engine.Snapshot()));
            var receipt = after.Settlements.Single(item => item.Id == town.Id).ShopTaxReceipts!.Single(item => item.ActionId == purchase.Id);
            Check(receipt.Tax == 3 && receipt.Influence == receipt.TotalInfluence &&
                Inventory.Balance(after, actor.Id, "spirit-stone") == buyerCash - 63 &&
                Inventory.Balance(after, town.OrganizationId, "spirit-stone") == villageCash + 63 &&
                after.Ledger.Count(row => row.ActionId == purchase.Id && row.From == actor.Id &&
                    row.To == town.OrganizationId && row.Reason == SettlementShopTaxes.PaymentReason && row.Quantity == 3) == 1,
                "The village tax was destroyed, duplicated or charged to the wrong account");
            var loaded = new SimulationEngine(after);
            Check(!loaded.ExecutePlayerActivity(purchase).Accepted && WorldCodec.Digest(loaded.Snapshot()) == WorldCodec.Digest(after),
                "Renewed a settled tax after loading the save");
            after.Settlements.Single(item => item.Id == town.Id).ShopTaxReceipts!.Clear();
            Reject(after);
        }),
        ("QT-E04 settlement influence uses exact local thresholds and persistent autonomy", () =>
        {
            var world = Create();
            var original = world.Settlements.Single();
            var old = WorldCodec.Deserialize(WorldCodec.Serialize(world)).Settlements.Single();
            var defaultShare = SettlementInfluenceShare.Read(old).Single();
            Check(defaultShare.Fraction == 1 && !defaultShare.MeetsPolicyThreshold && !defaultShare.MeetsControlThreshold,
                "Uninitialized village lost its autonomy");

            original.Influence["sect"] = 80;
            original.AutonomousInfluence = 20;
            var restored = WorldCodec.Deserialize(WorldCodec.Serialize(world));
            var village = restored.Settlements.Single();
            var shares = SettlementInfluenceShare.Read(village).ToArray();
            var sect = shares.Single(share => share.OrganizationId == "sect");
            Check(shares.Sum(share => share.Fraction) == 1 && sect.MeetsPolicyThreshold && !sect.MeetsControlThreshold,
                "Exact 80 percent or persisted autonomy was lost");
            village.AutonomousInfluence++;
            Check(!SettlementInfluenceShare.Read(village).Single(share => share.OrganizationId == "sect").MeetsPolicyThreshold,
                "Below 80 percent reached the policy threshold");
            village.AutonomousInfluence = long.MaxValue;
            village.Influence["sect"] = long.MaxValue;
            Check(SettlementInfluenceShare.Read(village).All(share => share.Fraction == 0.5m),
                "Settlement influence total overflowed");
            village.AutonomousInfluence = 0;
            Check(SettlementInfluenceShare.Read(village).Single(share => share.OrganizationId == "sect").MeetsControlThreshold,
                "Sole contributor missed the 100 percent threshold");
            village.AutonomousInfluence = -1;
            Reject(restored);
        }),
        ("Settlement rules load eight buildings and enforce resource terrain", () =>
        {
            var rules = SettlementIntegrity.ReadRules(GameConfiguration.Find());
            var farm = rules.Single(r => r.Kind == SettlementBuildingKind.Farm);
            var forest = rules.Single(r => r.Kind == SettlementBuildingKind.Forestry);
            var mine = rules.Single(r => r.Kind == SettlementBuildingKind.Mine);
            Check(SettlementPlacement.Allows(farm, new(new(0,0))), "Plains farm rejected");
            Check(!SettlementPlacement.Allows(farm, new(new(0,0), Forest: true)), "Farm allowed in forest");
            Check(SettlementPlacement.Allows(forest, new(new(0,0), Forest: true)), "Forestry rejected");
            Check(!SettlementPlacement.Allows(forest, new(new(0,0))), "Forestry allowed without forest");
            Check(SettlementPlacement.Allows(mine, new(new(0,0), Mountain: true)), "Mountain mine rejected");
            Check(!SettlementPlacement.Allows(mine, new(new(0,0))), "Mine allowed on plains");
            rules.Add(rules[0]);
            try { SettlementIntegrity.ValidateRules(rules); } catch (InvalidDataException) { return; }
            throw new Exception("Duplicate building definition accepted");
        }),
        ("Settlement workforce cannot exceed building caps or available residents", () =>
        {
            var w = Create(); WorldIntegrity.Validate(w);
            var s = w.Settlements[0]; var b = s.Buildings[0];
            s.Buildings[0] = b with { EmployeeCount = b.EmployeeLimit + 1 }; Reject(w);
            s.Buildings[0] = b; s.WorkingPopulation = 1; Reject(w);
            s.WorkingPopulation = 6; s.Population = s.PopulationCapacity + 1; Reject(w);
        }),
        ("Settlement snapshots preserve state and do not create duplicate asset storage", () =>
        {
            var w = Create(); var clone = WorldCodec.Clone(w); WorldIntegrity.Validate(clone);
            Check(WorldCodec.Digest(w) == WorldCodec.Digest(clone), "Settlement round trip changed data");
            Check(Inventory.Balance(w, "sect", "spirit-stone") == Inventory.Balance(clone, "sect", "spirit-stone"), "Ledger changed");
            clone.Settlements[0].Buildings.Clear();
            Check(w.Settlements[0].Buildings.Count == 1, "Settlement snapshot leaked mutation");
            var old = HexWorldScenario.Create(); var loaded = WorldCodec.Deserialize(WorldCodec.Serialize(old));
            Check(loaded.Settlements.Count == 0 && loaded.SettlementBuildingRules is null, "Old world silently enabled settlements");
        }),
        ("Settlement buildings reject forbidden terrain territory and duplicate accounts", () =>
        {
            var w = Create(); var s = w.Settlements[0]; var b = s.Buildings[0];
            s.Buildings[0] = b with { Kind = SettlementBuildingKind.Mine }; Reject(w);
            s.Buildings[0] = b with { Position = new(999,999) }; Reject(w);
            s.Buildings[0] = b; w.Settlements.Add(s); Reject(w);
        })
    };
}
