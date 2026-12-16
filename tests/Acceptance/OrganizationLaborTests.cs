using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

internal static class OrganizationLaborTests
{
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    private static WorldState Fixture()
    {
        var w=SettlementOrganizationScenario.Create();w.LaborAutonomy=null;w.OrganizationDevelopment=null;
        foreach(var(item,amount)in new[]{("wood",1000L),("food",1000L),("spirit-stone",50000L)})
            w.Ledger.Add(new(w.NextSequence++,0,"labor-fixture:"+item,"$genesis","sect",item,amount,"Genesis"));
        return w;
    }
    private static ActionIntent Intent(WorldState w,ActionKind kind,string resource="recruit",long quantity=1,string? org="sect",HexCoord? pos=null)=>
        new("labor-test:"+w.NextSequence,w.ControlledCharacterId,w.Settlements.Single().Id,resource,quantity,0,DecisionSource.Player,kind,
            OrganizationId:org,SettlementBuildPosition:pos);
    private static WorldState Act(SimulationEngine e,ActionKind kind,string resource="recruit",long quantity=1,string? org="sect",HexCoord? pos=null)
    {
        var i=Intent(e.Snapshot(),kind,resource,quantity,org,pos);var error=ActionValidator.Validate(e.Snapshot(),i);
        Check(error is null,"Action rejected: "+kind+":"+error);e.Submit(i);e.Step();e.Step();return e.Snapshot();
    }
    private static void Site(SimulationEngine e)=>Act(e,ActionKind.CreateOrganizationSite,"Headquarters");
    private static string Build(SimulationEngine e,SettlementBuildingKind kind)
    {
        var w=e.Snapshot();var rule=w.SettlementBuildingRules!.Single(r=>r.Kind==kind);
        var tile=w.HexMap!.Tiles.First(t=>w.Settlements.Single().Territory.Contains(t.Coord)&&SettlementPlacement.Allows(rule,t));
        return Act(e,ActionKind.BuildSettlement,kind.ToString(),pos:tile.Coord).Settlements.Single().Buildings.Last().Id;
    }
    private static void AdvanceTo(SimulationEngine e,long tick){while(e.Snapshot().Clock.Tick<tick)e.Step();}
    public static IEnumerable<(string Name,Action Body)> Cases=>new (string,Action)[]{
        ("QT-E02 a funded employer hires one idle adult from the actual village without duplicating population", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "sect-leader");
            var world = PlayableDemoScenario.Create("村民受僱驗收", 73419, role, config);
            var map = world.HexMap!;
            var town = world.Settlements.Single(settlement => map.Sites.Single(site => site.Id == settlement.SiteId).Anchor ==
                map.Regional!.Regions[0].Town);
            var anchor = map.Sites.Single(site => site.Id == town.SiteId).Anchor;
            string player = world.ControlledCharacterId;
            int playerIndex = world.Characters.FindIndex(actor => actor.Id == player);
            var leader = world.Characters[playerIndex];
            string organization = leader.OrganizationId!;
            world.Characters[playerIndex] = leader with { HexPosition = anchor, DemoLocationId = "town" };
            var farm = town.Buildings.First(building => building.EmployeeCount > 1);
            town.Buildings[town.Buildings.IndexOf(farm)] = farm with { EmployeeCount = farm.EmployeeCount - 2 };
            world.Ledger.Add(new(world.NextSequence++, 0, "hire-funds", "$genesis", organization, "spirit-stone", 5000, "Genesis"));
            world.Ledger.Add(new(world.NextSequence++, 0, "hire-wood", "$genesis", organization, "wood", 2000, "Genesis"));
            world.Ledger.Add(new(world.NextSequence++, 0, "hire-household", "$genesis", town.ResidentsAccountId, "spirit-stone",
                town.Population * 10L, "Genesis"));
            var engine = new SimulationEngine(world);
            ActionIntent Order(ActionKind kind, string item, long quantity = 1, HexCoord? position = null) =>
                new($"demo-labor-{kind}:{engine.Snapshot().NextSequence}", player, town.Id, item, quantity, 0,
                    DecisionSource.Player, kind, OrganizationId: organization, SettlementBuildPosition: position);
            void Execute(ActionIntent intent)
            {
                var result = engine.ExecutePlayerActivity(intent);
                Check(result.Accepted, $"{intent.Kind}: {result.Reason}");
            }
            var site = Order(ActionKind.CreateOrganizationSite, "Branch");
            Check(ActionValidator.Validate(engine.Snapshot(), site) is not null, "A leader without settlement authority could create a site");
            long support = 1 + 4 * (town.AutonomousInfluence + town.Influence.Values.Sum()) / world.SettlementRules!.MaterialInfluence;
            Execute(Order(ActionKind.SupportSettlement, "wood", support));
            Execute(Order(ActionKind.CreateOrganizationSite, "Branch"));
            var definition = world.SettlementBuildingRules!.Single(rule => rule.Kind == SettlementBuildingKind.Dormitory);
            var plot = map.Tiles.First(tile => (tile.LocalOrganizationId is null || tile.LocalOrganizationId == town.OrganizationId) &&
                town.Territory.Contains(tile.Coord) &&
                SettlementPlacement.Allows(definition, tile));
            Execute(Order(ActionKind.BuildSettlement, "Dormitory", position: plot.Coord));
            var forestry = world.SettlementBuildingRules!.Single(rule => rule.Kind == SettlementBuildingKind.Forestry);
            var forest = map.Tiles.First(tile => (tile.LocalOrganizationId is null || tile.LocalOrganizationId == town.OrganizationId) &&
                town.Territory.Contains(tile.Coord) && SettlementPlacement.Allows(forestry, tile));
            var buildForestry = Order(ActionKind.BuildSettlement, "Forestry", position: forest.Coord);
            Execute(buildForestry);
            string workplace = "settlement-building:" + buildForestry.Id;

            var before = engine.Snapshot();
            var beforeTown = before.Settlements.Single(settlement => settlement.Id == town.Id);
            var hire = Order(ActionKind.RecruitOrganizationLabor, "recruit");
            var allEmployed = WorldCodec.Clone(before);
            var employed = allEmployed.Settlements.Single(settlement => settlement.Id == town.Id);
            employed.WorkingPopulation = employed.Buildings.Sum(building => building.EmployeeCount);
            Check(ActionValidator.Validate(allEmployed, hire)?.Contains("閒置", StringComparison.Ordinal) == true,
                "An employer could hire the last already-employed villager");
            var underfunded = WorldCodec.Clone(before);
            var laborRules = underfunded.OrganizationLaborRules!;
            long shortfall = Inventory.Balance(underfunded, organization, "spirit-stone") -
                (laborRules.RecruitmentCost + laborRules.DailySalary * 10 - 1);
            Check(shortfall > 0, "The fixture has no payroll reserve to reduce.");
            underfunded.Ledger.Add(new(underfunded.NextSequence++, underfunded.Clock.Tick, "fixture-payroll-shortfall",
                organization, "consumed", "spirit-stone", shortfall, "FixtureTransfer"));
            Check(ActionValidator.Validate(underfunded, hire)?.Contains("10 日", StringComparison.Ordinal) == true,
                "An employer hired without the ten-day wage budget");
            Execute(hire);
            var after = engine.Snapshot();
            var hired = after.LaborRecruitments.Single(item => item.Id == hire.Id);
            var actualTown = after.Settlements.Single(settlement => settlement.Id == town.Id);
            var payroll = after.OrganizationLabor.Single(item => item.OrganizationId == organization);
            Check(hired.Source is { } source && source.PopulationBefore == beforeTown.Population &&
                source.HouseholdMoney == Inventory.Balance(before, town.ResidentsAccountId, "spirit-stone") / beforeTown.Population &&
                actualTown.Population == beforeTown.Population - 1 && actualTown.WorkingPopulation == beforeTown.WorkingPopulation - 1 &&
                after.Characters.Count == before.Characters.Count && payroll.Count == 1 &&
                Inventory.Balance(after, payroll.PayrollAccountId, "spirit-stone") == source.HouseholdMoney,
                "Real hiring did not transfer exactly one idle adult and their household funds");
            Check(ActionValidator.Validate(after, Order(ActionKind.SetOrganizationLabor, workplace, 2)) is not null,
                "One hired villager passed a two-person assignment");
            Execute(Order(ActionKind.SetOrganizationLabor, workplace));
            after = engine.Snapshot();

            string path = Path.Combine(Path.GetTempPath(), $"demo-labor-source-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = new SqliteWorldStore();
                store.Save(path, after);
                engine = new SimulationEngine(store.Load(path));
                long day = after.Time!.Rules.TicksPerDay * DiscreteTime.SecondsPerStep(after);
                engine.AdvanceTo(3 * day);
                var paid = engine.Snapshot();
                var wages = paid.LaborPayroll.Where(row => row.OrganizationId == organization).ToArray();
                Check(wages.Length == 3 && wages.All(item => item is { Count: 1, Paid: true }) &&
                    Inventory.Balance(paid, payroll.PayrollAccountId, "spirit-stone") ==
                    hired.Source!.HouseholdMoney + after.OrganizationLaborRules!.DailySalary * 3,
                    "Reloaded household worker was not paid exactly once");
                var receipts = paid.SettlementDays.Where(row => row.BuildingId == workplace).ToArray();
                Check(receipts.Length == 2 && receipts.All(row => row.Laborers == 1 && row.OwnerId == organization &&
                    row.Employees == 1 && row.WorkerHours == 0 && row.Wages == 0 && row.Output == "wood" &&
                    row.Quantity + row.TaxQuantity == row.GrossQuantity) &&
                    receipts.Sum(row => row.TaxQuantity) == (long)decimal.Floor(receipts.Sum(row => row.GrossQuantity) *
                        paid.SettlementTaxRules!.ProductionRate),
                    "The verified paid worker did not produce or settle a deterministic resource tax: " +
                    string.Join(", ", receipts.Select(row => $"{row.Tick}:{row.Employees}/{row.Laborers}:{row.GrossQuantity}/{row.TaxQuantity}")));
                var unfunded = store.Load(path);
                long cash = Inventory.Balance(unfunded, organization, "spirit-stone");
                unfunded.Ledger.Add(new(unfunded.NextSequence++, unfunded.Clock.Tick, "fixture-stop-worker-payroll",
                    organization, "consumed", "spirit-stone", cash, "FixtureTransfer"));
                var stopped = new SimulationEngine(unfunded);
                stopped.AdvanceTo(3 * day);
                var unpaid = stopped.Snapshot();
                Check(unpaid.LaborPayroll.Any(row => row.OrganizationId == organization && !row.Paid) &&
                    !unpaid.SettlementDays.Any(row => row.BuildingId == workplace),
                    "An unpaid worker produced resources or village tax.");
                paid.LaborRecruitments[0] = hired with { Source = null };
                bool rejected = false;
                try { WorldIntegrity.Validate(paid); }
                catch (InvalidDataException) { rejected = true; }
                Check(rejected, "Removing a demographic source receipt passed integrity validation.");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }),
        ("S05 villages share recruitment slots and only accepted offers move population into NPCs", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "sect-leader");
            var world = PlayableDemoScenario.Create("聚落共同招募", 73419, role);
            var player = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
            string sect = player.OrganizationId!;
            var map = world.HexMap!;
            var settlement = world.Settlements.First(town => map.Sites.Any(site => site.Id == town.SiteId && site.Anchor == map.Regional!.Regions[0].Town));
            var site = map.Sites.Single(item => item.Id == settlement.SiteId);
            const string rival = "s05-guest-rival";
            int rivalIndex = world.Characters.FindIndex(actor => !actor.Hostile && actor.OrganizationId is null &&
                actor.DemoRole is null && actor.TestProfession == TestProfession.None);
            var visitingLeader = world.Characters[rivalIndex] with
            {
                OrganizationId = rival, Position = OrganizationPosition.Leader, HexPosition = site.Anchor,
                DemoLocationId = RegionGeometry.LocalPlace(map, site.Anchor), RegionId = player.RegionId
            };
            world.Characters[rivalIndex] = visitingLeader;
            world.Organizations.Add(new(rival, "訪客組織", visitingLeader.Id, RegionId: player.RegionId));
            foreach (string org in new[] { sect, rival })
                world.Ledger.Add(new(world.NextSequence++, 0, "s05-demo-offer-funds:" + org, "$genesis", org, "spirit-stone", 60, "Genesis"));
            world.Ledger.Add(new(world.NextSequence++, 0, "s05-existing-household-funds", "$genesis",
                settlement.ResidentsAccountId, "spirit-stone", 200, "Genesis"));
            var invite = new ActionIntent("s05-demo-invite", player.Id, settlement.Id, "recruit", 1, 0,
                DecisionSource.Player, ActionKind.RecruitOrganizationMember, OrganizationId: sect);
            Check(ActionValidator.Validate(world, invite) is not null &&
                DemoVillageRecruitment.LocalCandidateAge(world, player.Id, settlement.Id) is null,
                "A distant leader could recruit or look up a candidate");
            int index = world.Characters.FindIndex(actor => actor.Id == player.Id);
            world.Characters[index] = player with { HexPosition = site.Anchor, DemoLocationId = RegionGeometry.LocalPlace(map, site.Anchor) };
            var staffedBuilding = settlement.Buildings.First(building => building.EmployeeCount > 1);
            settlement.Buildings[settlement.Buildings.IndexOf(staffedBuilding)] = staffedBuilding with { EmployeeCount = staffedBuilding.EmployeeCount - 2 };
            var untrained = WorldCodec.Clone(world);
            untrained.Characters[index] = untrained.Characters[index] with { LifeSkills = new() };
            untrained.Characters[index].MortalCultivation!.BaseAttributes[MortalAttribute.Sensitivity] = 0;
            var untrainedEstimate = DemoVillageRecruitment.LocalCandidateAge(untrained, player.Id, settlement.Id);
            var perception = WorldCodec.Clone(untrained);
            perception.Characters[index].MortalCultivation!.BaseAttributes[MortalAttribute.Sensitivity] = 100;
            string beforeAssessment = WorldCodec.Digest(perception);
            var perceptiveEstimate = DemoVillageRecruitment.LocalCandidateAge(perception, player.Id, settlement.Id);
            var learned = WorldCodec.Clone(untrained);
            learned.Characters[index] = learned.Characters[index] with
            {
                LifeSkills = new(MedicineExperience: learned.LifeSkillRules!.ExperiencePerLevel)
            };
            Check(untrainedEstimate is { } untrainedAge && untrainedAge.MinimumAge < untrainedAge.MaximumAge &&
                perceptiveEstimate is { } preciseAge && preciseAge.MinimumAge == preciseAge.MaximumAge &&
                preciseAge.MinimumAge >= untrainedAge.MinimumAge && preciseAge.MaximumAge <= untrainedAge.MaximumAge &&
                DemoVillageRecruitment.LocalCandidateAge(learned, player.Id, settlement.Id) == perceptiveEstimate &&
                DemoVillageRecruitment.LocalCandidateAge(WorldCodec.Clone(perception), player.Id, settlement.Id) == perceptiveEstimate &&
                WorldCodec.Digest(perception) == beforeAssessment,
                "Candidate age detail did not depend on local perception or medical training, or preview changed the world");
            string previewPath = Path.Combine(Path.GetTempPath(), $"s05-candidate-preview-{Guid.NewGuid():N}.sqlite");
            try
            {
                var previewStore = WorldStores.ForPath(previewPath);
                previewStore.Save(previewPath, perception);
                var remembered = previewStore.Load(previewPath);
                Check(DemoVillageRecruitment.LocalCandidateAge(remembered, player.Id, settlement.Id) == perceptiveEstimate,
                    "The saved recruitment window produced a different candidate after loading");
            }
            finally { if (File.Exists(previewPath)) File.Delete(previewPath); }
            var alternate = invite with { Id = "s05-rival", ActorId = visitingLeader.Id, Source = DecisionSource.Npc, OrganizationId = rival };
            Check(ActionValidator.Validate(world, alternate) is null, "The second visiting leader did not qualify for the shared quota");
            var legacy = WorldCodec.Clone(world);
            legacy.DemoVillageRecruitment = null;
            legacy.MemberRecruitmentRules = null;
            legacy.OrganizationLaborRules = null;
            legacy.SettlementTaxRules = null;
            Check(ActionValidator.Validate(new SimulationEngine(legacy).Snapshot(), invite) is not null,
                "An older Demo began using new village recruitment rules");

