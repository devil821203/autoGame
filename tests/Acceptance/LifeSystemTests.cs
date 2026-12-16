using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

internal static class LifeSystemTests
{
    static void Check(bool ok,string msg){if(!ok)throw new InvalidOperationException(msg);}
    static WorldState World(){var w=LifeSkillScenario.Create();w.PlayerAutoSchedule=false;return w;}
    static ActionIntent I(string id,ActionKind kind,string item,string target="player",string actor="player")=>new(id,actor,target,item,1,0,actor=="player"?DecisionSource.Player:DecisionSource.Npc,kind);
    static void Steps(SimulationEngine e,int n){for(int k=0;k<n;k++)e.Step(false);}
    static void Begin(SimulationEngine e,ActionIntent i){e.Submit(i);var r=e.Step(false);Check(r.Single(x=>x.IntentId==i.Id).Accepted,"Rejected "+i.Kind+": "+r.Single(x=>x.IntentId==i.Id).Reason);}
    static void Stock(WorldState w,string owner,string item,long qty)=>w.Ledger.Add(new(w.NextSequence++,0,"test-stock:"+w.NextSequence,"$genesis",owner,item,qty,"Genesis"));
    public static IEnumerable<(string Name,Action Body)> Cases=>new (string,Action)[]{
        ("QT-D03 a village clinic uses policy authority and the actual public account for care", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "sect-leader");
            var world = PlayableDemoScenario.Create("聚落公共醫館", 73419, role, config);
            var map = world.HexMap!;
            var firstRegion = map.Regional!.Regions[0];
            var town = world.Settlements.Single(settlement => map.Sites.Single(site => site.Id == settlement.SiteId).Anchor == firstRegion.Town);
            int patientIndex = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var patient = world.Characters[patientIndex];
            string sponsor = patient.OrganizationId!;
            world.Characters[patientIndex] = patient with { HexPosition = firstRegion.Town, DemoLocationId = "town" };
            town.AutonomousInfluence = 1;
            Stock(world, sponsor, "wood", 30);
            Stock(world, town.OrganizationId, "wood", 100);
            Stock(world, town.OrganizationId, "spirit-stone", 300);
            Stock(world, patient.Id, "spirit-stone", 100);
            string physician = world.Characters.First(actor => actor.TestProfession == TestProfession.Physician &&
                actor.RegionId == firstRegion.Id).Id;
            Stock(world, physician, "herb", 20);
            var support = new ActionIntent("village-clinic-support", patient.Id, town.Id, "wood", 10, 0,
                DecisionSource.Player, ActionKind.SupportSettlement, OrganizationId: sponsor);
            var project = new ActionIntent("village-clinic-build", patient.Id, town.Id, SettlementBuildingKind.Clinic.ToString(), 1, 0,
                DecisionSource.Player, ActionKind.BuildSettlement, OrganizationId: town.OrganizationId, SettlementBuildPosition: firstRegion.Town);
            Check(ActionValidator.Validate(world, project)?.Contains("政策權", StringComparison.Ordinal) == true,
                "A private visitor could spend the public treasury without local policy authority");
            var engine = new SimulationEngine(world);
            var supported = engine.ExecutePlayerActivity(support);
            Check(supported.Accepted, supported.Reason);
            var authorized = engine.Snapshot();
            long privateFunds = Inventory.Balance(authorized, sponsor, "spirit-stone");
            var built = engine.ExecutePlayerActivity(project);
            Check(built.Accepted, built.Reason);
            var operating = WorldCodec.Clone(engine.Snapshot());
            var build = operating.SettlementConstruction.Single(item => item.Id == project.Id);
            Check(build.SponsorId == town.OrganizationId && build.Points == 0 &&
                Inventory.Balance(operating, sponsor, "spirit-stone") == privateFunds &&
                operating.Ledger.Count(entry => entry.ActionId == project.Id && entry.From == town.OrganizationId &&
                    entry.Reason == "SettlementConstruction") == 2, "Public construction drew private funds or granted new control");
            int providerIndex = operating.Characters.FindIndex(actor => actor.Id == physician);
            var provider = operating.Characters[providerIndex] with
            {
                HexPosition = firstRegion.Town, DemoLocationId = "town"
            };
            operating.Characters[providerIndex] = provider;
            operating.Characters[patientIndex] = operating.Characters[patientIndex] with { Health = 65 };
            Check(DemoClinicActions.AtPhysician(operating, provider)?.SettlementId == town.Id,
                "An actual village physician could not operate the funded public clinic");
            const ServiceMaterialSource source = ServiceMaterialSource.Provider;
            var request = new ActionIntent("public-clinic-care", patient.Id, provider.Id, "medical", 1, 0, DecisionSource.Player,
                ActionKind.RequestLifeService, LimitPrice: PaidLifeServices.Quote(operating, "medical", source), ServiceMaterials: source)
                { ClinicId = build.BuildingId };
            engine = new(operating);
            var treated = engine.ExecutePlayerActivity(request);
            Check(treated.Accepted, treated.Reason);
            var receipt = WorldCodec.Clone(engine.Snapshot());
            Check(receipt.PaidServiceReceipts.Single(item => item.ActionId == request.Id).Success &&
                receipt.Ledger.Count(entry => entry.ActionId == request.Id && entry.From == town.OrganizationId &&
                    entry.Reason == DemoClinicActions.OperatingReason) == 1,
                "Public care did not use genuine town operating supplies exactly once");
        }),
        ("QT-D03 funded clinic admits a real physician, uses supplies and refunds interrupted patient contracts", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "sect-leader");
            var world = PlayableDemoScenario.Create("Organization clinic", 73419, role, config);
            var map = world.HexMap!;
            var rules = map.DemoClinic!;
            var parent = SceneSites.PlayerManagedSite(world)!;
            string owner = parent.OrganizationId!;
            string player = world.ControlledCharacterId;
            int physicianIndex = world.Characters.FindIndex(actor => actor.TestProfession == TestProfession.Physician);
            string physician = world.Characters[physicianIndex].Id;
            Stock(world, owner, "wood", 40);
            Stock(world, owner, "spirit-stone", 100);
            Stock(world, physician, "herb", 10);
            Stock(world, physician, "wood", 10);
            Stock(world, physician, "spirit-stone", 80);
            Stock(world, player, "spirit-stone", 100);
            var ground = map.Tiles.First(tile => tile.LocalOrganizationId == owner && HexNavigation.Passable(tile) &&
                !map.Buildings.Any(building => building.Coord == tile.Coord));
            var layout = map.LocalSites!.Single(item => item.SiteId == parent.Id);
            var planner = new LocalConstruction(world, layout);
            var blueprint = (from cell in layout.Walkable from entry in layout.Walkable
                select new LocalBlueprint("build-clinic", rules.Building.Id, ground.Coord, entry, [cell]))
                .First(item => planner.Preview(world, item) is null);
            var engine = new SimulationEngine(world);
            Check(engine.PublishConstructionOffer(parent.Id, player, new(blueprint, 100)), "The clinic could not post paid construction");
            var build = new ActionIntent(blueprint.Id, player, ground.Coord.ToString(), "spirit-stone", rules.Building.Cost,
                0, DecisionSource.Player, ActionKind.ConstructBuilding, MissionId: rules.Building.Id, OrganizationId: owner);
            engine.Submit(build);
            engine.AdvanceTo(DiscreteTime.SecondsPerStep(world) * world.Time!.Rules.TicksPerDay);
            var built = WorldCodec.Clone(engine.Snapshot());
            var clinic = built.HexMap!.Buildings.Single(item => item.Id == build.Id);
            Check(clinic.Status == BuildingStatus.Complete, "The clinic did not finish funded construction");
            built.HexMap.DemoClinic = rules with { TreatmentSlots = 1 };
            int patientIndex = built.Characters.FindIndex(actor => actor.Id == player);
            var actor = built.Characters[patientIndex];
            string location = RegionGeometry.LocalPlace(built.HexMap, clinic.Coord);
            built.Characters[patientIndex] = actor with { HexPosition = clinic.Coord, DemoLocationId = location, Health = 65 };
            var doctor = built.Characters[physicianIndex] with
            {
                RegionId = actor.RegionId, DemoLocationId = location, HexPosition = clinic.Coord,
                OrganizationId = null, Position = OrganizationPosition.None
            };
            built.Characters[physicianIndex] = doctor;
            const ServiceMaterialSource source = ServiceMaterialSource.Provider;
            var request = new ActionIntent("clinic-treatment", player, physician, "medical", 1, 0, DecisionSource.Player,
                ActionKind.RequestLifeService, LimitPrice: PaidLifeServices.Quote(built, "medical", source), ServiceMaterials: source)
                { ClinicId = clinic.Id };
            Check(ActionValidator.Validate(built, request)?.Contains("醫館", StringComparison.Ordinal) == true,
                "A visiting physician operated a clinic without belonging to its organization");
            doctor = doctor with { OrganizationId = owner, Position = OrganizationPosition.Member };
            built.Characters[physicianIndex] = doctor;
            var unfunded = WorldCodec.Clone(built);
            unfunded.Ledger.Add(new(unfunded.NextSequence++, unfunded.Clock.Tick, "spend-last-clinic-supplies", owner,
                "consumed", rules.OperatingItem, Inventory.Balance(unfunded, owner, rules.OperatingItem), "FixtureTransfer"));
            Check(ActionValidator.Validate(unfunded, request)?.Contains("營運材料", StringComparison.Ordinal) == true,
                "An unfunded medical building provided free treatment");
            var noClinicMetadata = request with { ClinicId = null };
            Check(ActionValidator.Validate(unfunded, noClinicMetadata)?.Contains("營運材料", StringComparison.Ordinal) == true,
                "Omitting clinic metadata bypassed operating expenses");
            var choices = PaidLifeServices.Evaluate(unfunded, unfunded.Characters[patientIndex], DecisionSource.Player)
                .Where(choice => choice.Intent.TargetId == physician && choice.Intent.ResourceId == "medical").ToArray();
            Check(choices.Length > 0 && choices.All(choice => choice.Intent.ClinicId == clinic.Id &&
                ActionValidator.Validate(unfunded, choice.Intent)?.Contains("營運材料", StringComparison.Ordinal) == true),
                "Autonomous paid care bypassed an out-of-stock clinic");
            engine = new(built);
            engine.Submit(noClinicMetadata);
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value);
            var admitted = WorldCodec.Clone(engine.Snapshot());
            var work = admitted.LifeSystem!.Work.Single(item => item.Intent.Id == request.Id);
            Check(work.Service?.ClinicId == clinic.Id && DemoClinicActions.InTreatment(admitted, clinic.Id) == 1 &&
                DemoClinicActions.Validate(admitted, request, doctor)?.Contains("床位", StringComparison.Ordinal) == true &&
                Inventory.Balance(admitted, owner, rules.OperatingItem) == Inventory.Balance(built, owner, rules.OperatingItem) - rules.OperatingUnits,
                "The operating materials or one real clinic bed were not committed");
            long due = work.DueAtSeconds ?? work.DueTick * DiscreteTime.SecondsPerStep(built);
            engine = new(admitted);
            engine.AdvanceTo(due);
            var cured = WorldCodec.Clone(engine.Snapshot());
            Check(cured.PaidServiceReceipts.Single(item => item.ActionId == request.Id).Success &&
                cured.Characters[patientIndex].Health > 65 && DemoClinicActions.InTreatment(cured, clinic.Id) == 0,
                "Successful treatment did not heal the patient or release the bed");
            var offsite = admitted.HexMap!.Tiles.First(tile => tile.Coord.IsAdjacentTo(clinic.Coord) && HexNavigation.Passable(tile)).Coord;
            admitted.Characters[physicianIndex] = doctor with { HexPosition = offsite, DemoLocationId = RegionGeometry.LocalPlace(admitted.HexMap, offsite) };
            engine = new(admitted);
            engine.AdvanceTo(due);
            var interrupted = WorldCodec.Clone(engine.Snapshot());
            Check(!interrupted.PaidServiceReceipts.Single(item => item.ActionId == request.Id).Success &&
                DemoClinicActions.InTreatment(interrupted, clinic.Id) == 0 &&
                Inventory.Balance(interrupted, player, "spirit-stone") == Inventory.Balance(built, player, "spirit-stone") &&
                Inventory.Balance(interrupted, physician, "herb") == Inventory.Balance(built, physician, "herb"),
                "Interrupted medical work did not release the bed and refund the agreed contract");
            var houseRules = cured.HexMap!.DemoAttachedVillages!.Rules.Building;
            var houseGround = cured.HexMap.Tiles.First(tile => tile.LocalOrganizationId == owner &&
                tile.Coord.DistanceTo(parent.Anchor) <= HexTerritoryState.MaximumDistanceFromOriginalCenter &&
                HexNavigation.Passable(tile) && !cured.HexMap.Buildings.Any(building => building.Coord == tile.Coord));
            var villageLayout = cured.HexMap.LocalSites!.Single(item => item.SiteId == parent.Id);
            var villagePlanner = new LocalConstruction(cured, villageLayout);
            var house = (from cell in villageLayout.Walkable from entry in villageLayout.Walkable
                select new LocalBlueprint("private-clinic-residence", houseRules.Id, houseGround.Coord, entry, [cell]))
                .First(item => villagePlanner.Preview(cured, item) is null);
            cured.Characters[patientIndex] = cured.Characters[patientIndex] with
            {
                HexPosition = parent.Anchor, DemoLocationId = RegionGeometry.LocalPlace(cured.HexMap, parent.Anchor)
            };
            engine = new(cured);
            Check(engine.PublishConstructionOffer(parent.Id, player, new(house, 100)), "The clinic owner could not post actual residence construction");
            engine.Submit(new(house.Id, player, house.Worksite.ToString(), "spirit-stone", houseRules.Cost, 0,
                DecisionSource.Player, ActionKind.ConstructBuilding, MissionId: houseRules.Id, OrganizationId: owner));
            long step = DiscreteTime.SecondsPerStep(cured);
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value + step * (houseRules.Ticks + 2));
            var resident = WorldCodec.Clone(engine.Snapshot());
            var village = resident.HexMap!.DemoAttachedVillages!.Villages.Single(item => item.BuildingId == house.Id);
            resident.Characters[physicianIndex] = resident.Characters[physicianIndex] with
            {
                HexPosition = village.Position, DemoLocationId = RegionGeometry.LocalPlace(resident.HexMap, village.Position)
            };
            long doctorFunds = Inventory.Balance(resident, physician, "spirit-stone");
            engine = new(resident);
            engine.Submit(new("physician-moves-in", physician, village.BuildingId, "housing", 1, 0,
                DecisionSource.Npc, ActionKind.ChangeAttachedResidence));
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value + 2 * step);
            const string privateClinic = "licensed-personal-clinic";
            engine.Submit(new(privateClinic, physician, village.BuildingId, "clinic", 1, 0,
                DecisionSource.Npc, ActionKind.OpenPrivateClinic));
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value + step * (rules.Building.Ticks + 2));
            var occupied = WorldCodec.Clone(engine.Snapshot());
            Check(occupied.HexMap!.PrivateClinics!.Single(item => item.Id == privateClinic).DoctorId == physician &&
                DemoClinicActions.AtPhysician(occupied, occupied.Characters[physicianIndex]) is { Id: privateClinic, OwnerId: var privateOwner } &&
                privateOwner == physician && Inventory.Balance(occupied, physician, "spirit-stone") == doctorFunds - rules.Building.Cost,
                "A resident's private clinic used someone else's funds or could not operate at its registered address");
            occupied.Characters[patientIndex] = occupied.Characters[patientIndex] with
            {
                Health = 65, HexPosition = village.Position, DemoLocationId = RegionGeometry.LocalPlace(occupied.HexMap, village.Position)
            };
            var personalRequest = request with { Id = "private-clinic-care", ClinicId = privateClinic };
            engine = new(occupied);
            var personalResult = engine.ExecutePlayerActivity(personalRequest);
            Check(personalResult.Accepted, personalResult.Reason);
            var personalCare = WorldCodec.Clone(engine.Snapshot());
            Check(personalCare.PaidServiceReceipts.Single(item => item.ActionId == personalRequest.Id).Success &&
                personalCare.Ledger.Count(item => item.ActionId == personalRequest.Id && item.From == physician &&
                    item.To == "consumed" && item.Reason == DemoClinicActions.OperatingReason) == 1 &&
                Inventory.Balance(personalCare, physician, "spirit-stone") ==
                    Inventory.Balance(occupied, physician, "spirit-stone") + personalRequest.LimitPrice,
                "Private treatment did not use the doctor's supplies and existing fee settlement");
        }),
        ("QT-D04 a paid farm plot consumes prepared seed and delivers just one mature harvest", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "sect-leader");
            var (world, site) = Enumerable.Range(73419, 12).Select(seed =>
            {
                var candidate = PlayableDemoScenario.Create("Medicinal crop", (ulong)seed, role, config);
                var land = candidate.HexMap!;
                var home = SceneSites.PlayerManagedSite(candidate)!;
                var plot = land.Tiles.Where(tile => (tile.LocalOrganizationId is null || tile.LocalOrganizationId == home.OrganizationId) &&
                        tile.Coord.DistanceTo(home.Anchor) <= HexTerritoryState.MaximumDistanceFromOriginalCenter && HexNavigation.Passable(tile) &&
                        tile.PlaceId is null && tile.Settlement is null && !land.Sites.Any(item => item.Anchor == tile.Coord) &&
                        !land.Buildings.Any(building => building.Coord == tile.Coord) && DemoCropActions.ValidateGround(candidate, tile.Coord) is null)
                    .MinBy(tile => tile.Coord.DistanceTo(home.Anchor));
                return (Candidate: candidate, Plot: plot);
            }).First(item => item.Plot is not null);
            var map = world.HexMap!;
            var rules = map.DemoCrops!.Rules;
            var parent = SceneSites.PlayerManagedSite(world)!;
            string owner = parent.OrganizationId!;
            string player = world.ControlledCharacterId;
            int plotIndex = map.Tiles.FindIndex(tile => tile.Coord == site!.Coord);
            map.Tiles[plotIndex] = site! with { LocalOrganizationId = owner };
            Stock(world, owner, "wood", 10);
            Stock(world, owner, "spirit-stone", 100);
            Stock(world, player, "herb", 1);
            Check(!LifeDecisions.Evaluate(world, world.Characters.Single(person => person.Id == player), DecisionSource.Player)
                .Any(choice => choice.Intent.Kind == ActionKind.CraftLifeItem && choice.Intent.ResourceId == rules.SeedPreparation.Id),
                "Routine decisions spent herbs on seeds without an accessible field");
            var layout = map.LocalSites!.Single(item => item.SiteId == parent.Id);
            var planner = new LocalConstruction(world, layout);
            var blueprint = (from cell in layout.Walkable from entry in layout.Walkable
                select new LocalBlueprint("build-medicinal-farm", rules.Plot.Id, site!.Coord, entry, [cell]))
                .First(candidate => planner.Preview(world, candidate) is null);
            var engine = new SimulationEngine(world);
            var seed = engine.ExecutePlayerActivity(I("prepare-seed", ActionKind.CraftLifeItem, rules.SeedPreparation.Id, player, player));
            Check(seed.Accepted, seed.Reason);
            Check(Inventory.Balance(engine.Snapshot(), player, rules.Seed.Id) == 1, "Prepared seed was not produced by the life recipe");
            Check(engine.PublishConstructionOffer(parent.Id, player, new(blueprint, 100)), "The parent could not publish paid farm work");
            var build = new ActionIntent(blueprint.Id, player, blueprint.Worksite.ToString(), "spirit-stone", rules.Plot.Cost,
                0, DecisionSource.Player, ActionKind.ConstructBuilding, MissionId: rules.Plot.Id, OrganizationId: owner);
            engine.Submit(build);
            long day = DiscreteTime.SecondsPerStep(world) * world.Time!.Rules.TicksPerDay;
            engine.AdvanceTo(day);
            var completed = WorldCodec.Clone(engine.Snapshot());
            Check(completed.HexMap!.Buildings.Any(item => item.Id == build.Id && item.Status == BuildingStatus.Complete),
                "Normal construction did not finish: " + string.Join(" / ", completed.Events.Where(item => item.ActionId == build.Id).Select(item => item.Detail)));
            int playerIndex = completed.Characters.FindIndex(actor => actor.Id == player);
            var actor = completed.Characters[playerIndex];
            completed.Characters[playerIndex] = actor with
            {
                HexPosition = site!.Coord, DemoLocationId = RegionGeometry.LocalPlace(completed.HexMap, site.Coord)
            };
            var plant = I("plant-medicinal-crop", ActionKind.PlantDemoCrop, rules.Seed.Id, build.Id, player) with { Quantity = rules.SeedCost };
            var harvest = I("harvest-medicinal-crop", ActionKind.HarvestDemoCrop, rules.CropItem, build.Id, player) with { Quantity = rules.Yield };
            Check(ActionValidator.Validate(completed, harvest) is not null, "An empty plot could provide a harvest");
            Check(LifeDecisions.Evaluate(completed, completed.Characters[playerIndex], DecisionSource.Player)
                .Any(choice => choice.Intent.Kind == ActionKind.PlantDemoCrop), "A local worker owning prepared seeds did not consider planting");
            engine = new(completed);
            var planting = engine.ExecutePlayerActivity(plant);
            Check(planting.Accepted, planting.Reason);
            var planted = WorldCodec.Clone(engine.Snapshot());
            var cycle = planted.HexMap!.DemoCrops!.Cycles.Single();
            Check(Inventory.Balance(planted, player, rules.Seed.Id) == 0 && planted.Ledger.Any(row => row.ActionId == plant.Id &&
                row.To == "consumed" && row.Quantity == rules.SeedCost) &&
                ActionValidator.Validate(planted, harvest) is not null, "Seeds were not spent or crops were instantly mature");
            string savePath = Path.Combine(Path.GetTempPath(), $"demo-crop-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(savePath);
                store.Save(savePath, planted);
                planted = store.Load(savePath);
                Check(planted.HexMap!.DemoCrops!.Cycles.Single() == cycle, "SQLite changed the in-progress planting cycle");
            }
            finally
            {
                if (File.Exists(savePath)) File.Delete(savePath);
            }
            engine = new(planted);
            long matureAt = cycle.MatureAt * DiscreteTime.SecondsPerStep(world);
            for (int attempt = 0; attempt < 20 && engine.WorldTimeSeconds < matureAt; attempt++)
                engine.AdvanceTo(matureAt);
            var mature = engine.Snapshot();
            Check(mature.Clock.Tick >= cycle.MatureAt, "The crop did not reach the saved maturity deadline");
            var collected = engine.ExecutePlayerActivity(harvest);
            Check(collected.Accepted, collected.Reason);
            var saved = WorldCodec.Clone(engine.Snapshot());
            Check(saved.HexMap!.DemoCrops!.Cycles.Single().HarvestId == harvest.Id &&
                saved.Ledger.Count(row => row.ActionId == harvest.Id && row.To == player && row.Quantity == rules.Yield) == 1 &&
                ActionValidator.Validate(saved, harvest with { Id = "duplicate-harvest" }) is not null &&
                ActionValidator.Validate(saved, plant with { Id = "plant-without-seed" }) is not null,
                "Harvest was duplicated or the next season regenerated its seeds");
        }),
        ("QT-D01 severe commission reserves graded inputs and survives save, payment and recovery", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Graded medical contract", 73419, role, config);
            string clientId = world.ControlledCharacterId;
            int clientIndex = world.Characters.FindIndex(actor => actor.Id == clientId);
            int providerIndex = world.Characters.FindIndex(actor => actor.TestProfession == TestProfession.Physician);
            var physician = world.Characters[providerIndex];
            var grade = world.LifeSystem!.InjuryRules!.Grades.Single(item => item.Severity == DemoInjurySeverity.Critical);
            var wound = new DemoInjury(DemoInjuryKind.Meridians, grade.Severity, 0, "medical-fixture-battle", grade.RestTicks);
            world.Characters[clientIndex] = world.Characters[clientIndex] with
            {
                RegionId = physician.RegionId, DemoLocationId = physician.DemoLocationId,
                HexPosition = physician.HexPosition, DemoInjuries = [wound]
            };
            world.Characters[providerIndex] = physician with { LifeSkills = physician.LifeSkills! with { MedicineExperience = 0 } };
            world.Events.Add(new(world.NextSequence++, 0, wound.BattleId, "DemoInjuryRecorded", $"{clientId}:{wound.Kind}:{wound.Severity}"));
            Stock(world, clientId, "spirit-stone", 1000);
            Stock(world, physician.Id, "herb", 20);
            Stock(world, physician.Id, "ointment", 4);
            const ServiceMaterialSource source = ServiceMaterialSource.Provider;
            long fee = PaidLifeServices.Quote(world, "severe-injury", source, clientId);
            var request = new ActionIntent("critical-care", clientId, physician.Id, "severe-injury", 1, 0,
                DecisionSource.Player, ActionKind.RequestLifeService, LimitPrice: fee, ServiceMaterials: source);
            Check(fee > PaidLifeServices.Quote(world, "severe-injury", source) &&
                ActionValidator.Validate(world, request)?.Contains("醫術") == true, "Critical wound did not require graded materials and skill");
            world.Characters[providerIndex] = physician with
            {
                LifeSkills = physician.LifeSkills! with { MedicineExperience = grade.MinimumMedicineLevel * world.LifeSkillRules!.ExperiencePerLevel }
            };
            var engine = new SimulationEngine(world);
            engine.Submit(request);
            engine.AdvanceTo(0);
            var active = WorldCodec.Clone(engine.Snapshot());
            var job = active.LifeSystem!.Work.Single(item => item.Intent.Id == request.Id);
            Check(job.InjuryTreatment == wound && job.Service?.InjuryTreatment == wound && job.Inputs["herb"] == grade.Herbs &&
                job.DueTick == grade.TreatmentTicks,
                $"Commission lost the agreed injury, materials or treatment time: {job.InjuryTreatment}, {job.Service?.InjuryTreatment}, {job.Inputs["herb"]}, {job.DueTick}, {job.DueAtSeconds}");
            engine = new(active);
            engine.AdvanceTo(job.DueAtSeconds ?? job.DueTick * DiscreteTime.SecondsPerStep(active));
            var finished = WorldCodec.Clone(engine.Snapshot());
            var receipt = finished.PaidServiceReceipts.Single(item => item.ActionId == request.Id);
            Check(receipt.Success && receipt.Contract.Fee == fee && finished.Characters[clientIndex].Health == 100 &&
                finished.Characters[clientIndex].DemoInjuries?.Single() is { Treated: true } treated &&
                treated.RemainingRestTicks == grade.RestTicks && finished.Events.Count(item => item.ActionId == request.Id && item.Kind == "DemoInjuryTreated") == 1,
                "Successful treatment did not settle once and leave the prescribed recovery period");
            var counterparties = finished.Relationships.Where(relation =>
                (relation.FromId, relation.ToId) == (clientId, physician.Id) ||
                (relation.FromId, relation.ToId) == (physician.Id, clientId)).ToArray();
            Check(counterparties.Length == 2 && counterparties.All(relation => relation.Familiarity == 1 &&
                relation.LastInteraction is { Kind: RelationshipInteractionKind.PaidService } details &&
                details.ActionId == request.Id && details.Tick == receipt.Tick),
                "A completed paid service must be known once by each direct participant");
            var invented = WorldCodec.Clone(finished);
            int relationship = invented.Relationships.FindIndex(item => item.FromId == clientId && item.ToId == physician.Id);
            var original = invented.Relationships[relationship];
            invented.Relationships[relationship] = original with
            {
                LastInteraction = original.LastInteraction! with { ActionId = "imaginary-service" }
            };
            bool rejectedRelationship = false;
            try { WorldIntegrity.Validate(invented); }
            catch (InvalidDataException error) when (error.Message.Contains("Relationship service interaction", StringComparison.Ordinal))
            { rejectedRelationship = true; }
            Check(rejectedRelationship, "A paid relationship could be linked to an invented service");
            Check(DemoRegionalReputation.Score(finished, physician.Id, physician.RegionId, RegionalReputationKind.Professional) == 1 &&
                DemoRegionalReputation.Score(finished, physician.Id, finished.HexMap!.Regional!.Regions.First(place => place.Id != physician.RegionId).Id,
                    RegionalReputationKind.Professional) == 0 &&
                DemoRegionalReputation.Score(finished, clientId, physician.RegionId, RegionalReputationKind.Professional) == 0,
                "A completed service granted reputation to a remote region or to the customer");
            var damaged = WorldCodec.Clone(finished);
            damaged.HexMap!.DemoRegionalReputation!.Awards.RemoveAll(award => award.SourceId == request.Id);
            bool rejected = false;
            try { WorldIntegrity.Validate(damaged); }
            catch (InvalidDataException error) when (error.Message.Contains("regional reputation", StringComparison.Ordinal)) { rejected = true; }
            Check(rejected, "A saved qualifying payment could lose its regional reputation award");
            engine = new(finished);
            var rest = engine.ExecutePlayerActivity(I("critical-rest", ActionKind.Rest, "stamina", clientId, clientId));
            Check(rest.Accepted, rest.Reason);
            for (int tick = 0; tick < grade.RestTicks && engine.Snapshot().Characters[clientIndex].DemoInjuries is not null; tick++)
                engine.Step(false);
            var recovered = WorldCodec.Clone(engine.Snapshot());
            Check(recovered.Characters[clientIndex].DemoInjuries is null &&
                recovered.Events.Count(item => item.ActionId == wound.BattleId && item.Kind == "DemoInjuryRecovered") == 1,
                "Actual rest did not clear the treated critical wound exactly once");
        }),
        ("QT-C03 medicine shortcuts preserve one reference and consume real stock through the normal action", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Medicine shortcut", 73419, role, config);
            string player = world.ControlledCharacterId;
            int index = world.Characters.FindIndex(actor => actor.Id == player);
            world.Characters[index] = world.Characters[index] with { Health = 70 };
            Stock(world, player, "ointment", 1);
            var engine = new SimulationEngine(world);
            string npc = world.Characters.First(actor => actor.Id != player).Id;
            Check(engine.SetPlayerMedicineShortcut(npc, 1, "ointment") is not null &&
                engine.SetPlayerMedicineShortcut(player, 0, "ointment") is not null &&
                engine.SetPlayerMedicineShortcut(player, 1, "herb") is not null,
                "Invalid ownership, slot or item was accepted");
            Check(engine.SetPlayerMedicineShortcut(player, 1, "ointment") is null, "A held medicine could not be assigned");
            var configured = engine.Snapshot();
            long previous = Inventory.Balance(configured, player, "ointment");
            Check(previous == Inventory.Balance(world, player, "ointment"), "Assignment cloned or reserved medicine");
            string path = Path.Combine(Path.GetTempPath(), $"medicine-shortcut-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = new SqliteWorldStore();
                store.Save(path, configured);
                var restored = store.Load(path);
                string item = restored.Characters[index].MedicineShortcuts![1];
                engine = new(restored);
                var use = engine.ExecutePlayerActivity(I("medicine-shortcut-use", ActionKind.UseMedicine, item, player, player));
                var after = engine.Snapshot();
                Check(use.Accepted && Inventory.Balance(after, player, item) == previous - 1 &&
                    after.Characters[index].Health > 70 && after.Characters[index].MedicineShortcuts?[1] == "ointment",
                    "Using the configured reference bypassed the ordinary medicine lifecycle");
                Check(engine.SetPlayerMedicineShortcut(player, 1, null) is null &&
                    engine.Snapshot().Characters[index].MedicineShortcuts is null, "Clearing the slot left a shortcut");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }),
        ("QT-D01 a mortal can restore depleted spirit with actual medicine without unlocking true Qi", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "pharmacist");
            var world = PlayableDemoScenario.Create("Spirit medicine", 73419, role, config);
            var tonic = world.LifeSystem!.SpiritTonic!;
            string player = world.ControlledCharacterId;
            int index = world.Characters.FindIndex(person => person.Id == player);
            var actor = world.Characters[index];
            var development = actor.MortalCultivation!;
            var rule = world.DemoAttributes!.Attributes.Single(stat => stat.Id == DemoAttribute.SpiritEnergy);
            decimal cap = DemoAttributeCalculator.Value(world, actor, rule).EffectiveValue;
            Stock(world, player, tonic.ItemId, 1);
            var use = I("drink-spirit-medicine", ActionKind.UseMedicine, tonic.ItemId, player, player);
            Check(ActionValidator.Validate(world, use) is not null && cap > 1,
                "An unspent spirit reserve was treated as empty");
            world.Characters[index] = actor with { Health = 90, MortalCultivation = development with
                { DemoLife = development.DemoLife! with { SpiritEnergy = cap - 1 } } };
            var legacy = WorldCodec.Clone(world);
            legacy.LifeSystem!.SpiritTonic = null;
            Check(ActionValidator.Validate(legacy, use) is not null, "An old world applied an unconfigured spirit medicine");
            var engine = new SimulationEngine(world);
            var result = engine.ExecutePlayerActivity(use);
            Check(result.Accepted, result.Reason);
            var saved = WorldCodec.Clone(engine.Snapshot());
            Check(saved.Characters[index].Health == 90 &&
                saved.Characters[index].MortalCultivation is { Stage: CultivationStage.Mortal, DemoLife: { TrueQi: null } spirit } &&
                spirit.SpiritEnergy == cap && Inventory.Balance(saved, player, tonic.ItemId) == 0 &&
                saved.Events.Count(entry => entry.ActionId == use.Id && entry.Kind == "MedicineRestoredSpiritEnergy") == 1 &&
                !new SimulationEngine(saved).ExecutePlayerActivity(use).Accepted,
                "Restoring spirit modified a different resource, exceeded the cap, or consumed the same item twice");
        }),
        ("QT-D02 a crafted non-combat medicine restores unlocked true Qi without healing and survives both save formats", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "pharmacist");
            var world = PlayableDemoScenario.Create("True Qi medicine", 73419, role, config);
            var life = world.LifeSystem!;
            var tonic = life.TrueQiTonic!;
            var recipe = life.Recipes.Single(item => item.Output == tonic.ItemId);
            string player = world.ControlledCharacterId;
            int index = world.Characters.FindIndex(person => person.Id == player);
            world.Characters[index] = world.Characters[index] with
            {
                HexPosition = world.HexMap!.Regional!.Regions[0].Town, DemoLocationId = "town",
                LifeSkills = new(PharmacyExperience: tonic.MinimumPharmacyLevel * world.LifeSkillRules!.ExperiencePerLevel)
            };
            foreach (var (item, amount) in recipe.Inputs) Stock(world, player, item, amount);
            var engine = new SimulationEngine(world);
            var craft = I("brew-true-qi-medicine", ActionKind.CraftLifeItem, recipe.Id, player, player);
            var brewed = engine.ExecutePlayerActivity(craft);
            Check(brewed.Accepted, brewed.Reason);
            for (int step = 0; step < 8 && engine.Snapshot().LifeSystem!.Work.Any(work => work.Intent.Id == craft.Id); step++)
                engine.Step();
            world = engine.Snapshot();
            var use = I("drink-true-qi-medicine", ActionKind.UseMedicine, tonic.ItemId, player, player);
            Check(Inventory.Balance(world, player, tonic.ItemId) == 1 &&
                ActionValidator.Validate(world, use) is not null,
                "A mortal could consume the actual brewed tonic or workshop did not produce it");
            var actor = world.Characters[index];
            var development = actor.MortalCultivation!;
            world.Characters[index] = actor with
            {
                Health = 90,
                MortalCultivation = development with
                {
                    Stage = CultivationStage.Cultivator, Awakening = QiAwakeningStage.Awakened,
                    QiInitiationExperience = world.MortalActionRules!.InitiationExperienceRequired,
                    DemoLife = development.DemoLife! with
                        { VitalityLimit = world.Time!.DemoLifeRules!.FirstRealmYears, TrueQi = 0 }
                }
            };
            actor = world.Characters[index];
            var firstRealm = actor.MortalCultivation!;
            var capRule = world.DemoAttributes!.Attributes.Single(rule => rule.Id == DemoAttribute.TrueQi);
            decimal cap = DemoAttributeCalculator.Value(world, actor, capRule).EffectiveValue;
            Check(cap > 2, "The configured first realm does not supply a true Qi limit");
            world.Characters[index] = actor with
                { MortalCultivation = firstRealm with { DemoLife = firstRealm.DemoLife! with { TrueQi = cap - 2 } } };
            var legacy = WorldCodec.Clone(world);
            legacy.LifeSystem!.TrueQiTonic = null;
            Check(ActionValidator.Validate(legacy, use) is not null, "Old snapshots enabled an unseen recipe effect");
            engine = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(world)));
            var drank = engine.ExecutePlayerActivity(use);
            Check(drank.Accepted, drank.Reason);
            var restored = engine.Snapshot();
            Check(restored.Characters[index].Health == 90 &&
                restored.Characters[index].MortalCultivation!.DemoLife!.TrueQi == cap &&
                Inventory.Balance(restored, player, tonic.ItemId) == 0 &&
                restored.Ledger.Count(entry => entry.ActionId == use.Id && entry.Reason == "MedicineConsumed") == 1,
                "Tonic exceeded the effective cap, healed the actor, or failed to settle the actual item exactly once");
            string path = Path.Combine(Path.GetTempPath(), $"true-qi-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = new SqliteWorldStore();
                store.Save(path, restored);
                engine = new SimulationEngine(store.Load(path));
                Check(!engine.ExecutePlayerActivity(use).Accepted &&
                    engine.Snapshot().Events.Count(entry => entry.ActionId == use.Id && entry.Kind == "MedicineRestoredTrueQi") == 1,
                    "SQLite reload repeated the consumed tonic or lost the recovery event");
            }
            finally
            {
                File.Delete(path);
            }
        }),
        ("QT-C04 a real Demo heavy sword checks physique, learned use and current load before equipping", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "smith");
            var world = PlayableDemoScenario.Create("重劍裝備條件", 73419, role, config);
            var setup = config.Read<DemoEquipmentSetup>(DemoEquipmentSetup.HeavySwordPath);
            var requirement = setup.Recipe.EquipmentRequirements!;
            string actor = world.ControlledCharacterId;
            int index = world.Characters.FindIndex(item => item.Id == actor);
            world.Characters[index] = world.Characters[index] with
                { HexPosition = world.HexMap!.Regional!.Regions[0].Town, DemoLocationId = "town" };
            foreach (var (material, quantity) in setup.Recipe.Inputs) Stock(world, actor, material, quantity);
            const string craftId = "forge-qualified-heavy-sword";
            var engine = new SimulationEngine(world);
            var craft = engine.ExecutePlayerActivity(I(craftId, ActionKind.CraftLifeItem, setup.Recipe.Id, actor, actor));
            Check(craft.Accepted, craft.Reason);
            for (int step = 0; step < 8 && engine.Snapshot().LifeSystem!.Work.Any(work => work.Intent.Id == craftId); step++)
                engine.Step();
            var forged = engine.Snapshot();
            string item = "gear:" + craftId;
            Check(forged.LifeSystem!.Equipment.Any(gear => gear.Id == item && gear.Slot == "two-handed-weapon"),
                "Qualified workshop did not produce a real weapon instance");
            var equip = I("equip-qualified-heavy-sword", ActionKind.EquipCraftedItem, item, actor, actor);
            Check(ActionValidator.Validate(forged, equip)?.Contains("筋骨", StringComparison.Ordinal) == true, "Weak actor passed the physique gate");
            var person = forged.Characters[index];
            var physique = forged.DemoAttributes!.Attributes.Single(stat => stat.Id == DemoAttribute.Physique);
            var development = person.MortalCultivation!;
            int levelsNeeded = (int)decimal.Ceiling((requirement.MinimumPhysique -
                DemoAttributeCalculator.Value(forged, person, physique).EffectiveValue) / physique.BodyPerLevel);
            long experience = Enumerable.Range(0, levelsNeeded).Sum(offset =>
                MortalCultivationCalculator.Threshold(development.BodyLevel + offset, forged.MortalTrainingRules!));
            forged.Characters[index] = person with { MortalCultivation = MortalCultivationCalculator.GainAttributeExperience(
                development, MortalAttribute.Strength, experience, forged.MortalTrainingRules!) };
            Check(ActionValidator.Validate(forged, equip)?.Contains("招式", StringComparison.Ordinal) == true, "Untrained actor passed the skill gate");
            forged.Methods!.Learners[actor][requirement.LearnedSkillId!] = 0;
            var highRealmOnly = WorldCodec.Clone(forged);
            int recipeIndex = highRealmOnly.LifeSystem!.Recipes.FindIndex(recipe => recipe.Id == setup.Recipe.Id);
            highRealmOnly.LifeSystem.Recipes[recipeIndex] = setup.Recipe with
                { EquipmentRequirements = requirement with { MinimumStage = CultivationStage.Cultivator } };
            Check(ActionValidator.Validate(highRealmOnly, equip)?.Contains("境界", StringComparison.Ordinal) == true,
                "A mortal met an equipment requirement for the first realm");
            var overweight = WorldCodec.Clone(forged);
            Stock(overweight, actor, "wood", overweight.HexMap!.TravelLoadRules!.MaximumWeight + 1L);
            Check(ActionValidator.Validate(overweight, equip)?.Contains("負重", StringComparison.Ordinal) == true, "An overloaded actor could wield the blade");
            var restored = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(forged)));
            var equipped = restored.ExecutePlayerActivity(equip);
            Check(equipped.Accepted && EquipmentSlots.OffHandLocked(restored.Snapshot().Characters[index], restored.Snapshot().LifeSystem!),
                "A qualified actor could not wield the configured two-handed blade: " + equipped.Reason);
        }),
        ("QT-D02 graded ointment recipes produce independently consumed and persisted qualities", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "pharmacist");
            var world = PlayableDemoScenario.Create("藥膏品質", 73419, role, config);
            var life = world.LifeSystem!;
            var configured = config.Read<GradedMedicineSetup[]>(GradedMedicineSetup.ConfigurationPath);
            var grades = life.GradedOintments!;
            Check(grades.Select(item => item.Quality).SequenceEqual([MedicineQuality.Crude, MedicineQuality.Fine, MedicineQuality.Superior]) &&
                life.ExceptionalOintment is { Quality: MedicineQuality.Exceptional, HealthRestored: 80 } &&
                life.Recipes.Any(item => item.Output == "ointment"), "The five qualities replaced an existing recipe or collapsed stock IDs");
            int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            string player = world.ControlledCharacterId;
            var atWorkshop = world.Characters[index] with { HexPosition = world.HexMap!.Regional!.Regions[0].Town,
                DemoLocationId = "town", LifeSkills = new() };
            world.Characters[index] = atWorkshop;
            Stock(world, player, "herb", configured.Sum(item => item.Recipe.Inputs["herb"]));
            Check(ActionValidator.Validate(world, I("unskilled-upper-grade", ActionKind.CraftLifeItem, configured[^1].Recipe.Id, player, player)) is not null,
                "A novice qualified for the superior recipe");
            world.Characters[index] = atWorkshop with { LifeSkills = new(PharmacyExperience:
                grades[^1].MinimumPharmacyLevel * world.LifeSkillRules!.ExperiencePerLevel) };
            var engine = new SimulationEngine(world);
            foreach (var entry in configured)
            {
                var craft = I("grade:" + entry.Item.Id, ActionKind.CraftLifeItem, entry.Recipe.Id, player, player);
                var result = engine.ExecutePlayerActivity(craft);
                Check(result.Accepted, result.Reason);
                for (int step = 0; step < 8 && engine.Snapshot().LifeSystem!.Work.Any(work => work.Intent.Id == craft.Id); step++)
                    engine.Step();
            }
            var saved = engine.Snapshot();
            Check(configured.All(entry => Inventory.Balance(saved, player, entry.Item.Id) == 1 &&
                saved.LifeSystem!.Receipts.Count(receipt => receipt.ActionId == "grade:" + entry.Item.Id && receipt.ActorId == player &&
                    receipt.RecipeId == entry.Recipe.Id && receipt.Output == entry.Item.Id) == 1),
                "A graded recipe did not settle exactly once: " + string.Join(", ", configured.Select(entry =>
                    $"{entry.Item.Id} stock={Inventory.Balance(saved, player, entry.Item.Id)} receipts={saved.LifeSystem!.Receipts.Count(receipt => receipt.RecipeId == entry.Recipe.Id && receipt.ActorId == player)}")));
            foreach (var grade in grades)
            {
                var wounded = WorldCodec.Deserialize(WorldCodec.Serialize(saved));
                wounded.Characters[index] = wounded.Characters[index] with { Health = 10, SeverelyInjured = true };
                var resumed = new SimulationEngine(wounded);
                var use = I("consume-grade:" + grade.ItemId, ActionKind.UseMedicine, grade.ItemId, player, player);
                var result = resumed.ExecutePlayerActivity(use);
                Check(result.Accepted, result.Reason);
                var healed = resumed.Snapshot();
                Check(healed.Characters[index].Health == 10 + grade.HealthRestored && healed.Characters[index].SeverelyInjured &&
                    Inventory.Balance(healed, player, grade.ItemId) == 0 &&
                    healed.Ledger.Count(entry => entry.ActionId == use.Id && entry.ResourceId == grade.ItemId && entry.Reason == "MedicineConsumed") == 1,
                    "Healing used the wrong rank, cleared the injury, or charged twice");
            }
        }),
        ("QT-D02 exceptional ointment uses its own recipe, stock and configured healing", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "pharmacist");
            var world = PlayableDemoScenario.Create("Exceptional medicine", 73419, role);
            var medicine = world.LifeSystem!.ExceptionalOintment!;
            string actor = world.ControlledCharacterId;
            var recipe = world.LifeSystem.Recipes.Single(item => item.Output == medicine.ItemId);
            var craft = I("exceptional-recipe", ActionKind.CraftLifeItem, recipe.Id, actor, actor);
            var use = I("exceptional-use", ActionKind.UseMedicine, medicine.ItemId, actor, actor);
            Check(medicine.Quality == MedicineQuality.Exceptional && ActionValidator.Validate(world, use) is not null,
                "The recipe supplied usable medicine without production or injury");
            int index = world.Characters.FindIndex(person => person.Id == actor);
            var player = world.Characters[index];
            world.Characters[index] = player with
            {
                HexPosition = world.HexMap!.Regional!.Regions[0].Town, DemoLocationId = "town"
            };
            long required = recipe.Inputs["herb"];
            Stock(world, actor, "herb", required);
            var atWorkshop = world.Characters[index];
            world.Characters[index] = atWorkshop with { LifeSkills = new() };
            Check(ActionValidator.Validate(world, craft)?.Contains("製藥 Lv.", StringComparison.Ordinal) == true,
                "An unqualified worker could make exceptional medicine");
            Check(DemoMarketTransport.MaterialRequirements(world, world.Characters[index], world.LifeSystem)["herb"] < required,
                "A novice reserved finite supplies for an unqualified recipe");
            world.Characters[index] = atWorkshop with
            {
                LifeSkills = new(PharmacyExperience: medicine.MinimumPharmacyLevel * world.LifeSkillRules!.ExperiencePerLevel)
            };
            Check(DemoMarketTransport.MaterialRequirements(world, world.Characters[index], world.LifeSystem)["herb"] == required,
                "A qualified pharmacist did not recognize the recipe's material requirement");
            long herbsBefore = Inventory.Balance(world, actor, "herb");
            long ordinaryBefore = Inventory.Balance(world, actor, "ointment");
            var engine = new SimulationEngine(world);
            Check(engine.ExecutePlayerActivity(craft).Accepted, "The actual town production entry rejected the recipe");
            var finished = engine.Snapshot();
            Check(Inventory.Balance(finished, actor, medicine.ItemId) == 1 &&
                Inventory.Balance(finished, actor, "herb") == herbsBefore - required &&
                Inventory.Balance(finished, actor, "ointment") == ordinaryBefore &&
                finished.LifeSystem!.Receipts.Count(receipt => receipt.ActionId == craft.Id) == 1,
                "The recipe spent the wrong inputs or duplicated medicine");
            finished.Characters[index] = finished.Characters[index] with { Health = 35, SeverelyInjured = true };
            var shortage = WorldCodec.Clone(finished);
            if (ordinaryBefore > 0)
                shortage.Ledger.Add(new(shortage.NextSequence++, shortage.Clock.Tick, "ordinary-ointment-used",
                    actor, "consumed", "ointment", ordinaryBefore, "FixtureTransfer"));
            Check(LifeDecisions.Evaluate(shortage, shortage.Characters[index], DecisionSource.Player).Any(candidate =>
                    candidate.Intent.Kind == ActionKind.UseMedicine && candidate.Intent.ResourceId == medicine.ItemId &&
                    ActionValidator.Validate(shortage, candidate.Intent) is null),
                "The real decision path ignored owned exceptional medicine when ordinary medicine was depleted");
            // Exercise the full scheduler outside the town, with craft work finished and no accessible provider.
            var map = shortage.HexMap!;
            var position = map.Tiles.First(tile => HexNavigation.Passable(tile) && RegionGeometry.At(map, tile.Coord)?.Id ==
                shortage.Characters[index].RegionId && shortage.Characters.All(person => person.HexPosition != tile.Coord)).Coord;
            shortage.Characters[index] = shortage.Characters[index] with
                { SeverelyInjured = false, HexPosition = position, DemoLocationId = RegionGeometry.LocalPlace(map, position) };
            shortage.PlayerAutoSchedule = true;
            var pausedChoice = new SimulationEngine(shortage);
            pausedChoice.SavePlayerStrategy(actor, AutonomousPriority.Preset()
                .Select(priority => priority with { Enabled = priority.Category == AutonomousActionCategory.Rest }).ToArray(), []);
            var toPlan = pausedChoice.Snapshot();
            AutonomousDecisions.Queue(toPlan, new Cultivation.AI.UtilityPlanner(), requestedActors: [actor]);
            Check(toPlan.Pending.SingleOrDefault(entry => entry.Intent.ActorId == actor)?.Intent is
                { Kind: ActionKind.UseMedicine } planned && planned.ResourceId == medicine.ItemId,
                "A held exceptional dose outside the physician's reach did not enter the same self-care priority as ordinary ointment. " +
                string.Join(", ", toPlan.Pending.Where(entry => entry.Intent.ActorId == actor).Select(entry => entry.Intent.Kind)) +
                " validator=" + ActionValidator.Validate(toPlan, use));
            engine = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(finished)));
            var application = engine.ExecutePlayerActivity(use);
            Check(application.Accepted, "Exceptional medicine was rejected: " + application.Reason);
            var healed = engine.Snapshot();
            Check(healed.Characters[index] is { Health: 100, SeverelyInjured: true } &&
                Inventory.Balance(healed, actor, medicine.ItemId) == 0 &&
                healed.Ledger.Count(row => row.ActionId == use.Id && row.Reason == "MedicineConsumed") == 1 &&
                healed.LifeSystem!.Effects.Count == 0, "Instant medicine exceeded the cap, cured the injury or duplicated its use");
        }),
        ("QT-C04 ordinary equipment fills compatible slots and enforces two-handed conflicts", () =>
        {
            var world = World();
            world.LifeSystem!.EnableEquipmentSwap = true;
            var baseRecipe = world.LifeSystem!.Recipes.Single(recipe => recipe.Id == "iron-sword");
            foreach (string material in baseRecipe.Inputs.Keys) Stock(world, "player", material, 100);
            foreach (string slot in new[] { "two-handed-weapon", "off-hand", "accessory" })
                world.LifeSystem.Recipes.Add(baseRecipe with { Id = "fixture-" + slot, Slot = slot });
            var engine = new SimulationEngine(world);
            string Craft(string slot, string id)
            {
                Begin(engine, I(id, ActionKind.CraftLifeItem, "fixture-" + slot));
                Steps(engine, baseRecipe.Ticks);
                return "gear:" + id;
            }
            string twoHanded = Craft("two-handed-weapon", "two-handed");
            string offHand = Craft("off-hand", "off-hand");
            string first = Craft("accessory", "accessory-first");
            string second = Craft("accessory", "accessory-second");
            string third = Craft("accessory", "accessory-third");
            Begin(engine, I("equip-secondary", ActionKind.EquipCraftedItem, offHand));
            Check(ActionValidator.Validate(engine.Snapshot(), I("blocked-two", ActionKind.EquipCraftedItem, twoHanded)) is not null,
                "Two-handed equipment displaced the off-hand item");
            Begin(engine, I("craft-swap-main", ActionKind.CraftLifeItem, "iron-sword"));
            Steps(engine, baseRecipe.Ticks);
            const string mainHand = "gear:craft-swap-main";
            var branch = new SimulationEngine(engine.Snapshot());
            Begin(branch, I("equip-original-main", ActionKind.EquipCraftedItem, mainHand));
            var replacing = I("swap-main-and-offhand", ActionKind.EquipCraftedItem, twoHanded) with
            {
                EquipmentSwap = new(EquipmentSlot.MainHand, mainHand, offHand)
            };
            var beforeSwap = branch.Snapshot();
            var legacy = WorldCodec.Clone(beforeSwap);
            legacy.LifeSystem!.EnableEquipmentSwap = false;
            Check(ActionValidator.Validate(legacy, replacing) is not null &&
                ActionValidator.Validate(beforeSwap, replacing with
                {
                    EquipmentSwap = replacing.EquipmentSwap! with { ExpectedOtherHand = null }
                }) is not null, "The swap accepted a stale hand slot or ignored the old rule set");
            beforeSwap.Pending.Add(new(beforeSwap.NextSequence++, replacing) { PlayerAutonomy = true });
            var auto = new SimulationEngine(beforeSwap);
            Check(auto.Step().Single(result => result.IntentId == replacing.Id).Accepted == false,
                "The automatic planner could displace an explicitly selected item");
            Begin(branch, replacing);
            var swapped = WorldCodec.Deserialize(WorldCodec.Serialize(branch.Snapshot()));
            WorldIntegrity.Validate(swapped);
            var wearer = swapped.Characters.Single(actor => actor.Id == "player");
            Check(EquipmentSlots.Equipped(wearer, EquipmentSlot.MainHand) == twoHanded &&
                EquipmentSlots.OffHandLocked(wearer, swapped.LifeSystem!) &&
                EquipmentSlots.Equipped(wearer, EquipmentSlot.OffHand) is null &&
                new[] { mainHand, offHand, twoHanded }.All(id => Inventory.Balance(swapped, "player", id) == 1) &&
                !swapped.Ledger.Any(entry => entry.ActionId == replacing.Id),
                "Atomic replacement lost, duplicated or transferred displaced personal equipment");
            Begin(engine, I("remove-secondary", ActionKind.UnequipCraftedItem, offHand));
            Begin(engine, I("equip-two", ActionKind.EquipCraftedItem, twoHanded));
            Begin(engine, I("equip-first", ActionKind.EquipCraftedItem, first));
            Begin(engine, I("equip-second", ActionKind.EquipCraftedItem, second));
            var restored = WorldCodec.Deserialize(WorldCodec.Serialize(engine.Snapshot()));
            WorldIntegrity.Validate(restored);
            var player = restored.Characters.Single(character => character.Id == "player");
            Check(EquipmentSlots.Equipped(player, EquipmentSlot.MainHand) == twoHanded &&
                EquipmentSlots.OffHandLocked(player, restored.LifeSystem!) &&
                EquipmentSlots.Equipped(player, EquipmentSlot.AccessoryOne) == first &&
                EquipmentSlots.Equipped(player, EquipmentSlot.AccessoryTwo) == second,
                "Equipment assignments or two-handed occupancy did not survive save");
            Check(ActionValidator.Validate(restored, I("blocked-off", ActionKind.EquipCraftedItem, offHand)) is not null &&
                ActionValidator.Validate(restored, I("blocked-third", ActionKind.EquipCraftedItem, third)) is not null &&
                ActionValidator.Validate(restored, I("blocked-transfer", ActionKind.Transfer, first, "npc:00")) is not null,
                "Equipped items bypassed slot or custody conflicts");
            var queuedUnequip = I("queued-before-protection", ActionKind.UnequipCraftedItem, first);
            restored.Pending.Add(new(restored.NextSequence++, queuedUnequip) { PlayerAutonomy = true });
            var guarded = new SimulationEngine(restored);
            Check(guarded.SetPlayerEquipmentProtection("player", "unknown-equipment", true) is not null &&
                guarded.SetPlayerEquipmentProtection("player", first, true) is null, "Equipment ownership did not guard lock changes");
            guarded = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(guarded.Snapshot())));
            Check(guarded.Step().Single(result => result.IntentId == queuedUnequip.Id) is { Accepted: false } &&
                EquipmentProtection.IsProtected(guarded.Snapshot().Characters.Single(actor => actor.Id == "player"), first),
                "A pending automatic unequip bypassed the persisted protection");
            Begin(guarded, I("manually-unequip-protected-item", ActionKind.UnequipCraftedItem, first));
            var handover = I("move-protected-gear", ActionKind.Transfer, first, "npc:00");
            Check(ActionValidator.Validate(guarded.Snapshot(), handover) is not null, "Unequipped protected gear could leave custody");
            Check(guarded.SetPlayerEquipmentProtection("player", first, false) is null, "Could not unlock owned equipment");
            Begin(guarded, handover);
            Check(Inventory.Balance(guarded.Snapshot(), "npc:00", first) == 1, "The unlocked gear could not be transferred once");
        }),
        ("S06 Demo iron refinement uses real ore and settles only once after restoring", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("鐵材加工", 73419, role);
            var recipe = world.LifeSystem!.Recipes.Single(item => item.Id == "refine-iron");
            string actor = world.ControlledCharacterId;
            var intent = I("refine-iron-once", ActionKind.CraftLifeItem, recipe.Id, actor, actor);
            Check(ActionValidator.Validate(world, intent) is not null, "Refinement was allowed without real input");
            Stock(world, actor, "mineral", recipe.Inputs["mineral"]);
            var smith = world.Characters.Single(person => person.Id == "npc:07" && person.TestProfession == TestProfession.Smith);
            Stock(world, smith.Id, "mineral", recipe.Inputs["mineral"]);
            Check(ActionValidator.Validate(world, I("refine-away", ActionKind.CraftLifeItem, recipe.Id, smith.Id, smith.Id)) is not null,
                "The Smith was allowed to use the town workshop from another site");
            int smithIndex = world.Characters.IndexOf(smith);
            var town = world.HexMap!.Regional!.Regions.Single(region => region.Id == smith.RegionId).Town;
            smith = smith with { HexPosition = town, DemoLocationId = "town" };
            world.Characters[smithIndex] = smith;
            long stock = Inventory.Balance(world, smith.Id, recipe.Output);
            if (stock > 0)
                world.Ledger.Add(new(world.NextSequence++, 0, "refine-npc-stock", smith.Id, "consumed",
                    recipe.Output, stock, "FixtureTransfer"));
            Check(SpecialistDecisions.Evaluate(world, smith, DecisionSource.Npc).Any(choice =>
                    choice.Intent.Kind == ActionKind.CraftLifeItem && choice.Intent.ResourceId == recipe.Id &&
                    ActionValidator.Validate(world, choice.Intent) is null),
                "The normal Smith planner ignored available material and the configured reserve");
            long before = Inventory.Balance(world, actor, recipe.Output);
            var engine = new SimulationEngine(world);
            engine.Submit(intent);
            engine.AdvanceTo(0);
            var waiting = engine.Snapshot();
            Check(waiting.LifeSystem!.Work.Any(work => work.Intent.Id == intent.Id) &&
                Inventory.Balance(waiting, actor, "mineral") == 0 &&
                Inventory.Balance(waiting, actor, recipe.Output) == before, "Refinement bypassed its normal work escrow");
            var job = waiting.LifeSystem.Work.Single(work => work.Intent.Id == intent.Id);
            long due = job.DueAtSeconds ?? job.DueTick * DiscreteTime.SecondsPerStep(waiting);
            string path = Path.Combine(Path.GetTempPath(), "refine-iron-" + Guid.NewGuid() + ".sqlite");
            try
            {
                var store = new SqliteWorldStore();
                store.Save(path, waiting);
                var replay = new SimulationEngine(store.Load(path));
                replay.AdvanceTo(due);
                var settled = replay.Snapshot();
                replay.AdvanceTo(due);
                Check(Inventory.Balance(settled, actor, recipe.Output) == before + 1 &&
                    settled.LifeSystem!.Receipts.Count(receipt => receipt.ActionId == intent.Id) == 1 &&
                    WorldCodec.Digest(settled) == WorldCodec.Digest(replay.Snapshot()),
                    "The refined material or its production was duplicated on restart");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }),
        ("Life pharmacy reserves herbs and completes exactly on third tick once",()=>{
            var w=World();long herbs=Inventory.Balance(w,"player","herb");var e=new SimulationEngine(w);
            Begin(e,I("ointment",ActionKind.CraftLifeItem,"ointment"));
            Check(Inventory.Balance(e.Snapshot(),"player","herb")==herbs-2&&Inventory.Balance(e.Snapshot(),"player","ointment")==0,"Reservation or early production");
            e.Submit(I("busy",ActionKind.CraftLifeItem,"ointment"));Check(!e.Step().Single().Accepted,"Busy craft accepted");
            e.Step();Check(Inventory.Balance(e.Snapshot(),"player","ointment")==1&&e.Snapshot().LifeSystem!.Work.Count==0,"Completion timing");
            e.Submit(I("ointment",ActionKind.CraftLifeItem,"ointment"));e.Step();
            Check(Inventory.Balance(e.Snapshot(),"player","ointment")==1&&e.Snapshot().LifeSystem!.Receipts.Count==1,"Duplicate crafting");
            Check(e.Snapshot().Characters.Single(c=>c.Id=="player").LifeSkills!.PharmacyExperience==10,"Pharmacy skill missing");
            var settled = e.Snapshot();
            var noProcessedAction = WorldCodec.Clone(settled);
            noProcessedAction.ProcessedIntentIds.Remove("ointment");
            var noProductionEntry = WorldCodec.Clone(settled);
            noProductionEntry.Ledger.RemoveAll(row => row.ActionId == "ointment" && row.From == "$life-production");
            foreach (var damaged in new[] { noProcessedAction, noProductionEntry })
            {
                try { LifeSystemIntegrity.Validate(damaged); }
                catch (InvalidDataException) { continue; }
                throw new InvalidOperationException("A production receipt without its processed action or ledger entry was accepted");
            }
        }),
        ("Life medicine heals other present actors with level bonus and rejects invalid patients",()=>{
            var w=World();var p=w.Characters.Single(c=>c.Id=="player");
            w.Characters=w.Characters.Select(c=>c.Id=="player"?c with {LifeSkills=new(100)}:c.Id=="npc:00"?c with {Health=40,DemoLocationId=p.DemoLocationId,HexPosition=p.HexPosition}:c).ToList();
            var e=new SimulationEngine(w);Begin(e,I("medical",ActionKind.MedicalTreatment,"herb","npc:00"));e.Step();
            Check(e.Snapshot().Characters.Single(c=>c.Id=="npc:00").Health==61,"Medical bonus missing");
            Check(e.Snapshot().Characters.Single(c=>c.Id=="player").LifeSkills!.MedicineExperience==110,"Medical experience missing");
            Check(ActionValidator.Validate(e.Snapshot(),I("full",ActionKind.MedicalTreatment,"herb")) is not null,"Full health treatment allowed");
            Check(ActionValidator.Validate(e.Snapshot(),I("spoof",ActionKind.MedicalTreatment,"herb","player","npc:00") with {Source=DecisionSource.Player}) is not null,"Cross-control accepted");
        }),
        ("Life independent severe injury course consumes confirmed materials and enables recovery",()=>{
            var w=World();Stock(w,"player","ointment",1);w.Characters=w.Characters.Select(c=>c.Id=="player"?c with {Health=0,SeverelyInjured=true}:c).ToList();
            long herbs=Inventory.Balance(w,"player","herb");var e=new SimulationEngine(w);
            Begin(e,I("severe",ActionKind.TreatSevereInjury,"severe-injury"));
            Check(e.Snapshot().Characters.Single(c=>c.Id=="player").SeverelyInjured,"Injury removed early");
            var resumed=new SimulationEngine(e.Snapshot());for(int n=0;n<4;n++){e.Step();resumed.Step();}
            Check(WorldCodec.Digest(e.Snapshot())==WorldCodec.Digest(resumed.Snapshot()),"Severe course resume diverged");
            var a=e.Snapshot().Characters.Single(c=>c.Id=="player");
            Check(!a.SeverelyInjured&&a.Health==20&&Inventory.Balance(e.Snapshot(),"player","herb")==herbs-3&&Inventory.Balance(e.Snapshot(),"player","ointment")==0,"Severe course output/cost");
            Check(e.Snapshot().Time!.Budgets.Single(b=>b.ActorId=="player").Remaining==25,"Severe course AP");
        }),
        ("Life normal healing and rest never clear severe injury",()=>{
            var w=World();w.Characters=w.Characters.Select(c=>c.Id=="player"?c with {Health=50,SeverelyInjured=true}:c).ToList();Stock(w,"player","ointment",1);
            var e=new SimulationEngine(w);Begin(e,I("normal",ActionKind.MedicalTreatment,"herb"));e.Step();
            Check(e.Snapshot().Characters.Single(c=>c.Id=="player") is {Health:70,SeverelyInjured:true},"Ordinary medicine removed severe injury");
            Begin(e,I("ointment-use",ActionKind.UseMedicine,"ointment"));Check(e.Snapshot().Characters.Single(c=>c.Id=="player") is {Health:100,SeverelyInjured:true},"Ointment removed severe injury");
        }),
        ("Life forged quality equipment changes core stats and requires unequip before transfer",()=>{
            var w=World();w.LifeSystem!.Options=w.LifeSystem.Options with {FineChance=0,SuperiorChance=1,QualityChancePerLevel=0};var e=new SimulationEngine(w);
            Begin(e,I("sword",ActionKind.CraftLifeItem,"iron-sword"));Steps(e,3);var g=e.Snapshot().LifeSystem!.Equipment.Single();
            Check(g.Quality==EquipmentQuality.Superior&&g.Attack==9,"Quality stats incorrect");
            var before=CharacterProgression.Stats(e.Snapshot().Characters.Single(c=>c.Id=="player"),w.Advancement);
            Begin(e,I("equip",ActionKind.EquipCraftedItem,g.Id));var a=e.Snapshot().Characters.Single(c=>c.Id=="player");
            Check(CharacterProgression.Stats(a,w.Advancement).Attack==before.Attack+9,"Equipment not applied to core stats");
            Check(ActionValidator.Validate(e.Snapshot(),I("transfer",ActionKind.Transfer,g.Id,"npc:00")) is not null,"Equipped weapon transferred");
            Begin(e,I("unequip",ActionKind.UnequipCraftedItem,g.Id));Begin(e,I("transfer-after",ActionKind.Transfer,g.Id,"npc:00"));
            Check(Inventory.Balance(e.Snapshot(),"npc:00",g.Id)==1&&Inventory.Balance(e.Snapshot(),"player",g.Id)==0,"Equipment duplicated");
            Begin(e,I("armor",ActionKind.CraftLifeItem,"leather-armor"));Steps(e,3);var armor=e.Snapshot().LifeSystem!.Equipment.Single(x=>x.Slot=="armor");
            Begin(e,I("armor-equip",ActionKind.EquipCraftedItem,armor.Id));
            Check(e.Snapshot().Characters.Single(c=>c.Id=="player").EquippedArmorId==armor.Id,"Armor slot missing");
        }),
        ("Life medicine effects freeze with world and continue remaining ticks after combat once",()=>{
            var w=World();Stock(w,"player","bleeding-powder",2);w.Characters=w.Characters.Select(c=>c.Id=="player"?c with {Health=20}:c).ToList();
            w.BoardRules=new(100);w.BoardBattle=new(){Id="medicine-board",Fighters=[new("player",BattleSide.Left,new(0,0),10,1),new("npc:00",BattleSide.Right,new(0,0),10,1)]};
            var e=new SimulationEngine(w);Begin(e,I("powder",ActionKind.UseCombatMedicine,"bleeding-powder"));
            Check(e.Snapshot().Clock.Tick==0&&e.Snapshot().Characters.Single(c=>c.Id=="player").Health==30,"First round medicine timing");
            e.Submit(I("stack",ActionKind.UseCombatMedicine,"bleeding-powder"));Check(!e.Step().Single().Accepted,"Medicine stacking allowed");
            Check(Inventory.Balance(e.Snapshot(),"player","bleeding-powder")==1,"Rejected stack consumed medicine");
            w=e.Snapshot();w.Characters=w.Characters.Select(c=>c.Id=="npc:00"?c with {Health=0}:c).ToList();e=new(w);var resumed=new SimulationEngine(w);
            e.Step();resumed.Step();Check(WorldCodec.Digest(e.Snapshot())==WorldCodec.Digest(resumed.Snapshot()),"Effect resume duplicated");
            Check(e.Snapshot().Characters.Single(c=>c.Id=="player").Health==70&&e.Snapshot().Events.Count(v=>v.Kind=="MedicineEffectTick")==5&&e.Snapshot().LifeSystem!.Effects.Count==0,"Medicine did not total five ticks");
            Check(e.Snapshot().Clock.Tick==5,"World catchup changed by medicine rounds");
            Check(e.Snapshot().Characters.Single(c=>c.Id=="npc:00").SeverelyInjured,"Battle incapacity not marked severe");
        }),
        ("Life NPC independently chooses available medical work using shared rules",()=>{
            var w=World();var player=w.Characters.Single(c=>c.Id=="player");Stock(w,"npc:00","herb",2);
            w.Characters=w.Characters.Select(c=>c.Id=="player"?c with {Health=40}:c.Id=="npc:00"?c with {Health=100,SocialWeight=100,DemoLocationId=player.DemoLocationId,HexPosition=player.HexPosition}:c with {SocialWeight=0}).ToList();
            var e=new SimulationEngine(w);e.Step(true);e.Step(true);
            Check(e.Snapshot().Events.Any(v=>v.Kind=="MedicalTreatmentCompleted"&&v.Detail.StartsWith("npc:00->player:")),"NPC never chose medicine");
            Check(e.Snapshot().Characters.Single(c=>c.Id=="npc:00").LifeSkills!.MedicineExperience>0,"NPC medicine bypassed skill accounting");
        }),        ("Life advanced quality chance increases while preserving deterministic saves",()=>{
            var e=new SimulationEngine(World());Begin(e,I("ongoing",ActionKind.CraftLifeItem,"leather-armor"));var resumed=new SimulationEngine(e.Snapshot());
            Steps(e,3);Steps(resumed,3);Check(WorldCodec.Digest(e.Snapshot())==WorldCodec.Digest(resumed.Snapshot()),"Quality rerolled on load");
            int lowSuperior=0,highSuperior=0;
            var seedSource=new SeededRandom(12345);
            for(int seed=1;seed<=12;seed++)
            {
                seedSource.NextUInt32();
                foreach(bool high in new[]{false,true})
                {
                    var trial=World();trial.RandomState=seedSource.State;
                    if(high)trial.Characters=trial.Characters.Select(c=>c.Id=="player"?c with {LifeSkills=new(0,0,10000)}:c).ToList();
                    var run=new SimulationEngine(trial);Begin(run,I("quality",ActionKind.CraftLifeItem,"iron-sword"));Steps(run,3);
                    if(run.Snapshot().LifeSystem!.Equipment.Single().Quality==EquipmentQuality.Superior){if(high)highSuperior++;else lowSuperior++;}
                }
            }
            Check(highSuperior>lowSuperior,"Higher smithing did not improve high-quality chance in paired seeds");
            var noResources=World();noResources.Ledger.RemoveAll(l=>l.To=="player"&&l.ResourceId=="iron-material");
            Check(ActionValidator.Validate(noResources,I("noiron",ActionKind.CraftLifeItem,"iron-sword")) is not null,"Missing finite iron accepted");
        })
    };
}