            var weighted = WorldCodec.Clone(world);
            var weightedVillage = weighted.Settlements.Single(town => town.Id == settlement.Id);
            weighted.DemoVillageRecruitment = new()
            {
                Rules = weighted.DemoVillageRecruitment!.Rules with { MaximumSlots = 3, IdleWorkersPerSlot = 1, BaseConsentPercent = 1 }
            };
            var staffed = weightedVillage.Buildings.First(building => building.EmployeeCount > 0);
            weightedVillage.Buildings[weightedVillage.Buildings.IndexOf(staffed)] = staffed with { EmployeeCount = 0 };
            long point = weighted.SettlementRules!.MaterialInfluence;
            weightedVillage.AutonomousInfluence = point;
            weighted.Ledger.Add(new(weighted.NextSequence++, 0, "influence-village-wood", "$genesis", sect, "wood", 2, "Genesis"));
            var weightedEngine = new SimulationEngine(weighted);
            var support = invite with { Id = "recruitment-prior-support", Kind = ActionKind.SupportSettlement, ResourceId = "wood", Quantity = 2 };
            Check(ActionValidator.Validate(weightedEngine.Snapshot(), support) is null, "The organization could not legitimately earn village influence");
            weightedEngine.Submit(support);
            for (int step = 0; step < 8 && !weightedEngine.Snapshot().SettlementInfluence.Any(row => row.Id == support.Id); step++)
                weightedEngine.Step();
            var weightedState = weightedEngine.Snapshot();
            var local = weightedState.Settlements.Single(item => item.Id == settlement.Id);
            Check(DemoVillageRecruitment.LocalSlots(weightedState, player.Id, local) == (0, 3) &&
                DemoVillageRecruitment.LocalAvailableSlots(weightedState, player.Id, local) == 3 &&
                DemoVillageRecruitment.LocalAvailableSlots(weightedState, visitingLeader.Id, local) == 1,
                "A visiting organization received reserved slots or village autonomy lost its common slot");
            var historical = WorldCodec.Clone(weightedState);
            historical.DemoVillageRecruitment = new()
            {
                Rules = historical.DemoVillageRecruitment!.Rules with { AllocateByInfluence = false }
            };
            Check(DemoVillageRecruitment.LocalAvailableSlots(historical, visitingLeader.Id, local) is null &&
                DemoVillageRecruitment.LocalSlots(historical, visitingLeader.Id, local) == (0, 3),
                "Legacy recruitment reinterpreted its original common pool");
            var exact = new VillageRecruitmentQuota(3, [new(null, long.MaxValue), new(sect, long.MaxValue), new(rival, long.MaxValue)]);
            Check(exact.TryUse(sect) && exact.TryUse(sect) && !exact.TryUse(sect) && exact.TryUse(rival) && !exact.TryUse(rival),
                "Large influence totals overflowed or duplicated the common pool");
            var visitingOrder = alternate with { Id = "visiting-leader-uses-common-quota" };
            Check(ActionValidator.Validate(weightedState, visitingOrder) is null,
                "Visiting leader unavailable: " + ActionValidator.Validate(weightedState, visitingOrder));
            weightedEngine.Submit(visitingOrder);
            for (int step = 0; step < 8 && !weightedEngine.Snapshot().DemoVillageRecruitment!.Attempts.Any(); step++)
                weightedEngine.Step();
            var usedCommon = WorldCodec.Deserialize(WorldCodec.Serialize(weightedEngine.Snapshot()));
            var usedVillage = usedCommon.Settlements.Single(item => item.Id == settlement.Id);
            Check(usedCommon.DemoVillageRecruitment!.Attempts.Count == 1, "Expected first visitor attempt: " +
                string.Join(", ", usedCommon.Events.Where(item => item.ActionId == visitingOrder.Id).Select(item => item.Detail)));
            var savedAttempt = usedCommon.DemoVillageRecruitment!.Attempts.Single();
            Check(savedAttempt.OrganizationId == rival && savedAttempt.OpeningInfluence?.Length == 2 &&
                savedAttempt.OpeningSettlementLevel == weightedVillage.Level &&
                DemoVillageRecruitment.LocalAvailableSlots(usedCommon, visitingLeader.Id, usedVillage) == 0 &&
                DemoVillageRecruitment.LocalAvailableSlots(usedCommon, player.Id, usedVillage) == 2 &&
                OrganizationLaborActions.Validate(usedCommon, alternate)?.Contains("招募配額", StringComparison.Ordinal) == true,
                "The visiting leader could reuse a common slot or take a different organization's reserves");
            usedVillage.AutonomousInfluence = point * 500;
            WorldIntegrity.Validate(usedCommon);
            var restoredQuota = new SimulationEngine(usedCommon);
            Check(restoredQuota.ExecutePlayerActivity(invite with { Id = "leader-uses-reserved-slot" }).Accepted &&
                restoredQuota.Snapshot().DemoVillageRecruitment!.Attempts.Count == 2,
                "A mid-window influence change removed an already allocated slot or duplicated an attempt");

            foreach (var branch in new[] { false, true })
            {
                var fixture = WorldCodec.Clone(world);
                fixture.DemoVillageRecruitment = new()
                {
                    Rules = fixture.DemoVillageRecruitment!.Rules with { MaximumSlots = 1, BaseConsentPercent = branch ? 99 : 1 }
                };
                var engine = new SimulationEngine(fixture);
                long beforeFee = Inventory.Balance(fixture, sect, "spirit-stone");
                long beforeHousehold = Inventory.Balance(fixture, settlement.ResidentsAccountId, "spirit-stone");
                var order = engine.ExecutePlayerActivity(invite);
                Check(order.Accepted, $"Normal recruitment could not be offered: {order}");
                var after = engine.Snapshot();
                var attempt = after.DemoVillageRecruitment!.Attempts.Single();
                var inspected = after.Settlements.Single(town => town.Id == settlement.Id);
                Check(attempt.Accepted == branch && attempt.Age == perceptiveEstimate!.Value.MinimumAge &&
                    after.Characters.Count == world.Characters.Count + (branch ? 1 : 0) &&
                    inspected.Population == settlement.Population - (branch ? 1 : 0) &&
                    inspected.WorkingPopulation == settlement.WorkingPopulation - (branch ? 1 : 0) &&
                    Inventory.Balance(after, sect, "spirit-stone") == beforeFee - (branch ? 30 : 0),
                    "Candidate outcome changed the wrong population, individual roster or treasury");
                Check(DemoVillageRecruitment.LocalSlots(after, visitingLeader.Id, inspected) == (1, 1) &&
                    OrganizationLaborActions.Validate(after, alternate)?.Contains("共同招募名額", StringComparison.Ordinal) == true &&
                    ActionValidator.Validate(after, alternate) is not null,
                    "A second organization reused the village slot");
                if (branch)
                {
                    var recruitment = after.MemberRecruitments.Single();
                    var member = after.Characters.Single(actor => actor.Id == recruitment.MemberId);
                    Check(member.OrganizationId == sect && member.HexPosition == site.Anchor &&
                        DemoBreakthroughActions.Life(after, member)?.Age == attempt.Age,
                        "The new member did not carry the actual resident age and local placement");
                    Check(member.DemoAppearanceId is not null && member.DemoAppearanceId == DemoNpcAppearance.Select(after, member.Id),
                        "The named resident did not receive its independent saved appearance");
                    long carried = recruitment.Stock["spirit-stone"];
                    Check(carried > 0 && carried <= beforeHousehold / settlement.Population &&
                        Inventory.Balance(after, settlement.ResidentsAccountId, "spirit-stone") == beforeHousehold - carried &&
                        after.Ledger.All(entry => entry.ActionId != invite.Id || entry.From != "$recruitment"),
                        "The recruitment created free property or took more than an actual household share");
                }
                else Check(after.Ledger.All(entry => entry.ActionId != invite.Id), "A refusal paid the fee or moved household stock");

                string file = Path.Combine(Path.GetTempPath(), $"s05-village-recruit-{Guid.NewGuid():N}.sqlite");
                try
                {
                    var store = WorldStores.ForPath(file);
                    store.Save(file, after);
                    var resumed = new SimulationEngine(store.Load(file));
                    Check(!resumed.ExecutePlayerActivity(invite).Accepted &&
                        WorldCodec.Digest(after) == WorldCodec.Digest(resumed.Snapshot()), "Reload or repeat consumed an additional slot");
                    long nextDay = 2 * world.Time!.Rules.TicksPerDay * DiscreteTime.SecondsPerStep(world);
                    engine.AdvanceTo(nextDay);
                    resumed.AdvanceTo(nextDay);
                    Check(WorldCodec.Digest(resumed.Snapshot()) == WorldCodec.Digest(engine.Snapshot()),
                        "Recruitment diverged from population settlement after read-back");
                }
                finally { if (File.Exists(file)) File.Delete(file); }
            }

            var autonomous = WorldCodec.Clone(world);
            autonomous.DemoVillageRecruitment = new()
            {
                Rules = autonomous.DemoVillageRecruitment!.Rules with { BaseConsentPercent = 99, MaximumSlots = 1 }
            };
            Check(OrganizationLaborDecisions.Choose(autonomous, visitingLeader) is null,
                "An NPC invited residents with applications closed");
            autonomous.OrganizationPolicies.Add(new(rival, OpenApplications: true, MaximumMembers: 4));
            Check(OrganizationLaborDecisions.Choose(autonomous, visitingLeader) is null,
                "An NPC tried to spend funds reserved by its recruitment policy");
            autonomous.Ledger.Add(new(autonomous.NextSequence++, 0, "s05-autonomous-reserve", "$genesis",
                rival, "spirit-stone", 60, "Genesis"));
            var planned = OrganizationLaborDecisions.Choose(autonomous, visitingLeader);
            Check(planned is { Kind: ActionKind.RecruitOrganizationMember, Source: DecisionSource.Npc } &&
                planned.TargetId == settlement.Id && planned.OrganizationId == rival,
                "An eligible local leader did not choose the shared village recruitment");
            var remoteLeader = visitingLeader with { HexPosition = map.Regional!.Regions[0].Resource, DemoLocationId = "grove" };
            Check(OrganizationLaborDecisions.Choose(autonomous, remoteLeader) is null,
                "An NPC recruited at a village it had not reached");
            var traveling = WorldCodec.Clone(autonomous);
            var village = traveling.HexMap!.Sites.Single(place => place.Id == settlement.SiteId);
            var neighbor = traveling.HexMap.Tiles.First(tile => tile.Coord.IsAdjacentTo(village.Anchor) &&
                HexNavigation.Passable(tile) && RegionGeometry.At(traveling.HexMap, tile.Coord)?.Id == visitingLeader.RegionId);
            int visitingIndex = traveling.Characters.FindIndex(actor => actor.Id == visitingLeader.Id);
            traveling.Characters[visitingIndex] = visitingLeader with
            {
                HexPosition = neighbor.Coord, DemoLocationId = RegionGeometry.LocalPlace(traveling.HexMap, neighbor.Coord)
            };
            var visiting = traveling.Characters[visitingIndex];
            var journey = OrganizationLaborDecisions.Choose(traveling, visiting);
            Check(journey is { Kind: ActionKind.Travel, Source: DecisionSource.Npc } && journey.TargetId == village.Anchor.ToString(),
                "An eligible leader did not choose the observed local village");
            var old = WorldCodec.Clone(traveling);
            var original = old.DemoVillageRecruitment!.Rules;
            old.DemoVillageRecruitment = new()
            {
                Rules = original with { NpcPlanning = original.NpcPlanning! with { VisitKnownSettlements = false } }
            };
            Check(OrganizationLaborDecisions.Choose(old, visiting) is null,
                "An older recruitment policy gained visits");
            traveling.Time!.EventDecisions!.Ready.Clear();
            EventDecisions.Request(traveling, visiting.Id, DecisionTrigger.Startup);
            var visitor = new SimulationEngine(traveling);
            visitor.AdvanceTo(DiscreteTime.SecondsPerStep(traveling) * 12, autonomous: true);
            var visited = visitor.Snapshot();
            var arrival = visited.Events.Single(item => item.Kind == "HexArrived" && item.Detail == $"{visiting.Id}:{village.Anchor}");
            var invitation = visited.DemoVillageRecruitment!.Attempts.Single(attempt => attempt.RecruiterId == visiting.Id);
            Check(invitation.Accepted && arrival.Sequence < invitation.Sequence && invitation.SettlementId == settlement.Id &&
                Inventory.Balance(visited, rival, "spirit-stone") >= 60,
                "NPC recruitment did not wait for arrival or failed to preserve the reserve");
            autonomous.Time!.EventDecisions!.Ready.Clear();
            EventDecisions.Request(autonomous, visitingLeader.Id, DecisionTrigger.Startup);
            var simulated = new SimulationEngine(autonomous);
            simulated.AdvanceTo(DiscreteTime.SecondsPerStep(autonomous) * 3, autonomous: true);
            var resolved = simulated.Snapshot();
            Check(resolved.DemoVillageRecruitment!.Attempts.Any(attempt => attempt.OrganizationId == rival && attempt.Accepted) &&
                resolved.MemberRecruitments.Any(receipt => receipt.OrganizationId == rival) &&
                Inventory.Balance(resolved, rival, "spirit-stone") >= 60,
                "Normal NPC scheduling did not settle the authorized recruitment and preserve its reserve");
        }),
        ("R3 recruited member receives one startup request and deterministic first evaluation after snapshot",()=>{
            var w=EventFixture();var e=new SimulationEngine(w);Site(e);Build(e,SettlementBuildingKind.SeniorDormitory);
            w=e.Snapshot();w.Time!.EventDecisions!.Ready.Clear();e=new(w);
            w=Act(e,ActionKind.RecruitOrganizationMember);string id=w.MemberRecruitments.Single().MemberId;
            var mode=w.Time!.EventDecisions!;
            Check(mode.Ready.ContainsKey(id)&&mode.Ready[id].Reasons.SetEquals(new[]{DecisionTrigger.Startup}),"New member has no startup request");
            Check(mode.Ready.Keys.All(actor=>actor==id||actor==w.ControlledCharacterId),"Recruitment woke unrelated actors");
            Check(w.Time.Budgets.Any(b=>b.ActorId==id)&&Inventory.Balance(w,id,"spirit-stone")>0,"Startup precedes initialization");
            var resumed=new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(w)));
            long target=w.Time.DiscreteEvents!.WorldTime;
            e.AdvanceTo(target,true);resumed.AdvanceTo(target,true);var after=e.Snapshot();
            Check(after.Time!.EventDecisions!.Traces.TryGetValue(id,out var trace)&&trace.Reasons.Contains(DecisionTrigger.Startup),"New actor was not evaluated");
            Check(WorldCodec.Digest(after)==WorldCodec.Digest(resumed.Snapshot()),"Recruitment startup continuation differs");
            WorldIntegrity.Validate(after);
        }),
        ("Recruited member starts in the hiring settlement region regardless of template origin",()=>{
            var w=Fixture();
            var rules=w.MemberRecruitmentRules!;
            w.MemberRecruitmentRules=rules with {Template=rules.Template with {RegionId="template-origin"}};
            var engine=new SimulationEngine(w);
            Site(engine);Build(engine,SettlementBuildingKind.SeniorDormitory);
            var after=Act(engine,ActionKind.RecruitOrganizationMember);
            var member=after.Characters.Single(c=>c.Id==after.MemberRecruitments.Single().MemberId);
            var site=after.HexMap!.Sites.Single(t=>t.Id==after.Settlements.Single().SiteId);
            Check(member.HexPosition==site.Anchor && member.RegionId==after.Characters.Single(c=>c.Id==after.ControlledCharacterId).RegionId,
                "Recruit inherited template region instead of physical hiring location");
            WorldIntegrity.Validate(WorldCodec.Deserialize(WorldCodec.Serialize(after)));
        }),
        ("R3 abstract labor recruitment creates no actor or startup request",()=>{
            var e=new SimulationEngine(EventFixture());Site(e);Build(e,SettlementBuildingKind.Dormitory);
            var w=e.Snapshot();int count=w.Characters.Count;w.Time!.EventDecisions!.Ready.Clear();e=new(w);
            w=Act(e,ActionKind.RecruitOrganizationLabor);
            Check(w.Characters.Count==count&&OrganizationCapacity.LaborCount(w,"sect")==1,"Abstract labor created character");
            Check(w.Time!.EventDecisions!.Ready.Keys.All(id=>id==w.ControlledCharacterId)&&!w.Time.EventDecisions.Ready.Values.Any(r=>r.Reasons.Contains(DecisionTrigger.Startup)),"Abstract labor created startup wake");
            WorldIntegrity.Validate(w);
        }),
        ("Population investment consumes one batch, awards influence and deterministic growth with save continuation",()=>{
            var w=Fixture();w.PopulationInvestmentRules=w.PopulationInvestmentRules! with{SuccessProbability=1};
            var e=new SimulationEngine(w);long food=Inventory.Balance(w,"sect","food");int before=w.Settlements.Single().Population;
            w=Act(e,ActionKind.InvestSettlementPopulation,"population");
            Check(w.Settlements.Single().Population==before+1&&w.Settlements.Single().WorkingPopulation==before+1,"Investment did not add resident and worker");
            Check(Inventory.Balance(w,"sect","food")==food-10&&w.Settlements.Single().Influence["sect"]==20,"Cost or influence differs");
            var resumed=new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(w)));
            for(int t=0;t<32;t++){e.Step();resumed.Step();}
            Check(WorldCodec.Digest(e.Snapshot())==WorldCodec.Digest(resumed.Snapshot()),"Investment/day growth save divergence");
        }),
        ("Failed population investment pays materials and influence but full housing rejects without spending",()=>{
            var w=Fixture();w.PopulationInvestmentRules=w.PopulationInvestmentRules! with{SuccessProbability=0};
            var e=new SimulationEngine(w);int before=w.Settlements.Single().Population;
            w=Act(e,ActionKind.InvestSettlementPopulation,"population");Check(w.Settlements.Single().Population==before&&w.PopulationInvestments.Single().AddedPopulation==0,"Failed roll increased population");
            w=Fixture();w.Settlements.Single().Population=w.Settlements.Single().PopulationCapacity;w.Settlements.Single().WorkingPopulation=w.Settlements.Single().Population;
            Check(ActionValidator.Validate(w,Intent(w,ActionKind.InvestSettlementPopulation,"population")) is not null,"Housing limit bypassed");
        }),
        ("Dormitory upgrades enforce abstract labor capacity and recruitment consumes finite organization money",()=>{
            var e=new SimulationEngine(Fixture());Site(e);var dorm=Build(e,SettlementBuildingKind.Dormitory);var w=e.Snapshot();
            Check(OrganizationCapacity.LaborLimit(w,"sect")==20,"Initial dorm capacity incorrect");
            w=Act(e,ActionKind.UpgradeSettlementBuilding,dorm,org:null);Check(OrganizationCapacity.LaborLimit(w,"sect")==30,"Dorm upgrade capacity incorrect");
            int actors=w.Characters.Count,population=w.Settlements.Single().Population;long cash=Inventory.Balance(w,"sect","spirit-stone");
            w=Act(e,ActionKind.RecruitOrganizationLabor);Check(OrganizationCapacity.LaborCount(w,"sect")==1&&w.Characters.Count==actors&&w.Settlements.Single().Population==population,"Labor incorrectly created NPC or resident");
            Check(Inventory.Balance(w,"sect","spirit-stone")==cash-w.OrganizationLaborRules!.RecruitmentCost,"Labor recruitment cost missing");
        }),
        ("QT-F03 hiring preserves ten days of combined payroll and honors a higher reserve", () =>
        {
            var engine = new SimulationEngine(Fixture());
            Site(engine);
            Build(engine, SettlementBuildingKind.Dormitory);
            var hired = Act(engine, ActionKind.RecruitOrganizationLabor);
            var policy = GameConfiguration.Find().Read<LaborAutonomyRules>("organizations/labor-autonomy.json");
            var rules = hired.OrganizationLaborRules!;
            long minimum = rules.RecruitmentCost + 2 * rules.DailySalary * 10;
            long cash = Inventory.Balance(hired, "sect", "spirit-stone");
            hired.LaborAutonomy = policy with { SalaryReserveDays = 10 };
            hired.Ledger.Add(new(hired.NextSequence++, hired.Clock.Tick, "payroll-fixture-budget", "sect", "consumed",
                "spirit-stone", cash - minimum, "TestFixtureDrain"));

            var below = WorldCodec.Clone(hired);
            below.Ledger.Add(new(below.NextSequence++, below.Clock.Tick, "payroll-fixture-one-short", "sect", "consumed",
                "spirit-stone", 1, "TestFixtureDrain"));
            Check(ActionValidator.Validate(below, Intent(below, ActionKind.RecruitOrganizationLabor)) is not null,
                "A second hire spent part of the first worker's payroll");
            var higher = WorldCodec.Clone(hired);
            higher.LaborAutonomy = policy with { SalaryReserveDays = 11 };
            Check(ActionValidator.Validate(higher, Intent(higher, ActionKind.RecruitOrganizationLabor)) is not null,
                "A higher configured payroll reserve was ignored");
            var funded = Act(new SimulationEngine(hired), ActionKind.RecruitOrganizationLabor);
            Check(OrganizationCapacity.LaborCount(funded, "sect") == 2 &&
                Inventory.Balance(funded, "sect", "spirit-stone") == 2 * rules.DailySalary * 10,
                "Hiring did not retain the exact aggregate salary budget");
        }),
        ("Labor replaces residents without duplicate wages and idle labor still receives daily salary",()=>{
            var e=new SimulationEngine(Fixture());Site(e);Build(e,SettlementBuildingKind.Dormitory);string farm=Build(e,SettlementBuildingKind.Farm);
            Act(e,ActionKind.RecruitOrganizationLabor);Act(e,ActionKind.RecruitOrganizationLabor);
            Act(e,ActionKind.SetSettlementEmployees,farm,1,null);Act(e,ActionKind.SetOrganizationLabor,farm,1);
            AdvanceTo(e,30);var w=e.Snapshot();var day=w.SettlementDays.Single(d=>d.BuildingId==farm);
            Check(day.Employees==2&&day.Laborers==1&&day.Wages==w.SettlementRules!.DailyWage&&day.GrossQuantity==2*w.SettlementRules.DailyOutput(SettlementBuildingKind.Farm),"Output or resident wage double counted");
            Check(w.LaborPayroll.Single().Required==10&&w.LaborPayroll.Single().Paid,"Idle labor salary not paid");
            var resumed=new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(w)));e.Step();resumed.Step();Check(WorldCodec.Digest(e.Snapshot())==WorldCodec.Digest(resumed.Snapshot()),"Labor save continuation mismatch");
        }),
        ("Recruiting a fixed ordinary member transfers fee and supplies an audited random starting stock",()=>{
            var e=new SimulationEngine(Fixture());Site(e);Build(e,SettlementBuildingKind.SeniorDormitory);var w=e.Snapshot();
            Check(OrganizationCapacity.MemberLimit(w,"sect")==15,"Senior dorm member capacity wrong");
            w=Act(e,ActionKind.RecruitOrganizationMember);var receipt=w.MemberRecruitments.Single();var member=w.Characters.Single(c=>c.Id==receipt.MemberId);
            Check(member.Position==OrganizationPosition.Member&&member.TestProfession==TestProfession.None&&member.BaseAttack==w.MemberRecruitmentRules!.Template.BaseAttack&&member.Health==w.MemberRecruitmentRules.Template.Health,"Fixed ordinary template not used");
            Check(Inventory.Balance(w,member.Id,"spirit-stone")==1000+receipt.Stock["spirit-stone"]&&receipt.Stock["spirit-stone"] is >=1 and <=100,"Recruitment fee or money roll missing");
            Check(receipt.Stock["herb"] is >=0 and <=5&&receipt.Stock["ointment"] is >=0 and <=2&&receipt.Stock["beast-hide"] is >=0 and <=3,"Starting supplies out of range");
            Check(ActionValidator.Validate(w,Intent(w,ActionKind.RecruitOrganizationLabor)) is not null,"Labor recruited without dormitory");
        }),
        ("Labor and member capacity reject over-recruitment and unpaid labor cannot produce",()=>{
            var e=new SimulationEngine(Fixture());Site(e);Build(e,SettlementBuildingKind.Dormitory);string farm=Build(e,SettlementBuildingKind.Farm);
            for(int n=0;n<20;n++)Act(e,ActionKind.RecruitOrganizationLabor);
            var w=e.Snapshot();Check(ActionValidator.Validate(w,Intent(w,ActionKind.RecruitOrganizationLabor)) is not null,"Labor capacity bypassed");
            Check(ActionValidator.Validate(w,Intent(w,ActionKind.RecruitOrganizationMember)) is not null,"Existing over-capacity roster admitted new members");
            Act(e,ActionKind.SetOrganizationLabor,farm,1);w=e.Snapshot();
            long cash=Inventory.Balance(w,"sect","spirit-stone");
            w.Ledger.Add(new(w.NextSequence++,w.Clock.Tick,"labor-test-empty-treasury","sect","consumed","spirit-stone",cash,"TestFixtureDrain"));
            e=new(w);long target=(w.Clock.Tick/w.Time!.Rules.TicksPerDay+1)*w.Time.Rules.TicksPerDay;AdvanceTo(e,target);w=e.Snapshot();
            Check(!w.LaborPayroll.Last().Paid&&!w.SettlementDays.Any(d=>d.BuildingId==farm&&d.Tick==target),"Unpaid labor produced resources");
            Check(OrganizationCapacity.LaborCount(w,"sect")==20,"Unpaid labor silently dismissed");
        }),
        ("Recruitment issuance cannot be forged and legacy human resource rules remain disabled",()=>{
            var w=Fixture();w.OrganizationLaborRules=null;w.MemberRecruitmentRules=null;
            Check(ActionValidator.Validate(w,Intent(w,ActionKind.RecruitOrganizationLabor)) is not null,"Legacy snapshot gained labor actions");
            w=Fixture();w.Ledger.Add(new(w.NextSequence++,0,"forged-recruitment","$recruitment",w.ControlledCharacterId,"spirit-stone",1,"RecruitInitialStock"));
            try{_ = new SimulationEngine(w);}catch(InvalidDataException){return;}
            throw new Exception("Forged recruitment stock accepted");
        }),
        ("Autonomous resident organization builds dormitories recruits and assigns labor within configured targets",()=>{
            var e=new SimulationEngine(SettlementOrganizationScenario.Create());for(int day=1;day<=45;day++)e.StepValidatedBatch(day*30,30,validateEveryTick:false);
            var w=e.Snapshot();string org=w.SettlementOrganizationDemo!.Organization.Id;var auto=w.LaborAutonomy!;
            Check(OrganizationCapacity.LaborCount(w,org)==auto.TargetLaborers&&OrganizationCapacity.Assigned(w,org)==auto.TargetLaborers,"Autonomous labor target not achieved");
            Check(w.Characters.Count(c=>c.OrganizationId==org)==auto.TargetMembers,"Autonomous member target not achieved");
            Check(w.MemberRecruitments.All(r=>w.Events.Any(ev=>ev.ActionId.Contains(r.MemberId,StringComparison.Ordinal)||w.Plans.Any(p=>p.ActorId==r.MemberId))||w.Memories.Any(m=>m.ActorId==r.MemberId)),"New member did not enter autonomous scheduling");
        })
    };
    private static WorldState EventFixture()
    {
        var w=Fixture();var config=GameConfiguration.Find();
        var driven=config.Read<ActionDrivenRules>("time/action-driven.json");
        w.Time!.ActionDriven=driven;
        w.Time.Rules=w.Time.Rules with {TicksPerDay=driven.MinutesPerDay!.Value/driven.MinutesPerActionPoint!.Value};
        DiscreteTime.EnableFresh(w);ActionLifecycle.EnableFresh(w);EventDecisions.EnableFresh(w);
        return w;
    }
}
