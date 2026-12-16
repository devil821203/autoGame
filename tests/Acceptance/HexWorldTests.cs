using Cultivation.AI;
using Cultivation.Domain;
using Cultivation.Simulation;
using Cultivation.Persistence;
using System.Text.Json.Nodes;

internal static class HexWorldTests
{
    private sealed class GatherAtGarden : IActionPlanner
    {
        public IReadOnlyList<ScoredAction> Evaluate(LocalObservation o) =>
            [new(new("garden-plan", o.Actor.Id, "grove", "herb", 1, 0, DecisionSource.Player, ActionKind.SectGather),
                1_000_000, "Use the completed local herb facility"),
             new(new("fallback-transfer", o.Actor.Id, "sect", "spirit-stone", 1, 0, DecisionSource.Player, ActionKind.Transfer), 1, "Contribute one coin")];
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Reject(WorldState world)
    { try { _ = new SimulationEngine(world); } catch (InvalidDataException) { return; } throw new Exception("Corrupt hex state accepted"); }
    private static ActionIntent Travel(string id, string target, string actor = "player", DecisionSource source = DecisionSource.Player) =>
        new(id, actor, target, "travel", 1, 0, source, ActionKind.Travel);
    private static ActionIntent Build(WorldState w, string id, HexCoord at, string actor = "player", DecisionSource source = DecisionSource.Player) =>
        new(id, actor, at.ToString(), "spirit-stone", w.HexMap!.BuildingDefinitions[0].Cost, 0, source,
            ActionKind.ConstructBuilding, MissionId: w.HexMap.BuildingDefinitions[0].Id, OrganizationId: "sect");

    private static void VerifyHostedClanBuilding(WorldState founded, OrganizationState organization, string founder)
    {
        var world = WorldCodec.Clone(founded);
        var map = world.HexMap!;
        var village = map.Sites.First(site => site.Kind == SiteKind.Village &&
            RegionGeometry.At(map, site.Anchor)?.Id == organization.RegionId);
        var settlement = world.Settlements.Single(item => item.SiteId == village.Id);
        int actor = world.Characters.FindIndex(member => member.Id == founder);
        world.Characters[actor] = world.Characters[actor] with
        {
            HexPosition = village.Anchor,
            DemoLocationId = RegionGeometry.LocalPlace(map, village.Anchor)
        };
        var siteRules = world.OrganizationSiteRules!;
        long otherInfluence = checked(settlement.AutonomousInfluence + settlement.Influence.Values.Sum());
        long points = world.SettlementRules!.MaterialInfluence;
        long support = checked(4 * otherInfluence / points + 2);
        world.Ledger.Add(new(world.NextSequence++, 0, "clan-branch-setup-cash", "$genesis", organization.Id,
            "spirit-stone", siteRules.ConstructionStones, "Genesis"));
        world.Ledger.Add(new(world.NextSequence++, 0, "clan-branch-setup-wood", "$genesis", organization.Id,
            "wood", checked(siteRules.ConstructionWood + support), "Genesis"));
        var branch = new ActionIntent("clan-hosted-branch", founder, settlement.Id, "Branch", 1, 0,
            DecisionSource.Player, ActionKind.CreateOrganizationSite, OrganizationId: organization.Id);
        Check(ActionValidator.Validate(world, branch)?.Contains("permission", StringComparison.OrdinalIgnoreCase) == true,
            "A clan could build inside an independent village before gaining local permission.");
        var engine = new SimulationEngine(world);
        var permit = engine.ExecutePlayerActivity(branch with { Id = "clan-hosted-support", Kind = ActionKind.SupportSettlement,
            ResourceId = "wood", Quantity = support });
        Check(permit.Accepted, permit.Reason);
        var allowed = engine.Snapshot();
        var before = allowed.Settlements.Single(item => item.Id == settlement.Id);
        Check(SettlementInfluenceShare.Read(before).Any(share => share.OrganizationId == organization.Id && share.MeetsPolicyThreshold),
            "Real material support did not establish the existing policy threshold.");
        var opened = engine.ExecutePlayerActivity(branch);
        Check(opened.Accepted, opened.Reason);
        var saved = WorldCodec.Clone(engine.Snapshot());
        var hosted = saved.OrganizationSites.Single(site => site.OrganizationId == organization.Id && site.SettlementId == settlement.Id);
        WorldIntegrity.Validate(saved);
        Check(hosted.Kind == OrganizationSiteKind.Branch &&
            saved.OrganizationSiteReceipts.Count(receipt => receipt.SiteId == hosted.Id) == 1 &&
            saved.Ledger.Count(row => row.ActionId == branch.Id && row.From == organization.Id && row.To == "consumed") == 2 &&
            saved.Settlements.Single(item => item.Id == settlement.Id).OrganizationId == settlement.OrganizationId &&
            saved.HexMap!.Sites.Count == map.Sites.Count &&
            saved.HexMap.Sites.Count(site => site.Kind == SiteKind.Clan && site.OrganizationId == organization.Id) == 1 &&
            saved.Characters.Count == world.Characters.Count,
            "The paid village branch became a second independent center, changed village ownership, or added population.");
    }

    private static void CheckClanPopulationRecruitment(WorldState founded, OrganizationState organization, string founder, string parent)
    {
        const string residentId = "abstract-household-child";
        var baseWorld = WorldCodec.Clone(founded);
        var map = baseWorld.HexMap!;
        var region = map.Regional!.Regions[0];
        var site = map.Sites.Single(item => item.Anchor == region.Town && item.Kind is SiteKind.Village or SiteKind.Town);
        var settlement = baseWorld.Settlements.Single(town => town.SiteId == site.Id);
        int index = baseWorld.Characters.FindIndex(actor => actor.Id == founder);
        baseWorld.Characters[index] = baseWorld.Characters[index] with
        {
            HexPosition = site.Anchor, RegionId = region.Id, DemoLocationId = RegionGeometry.LocalPlace(map, site.Anchor), Reputation = 0
        };
        var staffed = settlement.Buildings.First(building => building.EmployeeCount > 0);
        settlement.Buildings[settlement.Buildings.IndexOf(staffed)] = staffed with { EmployeeCount = 0 };
        baseWorld.Ledger.Add(new(baseWorld.NextSequence++, baseWorld.Clock.Tick, "family-fixture-funds", "$genesis",
            organization.Id, "spirit-stone", 200, "Genesis"));
        var invite = new ActionIntent("family-recruit-candidate", founder, settlement.Id, "recruit", 1, 0,
            DecisionSource.Player, ActionKind.RecruitOrganizationMember, OrganizationId: organization.Id);
        Check(ActionValidator.Validate(baseWorld, invite)?.Contains("世家候選人", StringComparison.Ordinal) == true,
            "A clan order accepted generic unregistered population");

        var ages = baseWorld.SettlementDailyEconomy!.Ages!;
        int age = settlement.ResidentsByAge!.First(group => SettlementDemographics.IsWorkingAge(ages, group.Key)).Key;
        long birthYear = CalendarCalculator.Year(baseWorld.Clock.Tick, baseWorld.Time!.Rules) - age;
        var family = organization.ClanIdentity!;
        baseWorld.ClanPeople!.Add(new(residentId, family.FamilyId, family.Surname, 1, FirstParentId: parent)
        {
            Residence = new(settlement.Id, birthYear)
        });

        foreach (bool consent in new[] { false, true })
        {
            var fixture = WorldCodec.Clone(baseWorld);
            fixture.DemoVillageRecruitment = new()
            {
                Rules = fixture.DemoVillageRecruitment!.Rules with { BaseConsentPercent = consent ? 95 : 5 }
            };
            var engine = new SimulationEngine(fixture);
            Check(ActionValidator.Validate(engine.Snapshot(), invite) is null,
                ActionValidator.Validate(engine.Snapshot(), invite) ?? "The proven local resident was unavailable");
            engine.Submit(invite);
            for (int step = 0; step < 5 && engine.Snapshot().DemoVillageRecruitment!.Attempts.Count == 0; step++)
                engine.AdvanceTo(engine.WorldTimeSeconds!.Value + DiscreteTime.SecondsPerStep(fixture));
            var saved = WorldCodec.Deserialize(WorldCodec.Serialize(engine.Snapshot()));
            WorldIntegrity.Validate(saved);
            var result = saved.DemoVillageRecruitment!.Attempts.Single();
            var village = saved.Settlements.Single(town => town.Id == settlement.Id);
            var person = saved.ClanPeople!.Single(item => item.Id == residentId);
            int converted = consent ? 1 : 0;
            Check(result.Accepted == consent && result.ClanPersonId == residentId && result.Age == age &&
                village.Population == settlement.Population - converted &&
                village.ResidentsByAge!.GetValueOrDefault(age) == settlement.ResidentsByAge!.GetValueOrDefault(age) - converted &&
                saved.Characters.Count == fixture.Characters.Count + converted &&
                saved.Ledger.Count(entry => entry.ActionId == invite.Id && entry.Reason == "MemberRecruitmentFee") == converted,
                $"Clan offer did not move population and collect fees exactly once at roll {result.Roll}");
            Check(consent ? person.CharacterId == saved.MemberRecruitments.Single().MemberId : person.CharacterId is null,
                "A declined candidate spawned an actor or the accepted candidate lost its lineage");
            Check(ActionValidator.Validate(saved, invite with { Id = "repeat-family-candidate" }) is not null,
                "The same resident qualified twice during a single window");
            saved.DemoVillageRecruitment.Attempts[0] = result with { ClanPersonId = parent };
            Reject(saved);
        }
    }

    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("QT-H02 only the managed Demo organization has a dedicated courtyard", () =>
        {
            var config = GameConfiguration.Find();
            var roles = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath);
            var wanderer = PlayableDemoScenario.Create("Shared site views", 73419, roles.Single(role => role.Id == "wanderer"), config);
            Check(wanderer.HexMap!.LocalSites?.Count is null or 0 &&
                wanderer.HexMap.Sites.All(site => !SceneSites.ShowsDedicatedScene(wanderer, site.Id)),
                "An independent character generated or acquired private organization scenes");
            var leader = PlayableDemoScenario.Create("Managed courtyard", 73419, roles.Single(role => role.Id == "sect-leader"), config);
            var map = leader.HexMap!;
            var home = SceneSites.PlayerManagedSite(leader)!;
            var guest = map.Sites.First(site => site.OrganizationId is not null && site.OrganizationId != home.OrganizationId);
            Check(map.LocalSites!.Single().SiteId == home.Id && !SceneSites.ShowsDedicatedScene(leader, guest.Id),
                "Non-player organizations received permanent maps");
            var existing = System.Text.Json.JsonSerializer.Serialize(map.LocalSites);
            map.LocalSites = null;
            var engine = new SimulationEngine(leader);
            var before = engine.Snapshot();
            engine.PreparePlayerCourtyard(guest.Id);
            Check(WorldCodec.Digest(engine.Snapshot()) == WorldCodec.Digest(before), "A guest visit generated a courtyard");
            engine.PreparePlayerCourtyard(home.Id);
            var generated = engine.Snapshot();
            Check(System.Text.Json.JsonSerializer.Serialize(generated.HexMap!.LocalSites) == existing && generated.RandomState == before.RandomState,
                "Generating the authorized layout changed its terrain identity or world RNG");
            var restored = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(generated)));
            restored.PreparePlayerCourtyard(home.Id);
            Check(WorldCodec.Digest(restored.Snapshot()) == WorldCodec.Digest(generated), "Reentering replaced the saved layout");

            generated.HexMap.DemoCourtyardRadius = null;
            var entrance = new LocalCell(0, 0);
            generated.HexMap.LocalSites!.Add(new LocalConstruction(guest.Id, [entrance], entrance).Snapshot());
            restored = new SimulationEngine(generated);
            restored.PreparePlayerCourtyard(guest.Id);
            Check(restored.Snapshot().HexMap!.LocalSites!.Count == 2 && !SceneSites.ShowsDedicatedScene(generated, guest.Id),
                "A historical non-player layout was exposed or discarded");
        }),
        ("QT-F01 standalone centers reject distance two and allow distance three before other checks", () =>
        {
            HexCoord[] existing = [new(-1, 0), new(6, 0)];
            Check(!SceneSites.AllowsIndependentCenter(new(1, 0), existing) &&
                !SceneSites.AllowsIndependentCenter(new(4, 0), existing) &&
                SceneSites.AllowsIndependentCenter(new(2, 0), existing),
                "Placement did not check neighboring centers across the origin and region boundary");
        }),
        ("QT-F01 playable standalone site establishment shares the distance guard and preserves rejection state", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var baseline = PlayableDemoScenario.Create("據點距離", 73419, role, config);
            foreach (int distance in new[] { 2, 3 })
            {
                var world = WorldCodec.Clone(baseline);
                var map = world.HexMap!;
                var org = world.Organizations.Single(item => item.Id == "sect");
                var layout = map.Sites.First(site => site.OrganizationId == org.Id);
                var centers = map.Sites.Select(site => site.Anchor).ToArray();
                var cell = map.Tiles.First(tile =>
                    tile.PlaceId is null && tile.Settlement is null && tile.LocalOrganizationId is null &&
                    HexNavigation.Passable(tile) && RegionGeometry.At(map, tile.Coord)?.Id == org.RegionId &&
                    !world.Settlements.Any(settlement => settlement.Territory.Contains(tile.Coord)) &&
                    !map.Buildings.Any(building => building.Coord == tile.Coord) &&
                    centers.Min(center => center.DistanceTo(tile.Coord)) == distance);
                map.Tiles[map.Tiles.IndexOf(cell)] = cell with { LocalOrganizationId = org.Id };
                int leaderIndex = world.Characters.FindIndex(actor => actor.Id == org.LeaderId);
                var leader = world.Characters[leaderIndex] with
                {
                    HexPosition = cell.Coord, DemoLocationId = cell.Coord.ToString()
                };
                world.Characters[leaderIndex] = leader;
                var engine = new SimulationEngine(world);
                string before = WorldCodec.Digest(engine.Snapshot());
                var site = layout with { Id = "fixture-standalone", Anchor = cell.Coord };
                bool placed = engine.EstablishHexSite(site, "fixture-establishment", leader.Id);
                Check(placed == (distance == 3), $"Unexpected result for standalone distance {distance}");
                if (!placed) Check(WorldCodec.Digest(engine.Snapshot()) == before, "Rejected site changed the world");
            }
        }),
        ("QT-E02 independent founding uses real payment, the founder's land and each supported template", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("創立組織驗收", 73419, role, config);
            var map = world.HexMap!;
            string founder = world.ControlledCharacterId;
            int index = world.Characters.FindIndex(actor => actor.Id == founder);
            var actor = world.Characters[index];
            var local = map.Regional!.Regions[0];
            HexCoord Cell(int distance) => map.Tiles.First(tile => tile.PlaceId is null && tile.Settlement is null &&
                tile.LocalOrganizationId is null && HexNavigation.Passable(tile) &&
                RegionGeometry.At(map, tile.Coord)?.Id == local.Id &&
                !world.Settlements.Any(settlement => settlement.Territory.Contains(tile.Coord)) &&
                !map.Buildings.Any(item => item.Coord == tile.Coord) &&
                map.Sites.Min(site => site.Anchor.DistanceTo(tile.Coord)) == distance).Coord;
            var legal = Cell(3);
            var tooNear = Cell(2);
            world.Characters[index] = actor with { HexPosition = legal, RegionId = local.Id, DemoLocationId = legal.ToString() };
            var costs = world.OrganizationSiteRules!;
            world.Ledger.Add(new(world.NextSequence++, 0, "test-founding-money", "$genesis", founder, "spirit-stone", costs.ConstructionStones, "Genesis"));
            world.Ledger.Add(new(world.NextSequence++, 0, "test-founding-wood", "$genesis", founder, "wood", costs.ConstructionWood, "Genesis"));
            var blocked = new SimulationEngine(world);
            string before = WorldCodec.Digest(blocked.Snapshot());
            Check(blocked.FoundIndependentOrganization(legal, OrganizationKind.Sect, "無突破宗門") is not null &&
                blocked.FoundIndependentOrganization(legal, OrganizationKind.Clan, "無譜系世家") is not null &&
                blocked.FoundIndependentOrganization(legal, OrganizationKind.Gang, " ") is not null &&
                WorldCodec.Digest(blocked.Snapshot()) == before, "A rejected foundation changed land, authority or resources");
            var neighbor = WorldCodec.Clone(world);
            neighbor.Characters[index] = neighbor.Characters[index] with { HexPosition = tooNear, DemoLocationId = tooNear.ToString() };
            Check(new SimulationEngine(neighbor).FoundIndependentOrganization(tooNear, OrganizationKind.Gang, "太鄰近") is not null,
                "Founding bypassed the independent center distance");
            foreach (var kind in new[] { OrganizationKind.Gang, OrganizationKind.Stronghold, OrganizationKind.MerchantGuild, OrganizationKind.School })
            {
                var engine = new SimulationEngine(world);
                string? error = engine.FoundIndependentOrganization(legal, kind, "合法總舵");
                Check(error is null, error ?? "");
                var founded = WorldCodec.Deserialize(WorldCodec.Serialize(engine.Snapshot()));
                WorldIntegrity.Validate(founded);
                var leader = founded.Characters[index];
                var organization = founded.Organizations.Single(item => item.Id == leader.OrganizationId);
                var receipt = organization.Founding!;
                var site = founded.HexMap!.Sites.Single(item => item.Id == receipt.SiteId);
                Check(leader.Position == OrganizationPosition.Leader && organization.Kind == kind &&
                    SceneSites.OrganizationType(site.Kind) == kind && site.Anchor == legal &&
                    founded.HexMap.Tiles.Count(tile => tile.LocalOrganizationId == organization.Id) == 1 &&
                    founded.Settlements.Count == world.Settlements.Count &&
                    Inventory.Balance(founded, founder, "spirit-stone") == Inventory.Balance(world, founder, "spirit-stone") - costs.ConstructionStones &&
                    Inventory.Balance(founded, founder, "wood") == Inventory.Balance(world, founder, "wood") - costs.ConstructionWood &&
                    engine.FoundIndependentOrganization(legal, kind, "重複成立") is not null,
                    "Founding did not pay exactly once or changed other land, institutions or eligibility");
            }
            var cultivation = world.Characters[index].MortalCultivation!;
            world.Characters[index] = world.Characters[index] with
            {
                MortalCultivation = cultivation with
                {
                    Awakening = QiAwakeningStage.Awakened,
                    QiInitiationExperience = world.MortalActionRules!.InitiationExperienceRequired
                }
            };
            world.Time!.DemoLifeRules = world.Time.DemoLifeRules! with { BaseChance = 1, MaximumChance = 1 };
            var breakthrough = new SimulationEngine(world);
            var request = DemoBreakthroughActions.Intent(world, "foundation-first-breakthrough");
            breakthrough.Submit(request);
            breakthrough.AdvanceTo(0);
            var queue = breakthrough.Snapshot().Time!.Deferred.Single(item => item.Intent.Id == request.Id);
            breakthrough.AdvanceTo(queue.DueAtSeconds ?? queue.DueTick * DiscreteTime.SecondsPerStep(world));
            Check(breakthrough.Snapshot().Characters[index].MortalCultivation!.Stage == CultivationStage.Cultivator &&
                breakthrough.FoundIndependentOrganization(legal, OrganizationKind.Sect, "初立宗門") is null,
                "A completed actual breakthrough did not enable legal sect founding.");
            var unbacked = breakthrough.Snapshot();
            int organizationIndex = unbacked.Organizations.FindIndex(item => item.Founding is not null);
            unbacked.Organizations[organizationIndex] = unbacked.Organizations[organizationIndex] with { Founding = null };
            try { WorldIntegrity.Validate(unbacked); throw new Exception("Founding accepted a payment without its receipt."); }
            catch (InvalidDataException) { }
        }),
        ("QT-G05 family founding and recruitment require a true lineage with one named or abstract parent", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("世家族譜驗收", 73419, role, config);
            var map = world.HexMap!;
            var local = map.Regional!.Regions[0];
            var plot = map.Tiles.First(tile => tile.PlaceId is null && tile.Settlement is null && tile.LocalOrganizationId is null &&
                HexNavigation.Passable(tile) && RegionGeometry.At(map, tile.Coord)?.Id == local.Id &&
                !world.Settlements.Any(settlement => settlement.Territory.Contains(tile.Coord)) &&
                !map.Buildings.Any(building => building.Coord == tile.Coord) &&
                SceneSites.AllowsIndependentCenter(tile.Coord, map.Sites.Select(site => site.Anchor))).Coord;
            string founder = world.ControlledCharacterId;
            CharacterState AtPlot(CharacterState actor) => actor with { HexPosition = plot, RegionId = local.Id, DemoLocationId = plot.ToString() };
            int founderIndex = world.Characters.FindIndex(actor => actor.Id == founder);
            world.Characters[founderIndex] = AtPlot(world.Characters[founderIndex]);
            var ages = world.SettlementDailyEconomy!.Ages!;
            var locals = world.Characters.Where(actor => actor.Id != founder && actor.MonsterKind == MonsterKind.None &&
                !actor.Hostile && actor.OrganizationId is null && DemoBreakthroughActions.Life(world, actor) is { } life &&
                SettlementDemographics.IsWorkingAge(ages, life.Age)).Take(2).ToArray();
            foreach (var candidate in locals)
                world.Characters[world.Characters.IndexOf(candidate)] = AtPlot(candidate) with { Name = "林" + candidate.Name };
            var cost = world.OrganizationSiteRules!;
            world.Ledger.Add(new(world.NextSequence++, 0, "clan-money", "$genesis", founder, "spirit-stone", cost.ConstructionStones, "Genesis"));
            world.Ledger.Add(new(world.NextSequence++, 0, "clan-wood", "$genesis", founder, "wood", cost.ConstructionWood, "Genesis"));
            var engine = new SimulationEngine(world);
            const string creedId = "bloodline-tradition";
            var catalog = world.DemoCreeds!;
            var firstCreed = catalog.Definitions.Single(item => item.Id == creedId);
            var otherCreed = firstCreed with { Id = "fixture-creed" };
            var combined = catalog with
            {
                Capacity = new() { [OrganizationKind.Clan] = 2 },
                Definitions = [firstCreed, otherCreed]
            };
            combined.Validate();
            Check(combined.SelectionError(OrganizationKind.Clan, [creedId, otherCreed.Id])?.Contains("互斥", StringComparison.Ordinal) == true,
                "Mutually exclusive creeds were accepted within the capacity");
            var limited = catalog with { Definitions = [firstCreed, otherCreed with { ExclusiveGroup = "fixture-other-group" }] };
            limited.Validate();
            Check(limited.SelectionError(OrganizationKind.Clan, [creedId, otherCreed.Id])?.Contains("容量", StringComparison.Ordinal) == true,
                "Two non-exclusive creeds exceeded the template capacity");
            string initialDigest = WorldCodec.Digest(engine.Snapshot());
            Check(engine.FoundIndependentOrganization(plot, OrganizationKind.Gang, "清河世家", creedIds: [creedId]) is not null &&
                engine.FoundIndependentOrganization(plot, OrganizationKind.Clan, "清河世家", "林", [creedId, creedId]) is not null &&
                WorldCodec.Digest(engine.Snapshot()) == initialDigest,
                "An incompatible or repeated fixed creed mutated the world at founding");
            var error = engine.FoundIndependentOrganization(plot, OrganizationKind.Clan, "清河世家", "林", [creedId]);
            Check(error is null, error ?? "");
            var founded = engine.Snapshot();
            var organization = founded.Organizations.Single(org => org.Founding?.FounderId == founder);
            var family = organization.ClanIdentity!;
            var lineage = founded.ClanPeople!;
            Check(family.Surname == "林" && lineage.Single().CharacterId == founder && organization.CreedIds!.SequenceEqual([creedId]) &&
                founded.HexMap!.Sites.Single(site => site.OrganizationId == organization.Id).Kind == SiteKind.Clan,
                "The founder did not establish a unique lineage at the registered site.");
            VerifyHostedClanBuilding(founded, organization, founder);
            var unrelated = new ActionIntent("same-name-unrelated", founder, locals[0].Id, "social", 1, 0,
                DecisionSource.Player, ActionKind.InviteRecruit);
            Check(ActionValidator.Validate(founded, unrelated)?.Contains("同族父母", StringComparison.Ordinal) == true,
                "A matching surname alone passed the family recruitment gate.");
            const string parent = "abstract-fixture-parent";
            lineage.Add(new(parent, family.FamilyId, family.Surname, 0));
            lineage.Add(new("named-child-lineage", family.FamilyId, family.Surname, 1,
                CharacterId: locals[1].Id, SecondParentId: parent));
            CheckClanPopulationRecruitment(founded, organization, founder, parent);
            var invite = unrelated with { Id = "clan-recruitment", TargetId = locals[1].Id };
            engine = new SimulationEngine(founded);
            engine.Submit(invite);
            long step = DiscreteTime.SecondsPerStep(founded);
            engine.AdvanceTo(step);
            engine.Submit(new("clan-recruitment-consent", locals[1].Id, founder, "social", 1, 0,
                DecisionSource.Npc, ActionKind.AcceptSocialOffer, SocialOfferId: invite.Id));
            engine.AdvanceTo(2 * step);
            var joined = WorldCodec.Deserialize(WorldCodec.Serialize(engine.Snapshot()));
            WorldIntegrity.Validate(joined);
            Check(joined.Characters.Single(actor => actor.Id == locals[1].Id).OrganizationId == organization.Id &&
                joined.Characters.Count == world.Characters.Count && joined.ClanPeople!.Single(person => person.Id == parent).CharacterId is null,
                "A verified abstract parent did not qualify the named candidate or created another person.");
            var relation = joined.Relationships.Single(row => row.FromId == founder && row.ToId == locals[1].Id);
            var normal = SocialRelationshipValues.Current(joined, relation);
            var effective = SocialRelationshipValues.Effective(joined, relation);
            var member = joined.Characters.Single(actor => actor.Id == locals[1].Id);
            var treatment = joined.SocialRules!.MemberTreatment!;
            int baseLoyalty = member.MemberExperience?.Loyalty ?? treatment.StartingLoyalty;
            var recognition = joined.DemoCreeds!.Recognition(joined, member);
            Check(recognition is not null && recognition.EffectiveLoyalty == Math.Clamp(baseLoyalty + treatment.BenefitLoyalty, 0, 100) &&
                recognition.CreedNames.SequenceEqual([firstCreed.Name]) &&
                joined.DemoCreeds.Recognition(joined, joined.Characters.Single(actor => actor.Id == locals[0].Id)) is null &&
                joined.DemoCreeds.Recognition(joined, member)?.EffectiveLoyalty == recognition.EffectiveLoyalty,
                "Fixed creed recognition did not preserve loyalty or respect family membership.");
            var priorCreed = WorldCodec.Clone(joined);
            priorCreed.DemoCreeds = priorCreed.DemoCreeds! with
            {
                Definitions = [firstCreed with { Version = 1,
                    Effects = firstCreed.Effects.Select(effect => effect with { LoyaltyBenefitUnits = 0 }).ToArray() }]
            };
            priorCreed = WorldCodec.Clone(priorCreed);
            WorldIntegrity.Validate(priorCreed);
            Check(priorCreed.DemoCreeds!.Recognition(priorCreed, member) is null,
                "An older serialized creed gained a new loyalty effect.");
            Check(effective.Affinity == Math.Clamp(normal.Affinity + joined.SocialRules!.AffinityGain, -100, 100) &&
                SocialRelationshipValues.Effective(joined, relation) == effective &&
                SocialRelationshipValues.Effective(joined, new(founder, locals[0].Id)).Affinity == 0 &&
                joined.Relationships.Single(row => row.FromId == founder && row.ToId == locals[1].Id) == relation,
                "The fixed creed stacked in stored relationship values or affected an unrelated resident");
            var incompatible = WorldCodec.Clone(joined);
            int recorded = incompatible.Organizations.FindIndex(org => org.Id == organization.Id);
            incompatible.Organizations[recorded] = incompatible.Organizations[recorded] with { CreedIds = ["invented-creed"] };
            Reject(incompatible);
            var removeCreed = new ActionIntent("clan-remove-creed", founder, organization.Id, "organization", 1, 0,
                DecisionSource.Player, ActionKind.SetOrganizationPolicy,
                Policy: new(organization.Id) { CreedSelection = [] });
            Check(ActionValidator.Validate(joined, removeCreed with { ActorId = locals[1].Id, Source = DecisionSource.Npc }) is not null,
                "A member without leadership could alter the organization's creed");
            engine = new SimulationEngine(joined);
            engine.Submit(removeCreed);
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value + step);
            var changed = engine.Snapshot();
            Check(changed.Organizations.Single(org => org.Id == organization.Id).CreedIds is null &&
                changed.Events.Count(entry => entry.ActionId == removeCreed.Id && entry.Kind == "OrganizationCreedsChanged") == 1 &&
                SocialRelationshipValues.Effective(changed, relation) == SocialRelationshipValues.Current(changed, relation) &&
                changed.DemoCreeds!.Recognition(changed, member) is null &&
                changed.Characters.Single(actor => actor.Id == member.Id).MemberExperience == member.MemberExperience,
                "Authorized removal failed to record its event and recompute the effective relationship");
            joined.ClanPeople!.RemoveAll(person => person.Id == parent);
            try { WorldIntegrity.Validate(joined); throw new Exception("A lost abstract parent was silently accepted."); }
            catch (InvalidDataException) { }
        }),
        ("F47 generated regional settlements keep three hexes across region borders", () =>
        {
            foreach (ulong seed in Enumerable.Range(1, 32).Select(value => (ulong)value))
            {
                var map = RegionalWorldScenario.Create(seed: seed).HexMap!;
                var settlements = map.Sites.Where(site => site.Kind is SiteKind.Village or SiteKind.Town or SiteKind.City)
                    .ToArray();
                foreach (var generated in settlements.Where(site => site.Id.StartsWith("region:", StringComparison.Ordinal)))
                {
                    Check(settlements.Where(site => site.Id != generated.Id)
                        .All(site => site.Anchor.DistanceTo(generated.Anchor) >= 3),
                        $"Seed {seed} placed {generated.Id} too close to another settlement");
                    Check(map.Tiles.Any(tile => tile.Coord == generated.Anchor && HexNavigation.Passable(tile)),
                        $"Seed {seed} placed {generated.Id} on impassable terrain");
                }
            }
        }),
        ("F47 a new playable world keeps fixed settlement centers three hexes apart", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var map = PlayableDemoScenario.Create("Settlement spacing", 73419, role, config).HexMap!;
            var settlements = map.Sites.Where(site => site.Kind is SiteKind.Village or SiteKind.Town or SiteKind.City)
                .ToArray();
            for (int index = 0; index < settlements.Length; index++)
                Check(settlements.Take(index).All(site => site.Anchor.DistanceTo(settlements[index].Anchor) >= 3),
                    $"Playable settlement {settlements[index].Id} is too close to another settlement");
        }),
        ("S06 a local spirit vein deposit has a finite independently audited reserve", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("靈石礦驗收", 73419, role);
            var map = world.HexMap!;
            var natural = map.DemoSpiritDeposits!;
            Check(natural.Deposits.Count > 0 && natural.Deposits.All(deposit =>
                map.Tiles.Single(tile => tile.Coord == deposit.Geology).Mountain && deposit.Cell.IsAdjacentTo(deposit.Geology) &&
                deposit.Grade == SpiritualEnergy.BaseLevel(deposit.Geology, map.DemoSpiritField!.Veins) - natural.Rules.MinimumLevel + 1 &&
                deposit.InitialStock == natural.Rules.Reserve(deposit.Grade)), "The seeded world did not form geological deposits");
            map.DemoSpiritDeposits = new()
            {
                Rules = natural.Rules with { FirstGradeReserve = 1, GradeMultiplier = 1 },
                Deposits = natural.Deposits.Select(deposit => deposit with { InitialStock = 1 }).ToList()
            };
            var mine = map.DemoSpiritDeposits.Deposits[0];
            var depositIds = map.DemoSpiritDeposits.Deposits.Select(deposit => deposit.Id).ToHashSet(StringComparer.Ordinal);
            for (int row = 0; row < world.Ledger.Count; row++)
                if (depositIds.Contains(world.Ledger[row].To)) world.Ledger[row] = world.Ledger[row] with { Quantity = 1 };
            int index = world.Characters.FindIndex(person => person.Id == world.ControlledCharacterId);
            var actor = world.Characters[index];
            string stone = MarketOrders.SpiritStoneResource(world)!;
            var mineIntent = new ActionIntent("s06-mineral-last-unit", actor.Id, mine.Id, stone, 1, 0,
                DecisionSource.Player, ActionKind.Gather);
            Check(ActionValidator.Validate(world, mineIntent) is not null, "The player could mine a remotely observed deposit");
            world.Characters[index] = actor with
            {
                HexPosition = mine.Cell, RegionId = RegionGeometry.At(map, mine.Cell)!.Id,
                DemoLocationId = RegionGeometry.LocalPlace(map, mine.Cell)
            };
            var engine = new SimulationEngine(world);
            engine.Submit(mineIntent);
            engine.AdvanceTo(0);
            var pending = engine.Snapshot();
            var work = pending.Scheduled.Single(task => task.Intent.Id == mineIntent.Id);
            long due = work.DueAtSeconds ?? work.DueTick * DiscreteTime.SecondsPerStep(pending);
            Check(Inventory.Balance(pending, mine.Id, stone) == 0 &&
                Inventory.Balance(pending, actor.Id, stone) == 0, "The real last unit was not reserved before settlement");
            var saved = new SimulationEngine(WorldCodec.Clone(pending));
            saved.AdvanceTo(due);
            saved.AdvanceTo(due + world.Time!.Rules.TicksPerDay * DiscreteTime.SecondsPerStep(world));
            var result = saved.Snapshot();
            Check(Inventory.Balance(result, actor.Id, stone) == 1 && Inventory.Balance(result, mine.Id, stone) == 0 &&
                ActionValidator.Validate(result, mineIntent with { Id = "s06-empty-mine" }) is not null &&
                result.Ledger.Count(row => row.ActionId == mineIntent.Id && row.To == actor.Id && row.ResourceId == stone) == 1,
                "Mining regenerated finite stock, missed delivery or duplicated the saved withdrawal");
        }),
        ("S06 a built spirit generator respects the shared reserve and issues only paid conversion", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "sect-leader");
            var world = PlayableDemoScenario.Create("靈氣產生器驗收", 73419, role);
            var leader = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
            string owner = leader.OrganizationId!;
            var map = world.HexMap!;
            var emptyForgery = WorldCodec.Clone(world);
            emptyForgery.Ledger.Add(new(emptyForgery.NextSequence++, 0, "s06-unbacked-generator",
                DemoSpiritGenerators.Source, owner, "spirit-stone", 1, DemoSpiritGenerators.Reason));
            Reject(emptyForgery);
            var definition = map.BuildingDefinitions.Single(item => item.Id == DemoSpiritGeneratorRules.BuildingId);
            var site = map.Tiles.First(tile => tile.LocalOrganizationId == owner && HexNavigation.Passable(tile) &&
                map.Buildings.All(building => building.Coord != tile.Coord));
            foreach (var (item, quantity) in definition.Materials!.Prepend(new("spirit-stone", definition.Cost)))
            {
                long shortage = quantity - Inventory.Balance(world, owner, item);
                if (shortage > 0) world.Ledger.Add(new(world.NextSequence++, 0, $"generator-fixture:{item}",
                    "$genesis", owner, item, shortage, "Genesis"));
            }
            var field = map.DemoSpiritField!;
            field.Cells[site.Coord.ToString()] = new(site.Coord, 0, 0);
            var courtyard = map.Sites.First(place => place.OrganizationId == owner &&
                map.LocalSites!.Any(layout => layout.SiteId == place.Id));
            var layout = map.LocalSites!.Single(item => item.SiteId == courtyard.Id);
            var planner = new LocalConstruction(world, layout);
            var blueprint = layout.Walkable.SelectMany(entry => layout.Walkable
                    .Where(cell => Math.Abs(cell.X - entry.X) + Math.Abs(cell.Y - entry.Y) == 1)
                    .Select(cell => new LocalBlueprint("s06-built-generator", definition.Id, site.Coord, entry, [cell])))
                .First(candidate => planner.Preview(world, candidate) is null);
            var build = new ActionIntent("s06-built-generator", leader.Id, site.Coord.ToString(), "spirit-stone",
                definition.Cost, 0, DecisionSource.Player, ActionKind.ConstructBuilding,
                MissionId: definition.Id, OrganizationId: owner);
            var engine = new SimulationEngine(world);
            Check(engine.PublishConstructionOffer(courtyard.Id, leader.Id, new(blueprint, 10)),
                "The established courtyard did not publish the configured generator");
            string? buildError = ActionValidator.Validate(engine.Snapshot(), build);
            Check(buildError is null, $"The published generator construction was rejected: {buildError}");
            engine.Submit(build);
            long step = DiscreteTime.SecondsPerStep(world);
            long day = world.Time!.Rules.TicksPerDay * step;
            engine.AdvanceTo(day);
            var firstDay = engine.Snapshot();
            Check(firstDay.HexMap!.Buildings.Any(building => building.Id == build.Id && building.Status == BuildingStatus.Complete) &&
                firstDay.Ledger.Any(entry => entry.ActionId == build.Id && entry.Reason == "BuildingConsumed") &&
                firstDay.HexMap.DemoSpiritGenerator!.Receipts.Count == 0,
                $"The generator construction or reserve did not settle at tick {firstDay.Clock.Tick}. " +
                $"Events={string.Join(';', firstDay.Events.Where(item => item.ActionId == build.Id).Select(item => item.Kind + ':' + item.Detail))}");
            engine.AdvanceTo(day * 2);
            var nextDay = engine.Snapshot();
            var receipt = nextDay.HexMap!.DemoSpiritGenerator!.Receipts.Single();
            string resource = MarketOrders.SpiritStoneResource(nextDay)!;
            Check(receipt is { Before: 40, Remaining: 25, SpiritStones: 3 } &&
                nextDay.HexMap.DemoSpiritField!.Cells[site.Coord.ToString()].Remaining == 25 &&
                nextDay.Ledger.Count(row => row.From == DemoSpiritGenerators.Source && row.ResourceId == resource &&
                    row.To == owner && row.Quantity == 3) == 1, "Paid output did not match the exact draw from the shared pool");
            string savePath = Path.Combine(Path.GetTempPath(), $"s06-generator-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(savePath);
                store.Save(savePath, nextDay);
                var resumed = new SimulationEngine(store.Load(savePath));
                resumed.AdvanceTo(day * 2);
                Check(resumed.Snapshot().HexMap!.DemoSpiritGenerator!.Receipts.Count == 1 &&
                    WorldCodec.Digest(resumed.Snapshot()) == WorldCodec.Digest(nextDay),
                    "Replaying the day's SQLite checkpoint changed the stock or repeated its output");
            }
            finally
            {
                if (File.Exists(savePath)) File.Delete(savePath);
            }
            var forged = WorldCodec.Clone(nextDay);
            int index = forged.Ledger.FindIndex(item => item.From == DemoSpiritGenerators.Source);
            forged.Ledger[index] = forged.Ledger[index] with { Quantity = 4 };
            Reject(forged);
        }),
        ("S07 local spirit storage and daily recovery adjust danger without altering legacy snapshots", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var fresh = PlayableDemoScenario.Create("靈氣危險驗收", 73419, role);
            var map = fresh.HexMap!;
            var field = map.DemoSpiritField!;
            var tile = map.Tiles.Single(item => item.Coord == map.DemoSpiritDeposits!.Deposits[0].Cell);
            var rules = map.DemoWildlifeDanger!;
            var legacy = WorldCodec.Clone(fresh);
            legacy.HexMap!.DemoWildlifeDanger = rules with { DangerPerSpiritLevel = 0 };
            int baseDanger = DemoWildlifeDanger.At(legacy, tile)!.Value;
            int fullGrade = SpiritualEnergy.BaseLevel(tile.Coord, field.Veins);
            int fullDanger = DemoWildlifeDanger.At(fresh, tile)!.Value;
            Check(rules.DangerPerSpiritLevel == 4 && fullDanger == Math.Min(100, baseDanger + 4 * fullGrade) &&
                fullDanger > baseDanger, "Real concentrated spirit did not increase local danger");
            field.Cells[tile.Coord.ToString()] = new(tile.Coord, 0, 0);
            Check(DemoWildlifeDanger.At(fresh, tile) == baseDanger &&
                DemoWildlifeDanger.At(fresh, map.Tiles.First(HexNavigation.IsWater)) == 0,
                "An empty field changed baseline danger or allowed danger on water");
            var engine = new SimulationEngine(WorldCodec.Clone(fresh));
            long nextDay = fresh.Time!.Rules.TicksPerDay * DiscreteTime.SecondsPerStep(fresh);
            engine.AdvanceTo(nextDay);
            var tomorrow = engine.Snapshot();
            int recoveredGrade = SpiritualEnergy.ReadField(tomorrow.HexMap!.DemoSpiritField!, tile.Coord, 1).EffectiveLevel;
            int recoveredDanger = DemoWildlifeDanger.At(tomorrow, tile)!.Value;
            Check(recoveredGrade > 0 && recoveredDanger == Math.Min(100, baseDanger + 4 * recoveredGrade) &&
                recoveredDanger <= fullDanger && WorldCodec.Clone(legacy).HexMap!.DemoWildlifeDanger!.DangerPerSpiritLevel == 0,
                "Danger did not follow recovered local storage or the old rule changed during restore");
        }),
        ("S07 daily danger spreads a real den and clearing its wolf closes that source after reload", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("巢穴擴散驗收", 73419, role);
            var map = world.HexMap!;
            var original = map.NodeHistory!.Single(node => node.Kind == HexWorldNodeKind.MonsterDen);
            var rules = map.DemoWildlifeDanger!;
            Check(rules.DenGrowth is { MinimumDanger: 48, MaximumActiveDensPerRegion: 2 },
                "The new Demo did not load den growth");
            map.DemoWildlifeDanger = rules with { Plains = 25 };
            var legacy = WorldCodec.Clone(world);
            legacy.HexMap!.DemoWildlifeDanger = rules with { DenGrowth = null };
            long day = world.Time!.Rules.TicksPerDay * DiscreteTime.SecondsPerStep(world);
            var baseline = new SimulationEngine(legacy);
            baseline.AdvanceTo(day);
            Check(baseline.Snapshot().HexMap!.NodeHistory!.Count(node => node.Kind == HexWorldNodeKind.MonsterDen) == 1,
                "Loading an old den snapshot enabled new dens");
            var engine = new SimulationEngine(world);
            engine.AdvanceTo(day);
            var expanded = engine.Snapshot();
            var found = expanded.HexMap!.NodeHistory!.Single(node => node.Id.StartsWith("wild-den:", StringComparison.Ordinal));
            var tile = map.Tiles.Single(item => item.Coord == found.Anchor);
            var wolf = expanded.Characters.Single(actor => expanded.HexMap.EcologyCombatants!.GetValueOrDefault(actor.Id) == found.SourceId);
            Check(found.Anchor.IsAdjacentTo(original.Anchor) && tile.LocalOrganizationId is null &&
                DemoWildlifeDanger.At(world, tile) >= rules.DenGrowth!.MinimumDanger && wolf.HexPosition == found.Anchor &&
                expanded.Events.Count(item => item.Kind == "WildDenFounded" && item.Detail == found.Id) == 1,
                "The new den did not form once from dangerous unprotected neighboring terrain");
            var forged = WorldCodec.Clone(expanded);
            int nodeIndex = forged.HexMap!.NodeHistory!.FindIndex(node => node.Id == found.Id);
            forged.HexMap.NodeHistory[nodeIndex] = found with { SourceId = original.SourceId };
            Reject(forged);

            int index = expanded.Characters.FindIndex(actor => actor.Id == expanded.ControlledCharacterId);
            var player = expanded.Characters[index] with
            {
                HexPosition = found.Anchor, DemoLocationId = wolf.DemoLocationId, RegionId = wolf.RegionId, BaseAttack = 60
            };
            expanded.Characters[index] = player;
            string path = Path.Combine(Path.GetTempPath(), $"s07-grown-den-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(path);
                store.Save(path, expanded);
                var loaded = new SimulationEngine(store.Load(path));
                var engage = new ActionIntent("s07-clear-grown-den", player.Id, wolf.Id, "combat", 1, 0,
                    DecisionSource.Player, ActionKind.Engage);
                loaded.Submit(engage);
                loaded.AdvanceTo(day);
                Check(loaded.Snapshot().BoardBattle is { Phase: BoardBattlePhase.Active },
                    "The new den did not use the normal local battle");
                for (int round = 0; round < world.Time.Rules.MaximumBattleRounds &&
                    loaded.Snapshot().BoardBattle!.Phase == BoardBattlePhase.Active; round++)
                    loaded.Step();
                var cleared = loaded.Snapshot();
                Check(cleared.HexMap!.NodeHistory!.Single(node => node.Id == found.Id).ClosedAt.HasValue &&
                    cleared.HexMap.Ecology!.Populations.Single(population => population.Id == found.SourceId).Count == 0 &&
                    DemoWildlifeDanger.At(cleared, tile) < DemoWildlifeDanger.At(expanded, tile) &&
                    cleared.Events.Count(item => item.Kind == "MonsterDenClosed" && item.Detail == found.Id) == 1,
                    "The real battle did not stop the same den source exactly once");
                loaded.AdvanceTo(day * 2);
                var nextDay = loaded.Snapshot();
                Check(nextDay.HexMap!.NodeHistory!.Count(node =>
                    node.Anchor == found.Anchor && node.Kind == HexWorldNodeKind.MonsterDen) == 1,
                    "A cleared den was recreated at the same location");
                foreach (var snapshot in new[] { expanded, cleared, nextDay })
                {
                    var survey = DemoWildlifeDanger.SurveyLand(snapshot).ToArray();
                    Check(survey.Length == snapshot.HexMap!.Tiles.Count(item => !HexNavigation.IsWater(item)) &&
                        survey.All(row => DemoWildlifeDanger.At(snapshot, row.Tile) == row.Danger),
                        "The batched danger survey changed a land tile's danger before or after den closure");
                }
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }),
        ("S07 periodically forms a habitat den only where actual ambient danger supports it", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            foreach (ulong seed in new ulong[] { 73419, 73420 })
            {
                var world = PlayableDemoScenario.Create("棲地巢穴驗收", seed, role);
                var map = world.HexMap!;
                var rules = map.DemoWildlifeDanger!;
                var growth = rules.DenGrowth!;
                Check(growth.Ambient is { MinimumDanger: 17, CheckEveryDays: 30 }, "The habitat rules did not load");
                map.DemoWildlifeDanger = rules with { DenGrowth = growth with { Ambient = growth.Ambient! with { CheckEveryDays = 2 } } };
                var original = map.NodeHistory!.Single(node => node.Kind == HexWorldNodeKind.MonsterDen);
                long day = world.Time!.Rules.TicksPerDay * DiscreteTime.SecondsPerStep(world);
                var engine = new SimulationEngine(world);
                engine.AdvanceTo(day);
                var before = engine.Snapshot();
                Check(before.HexMap!.NodeHistory!.All(node => !node.Id.StartsWith("wild-den:", StringComparison.Ordinal)),
                    "The world seeded a den before the configured habitat check");

                var depleted = WorldCodec.Clone(before);
                var field = depleted.HexMap!.DemoSpiritField!;
                foreach (var tile in depleted.HexMap.Tiles.Where(tile => HexNavigation.Passable(tile)))
                    if (SpiritualEnergy.BaseLevel(tile.Coord, field.Veins) > 0)
                        field.Cells[tile.Coord.ToString()] = new(tile.Coord, 0, 1);
                var control = new SimulationEngine(depleted);
                control.AdvanceTo(day * 2);
                Check(control.Snapshot().HexMap!.NodeHistory!.All(node => !node.Id.StartsWith("wild-den:", StringComparison.Ordinal)),
                    "The world seeded an ambient den without the necessary local spirit");

                engine.AdvanceTo(day * 2);
                var founded = engine.Snapshot();
                var den = founded.HexMap!.NodeHistory!.Single(node => node.Id.StartsWith("wild-den:", StringComparison.Ordinal));
                var selected = founded.HexMap.Tiles.Single(tile => tile.Coord == den.Anchor);
                Check(!den.Anchor.IsAdjacentTo(original.Anchor) && selected.LocalOrganizationId is null &&
                    DemoWildlifeDanger.AmbientAt(founded.HexMap, selected, rules, 2) >= 17 &&
                    founded.Characters.Any(actor => actor.HexPosition == den.Anchor && actor.DemoWolfRank >= 3),
                    "A real habitat did not found its own persistent, ranked wolf den");
            }
        }),
        ("S07 locally accepted wolf commission rewards actual den clearance once and lowers travel danger", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "disciple");
            var world = PlayableDemoScenario.Create("清剿委託驗收", 73419, role);
            var player = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
            var wolf = world.Characters.Single(actor => actor.MonsterKind == MonsterKind.Wolf);
            var den = world.HexMap!.NodeHistory!.Single(node => node.Kind == HexWorldNodeKind.MonsterDen);
            var denTile = world.HexMap.Tiles.Single(tile => tile.Coord == den.Anchor);
            int danger = DemoWildlifeDanger.At(world, denTile)!.Value;
            var engine = new SimulationEngine(world);
            engine.AdvanceTo(DiscreteTime.SecondsPerStep(world));
            var board = engine.Snapshot();
            var hunt = board.Hunts.Single(mission => mission.Target == MonsterKind.Wolf && mission.OrganizationId == player.OrganizationId);
            var accept = new ActionIntent("local-wolf-commission", player.Id, hunt.Id,
                "combat", 1, 0, DecisionSource.Player, ActionKind.AcceptHunt);
            Check(ActionValidator.Validate(board, accept) is null, "The sect board did not offer its current wolf commission");
            var remote = WorldCodec.Clone(board);
            int index = remote.Characters.FindIndex(actor => actor.Id == player.Id);
            remote.Characters[index] = remote.Characters[index] with { HexPosition = den.Anchor, DemoLocationId = "dungeon" };
            Check(ActionValidator.Validate(remote, accept) is not null &&
                ExpeditionObservations.Observe(remote, remote.Characters[index])?.Hunts.All(notice => notice.Id != hunt.Id) == true,
                "A remote actor could newly accept or plan an unaccepted commission");

            var submitted = engine.ExecutePlayerActivity(accept);
            var accepted = engine.Snapshot();
            Check(submitted.Accepted && accepted.Hunts.Single(mission => mission.Id == hunt.Id).Participants.Count(id => id == player.Id) == 1,
                $"The on-site commission did not become an accepted contract: {submitted.Reason}");
            var travel = Travel("travel-to-commission-den", den.Anchor.ToString(), player.Id);
            engine.Submit(travel);
            long duration = HexNavigation.Duration(accepted, accepted.Characters[index], travel.TargetId) * DiscreteTime.SecondsPerStep(accepted);
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value + duration);
            var arrived = engine.Snapshot();
            Check(arrived.Characters[index].HexPosition == den.Anchor &&
                ExpeditionObservations.Observe(arrived, arrived.Characters[index])?.Hunts.Any(notice => notice.Id == hunt.Id && notice.Accepted) == true,
                "Travel lost the accepted commission or did not reach the den");

            long contribution = Inventory.Balance(arrived, player.Id, "contribution");
            var fight = new ActionIntent("commission-den-battle", player.Id, wolf.Id, "combat", 1, 0,
                DecisionSource.Player, ActionKind.Engage);
            engine.Submit(fight);
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value);
            var reserved = engine.Snapshot();
            Check(reserved.BoardBattle is { Phase: BoardBattlePhase.Active }, "The actual den encounter did not start");
            string path = Path.Combine(Path.GetTempPath(), $"s07-commission-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(path);
                store.Save(path, reserved);
                var loaded = new SimulationEngine(store.Load(path));
                for (int round = 0; round < reserved.Time!.Rules.MaximumBattleRounds &&
                    loaded.Snapshot().BoardBattle!.Phase == BoardBattlePhase.Active; round++)
                    loaded.Step(true);
                var cleared = loaded.Snapshot();
                Check(cleared.Hunts.Single(mission => mission.Id == hunt.Id).Kills == 1 &&
                    cleared.HuntReceipts.Count(receipt => receipt.CombatId == fight.Id && receipt.MissionId == hunt.Id) == 1 &&
                    Inventory.Balance(cleared, player.Id, "contribution") == contribution + hunt.RewardPerKill &&
                    cleared.HexMap!.NodeHistory!.Single(node => node.Id == den.Id).ClosedAt.HasValue &&
                    DemoWildlifeDanger.At(cleared, denTile) < danger, "The hunt reward, den closure and travel danger did not settle together");
                loaded.Step();
                Check(loaded.Snapshot().HuntReceipts.Count(receipt => receipt.CombatId == fight.Id) == 1,
                    "A settled den awarded the commission again");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }),
        ("S07 a failed hunt at a dangerous hex opens and restores one real predator battle", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Predator hunt", 73419, role);
            var map = world.HexMap!;
            map.DemoWildlifeDanger = map.DemoWildlifeDanger! with
            {
                Plains = 80, HuntEncounter = new(1, 100, 30, 4, 1, DefeatedWolfDangerReduction: 8)
            };
            int index = world.Characters.FindIndex(character => character.Id == world.ControlledCharacterId);
            var actor = world.Characters[index];
            var home = HexNavigation.Position(map, actor);
            var tile = map.Tiles.First(item => item.Coord.IsAdjacentTo(home) && item.Terrain == HexTerrain.Plains &&
                HexNavigation.Passable(item) && item.Settlement is null && item.PlaceId is null && !map.Sites.Any(site => site.Anchor == item.Coord));
            world.Characters[index] = actor with { HexPosition = tile.Coord, DemoLocationId = tile.Coord.ToString(), BaseAttack = 40 };
            int abundance = DemoWildHuntingActions.Abundance(world, actor.Id, tile.Coord)!.Value;
            int danger = DemoWildlifeDanger.At(world, tile)!.Value;
            int chance = map.DemoWildlifeDanger.HuntEncounter!.Chance(danger);
            world.RandomState = Enumerable.Range(1, 10_000).Select(seed => (ulong)seed * 0x9E3779B97F4A7C15UL).First(seed =>
            {
                var random = new SeededRandom(seed);
                int Roll() => (int)((ulong)random.NextUInt32() * 100 >> 32);
                return Roll() >= abundance && Roll() < chance;
            });
            var hunt = new ActionIntent("s07-predator", actor.Id, tile.Coord.ToString(), "food", 1, 0,
                DecisionSource.Player, ActionKind.HuntSmallGame);
            var engine = new SimulationEngine(world);
            engine.Submit(hunt);
            engine.AdvanceTo(DiscreteTime.SecondsPerStep(world));
            var waiting = engine.Snapshot();
            var battle = waiting.BoardBattle;
            Check(battle is { Phase: BoardBattlePhase.Active } && battle.Id == hunt.Id + ":predator" &&
                waiting.HexMap!.Ecology!.ActiveCombat.ContainsKey(battle.Id) &&
                waiting.Events.Count(item => item.ActionId == battle.Id && item.Kind == "HuntPredatorEncounter") == 1 &&
                waiting.Ledger.All(item => item.ActionId != hunt.Id || item.Reason != "WildGameHarvested"),
                "The failed hunt did not enter one real encounter or improperly issued a harvest");
            Check(DemoWildlifeDanger.At(waiting, tile) == danger && DemoWildlifeDanger.At(waiting, map.Tiles.Single(item => item.Coord == home)) ==
                DemoWildlifeDanger.At(world, map.Tiles.Single(item => item.Coord == home)), "Starting a battle reduced local or nearby danger early");
            string path = Path.Combine(Path.GetTempPath(), "s07-predator-" + Guid.NewGuid() + ".sqlite");
            try
            {
                var store = WorldStores.ForPath(path);
                store.Save(path, waiting);
                var loaded = new SimulationEngine(store.Load(path));
                Check(WorldCodec.Digest(waiting) == WorldCodec.Digest(loaded.Snapshot()), "The active encounter changed on reload");
                for (int round = 0; round < world.Time!.Rules.MaximumBattleRounds && engine.Snapshot().BoardBattle!.Phase == BoardBattlePhase.Active; round++)
                {
                    engine.Step();
                    loaded.Step();
                }
                var result = loaded.Snapshot();
                Check(result.BoardBattle?.Phase == BoardBattlePhase.Finished && result.HexMap!.Ecology!.ResolvedCombat.Contains(battle!.Id) &&
                    result.Events.Count(item => item.ActionId == battle.Id && item.Kind == "EcologyCombatSettled") == 1 &&
                    WorldCodec.Digest(engine.Snapshot()) == WorldCodec.Digest(result), "Predator combat did not settle exactly once after reload");
                var nearby = map.Tiles.Single(item => item.Coord == home);
                Check(result.BoardBattle?.Winner == BattleSide.Left &&
                    DemoWildlifeDanger.At(result, tile) == danger - 8 &&
                    DemoWildlifeDanger.At(result, nearby) == DemoWildlifeDanger.At(world, nearby),
                    "Defeating the predator did not reduce only the actual encounter cell's danger");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }),
        ("S07 reaching a dangerous wild hex starts one travel encounter without replaying the trip", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("旅途遭遇", 73419, role);
            var map = world.HexMap!;
            var rules = map.DemoWildlifeDanger! with
            {
                Plains = 100,
                HuntEncounter = new(1, 100, 30, 4, 1, DefeatedWolfDangerReduction: 8, TravelMaximumChancePercent: 100)
            };
            map.DemoWildlifeDanger = rules;
            var actor = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
            var home = HexNavigation.Position(map, actor);
            var target = map.Tiles.First(tile => tile.Coord.IsAdjacentTo(home) && HexNavigation.Passable(tile) &&
                tile.Terrain == HexTerrain.Plains && tile.PlaceId is null && tile.Settlement is null &&
                !map.Sites.Any(site => site.Anchor == tile.Coord));
            var trip = Travel("s07-road-encounter", target.Coord.ToString(), actor.Id);
            long arrival = HexNavigation.Duration(world, actor, trip.TargetId) * DiscreteTime.SecondsPerStep(world);
            string randomBeforePreview = WorldCodec.Digest(world);
            Check(HexTravelKnowledge.Estimate(world, actor, trip.TargetId, nearbyOnly: true)?.HighestPredatorChance == 100 &&
                WorldCodec.Digest(world) == randomBeforePreview, "Visible danger forecast differed from the encounter or changed the world");
            var legacy = WorldCodec.Clone(world);
            legacy.HexMap!.DemoWildlifeDanger = rules with { HuntEncounter = rules.HuntEncounter with { TravelMaximumChancePercent = null } };
            Check(HexTravelKnowledge.Estimate(legacy, actor, trip.TargetId, nearbyOnly: true)?.HighestPredatorChance is null,
                "An older snapshot displayed an encounter chance");
            var oldEngine = new SimulationEngine(legacy);
            oldEngine.Submit(trip);
            oldEngine.AdvanceTo(arrival);
            Check(oldEngine.Snapshot().BoardBattle is null, "An older snapshot gained a travel encounter");
            var engine = new SimulationEngine(world);
            engine.Submit(trip);
            engine.AdvanceTo(arrival);
            var reached = engine.Snapshot();
            var battle = reached.BoardBattle!;
            Check(battle is { Phase: BoardBattlePhase.Active } && battle.Id == trip.Id + ":predator" &&
                reached.HexMap!.Journeys.All(item => item.IntentId != trip.Id) &&
                reached.Characters.Single(person => person.Id == actor.Id).HexPosition == target.Coord &&
                reached.Events.Count(item => item.ActionId == battle.Id && item.Kind == "TravelPredatorEncounter") == 1,
                $"Travel did not settle at {target.Coord} before opening one encounter. " +
                $"Board={battle?.Id}, activeCombat={string.Join(',', reached.Combats.Select(item => item.Id))}, " +
                $"events={string.Join(';', reached.Events.Where(item => item.ActionId.StartsWith(trip.Id, StringComparison.Ordinal))
                    .Select(item => item.Kind + ':' + item.Detail))}");
            var restored = new SimulationEngine(WorldCodec.Clone(reached));
            restored.AdvanceTo(arrival);
            Check(restored.Snapshot().Events.Count(item => item.ActionId == battle!.Id && item.Kind == "TravelPredatorEncounter") == 1,
                "Loading a travel encounter caused another arrival or encounter");
        }),
        ("S07 arriving at the same danger with more local spirit creates a stronger persistent wolf", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(candidate => candidate.Id == "wanderer");
            var world = PlayableDemoScenario.Create("妖狼階級驗收", 73419, role);
            var map = world.HexMap!;
            var field = map.DemoSpiritField!;
            var target = map.DemoSpiritDeposits!.Deposits[0].Cell;
            var region = RegionGeometry.At(map, target)!;
            var origin = map.Tiles.First(tile => tile.Coord.IsAdjacentTo(target) && HexNavigation.Passable(tile) &&
                RegionGeometry.At(map, tile.Coord)?.Id == region.Id);
            int index = world.Characters.FindIndex(person => person.Id == world.ControlledCharacterId);
            var actor = world.Characters[index] with
            {
                HexPosition = origin.Coord, RegionId = region.Id, DemoLocationId = RegionGeometry.LocalPlace(map, origin.Coord)
            };
            world.Characters[index] = actor;
            var configured = map.DemoWildlifeDanger!.HuntEncounter!;
            var rankRules = configured.SpiritWolf!;
            map.DemoWildlifeDanger = map.DemoWildlifeDanger with
            {
                Plains = 100, DangerPerSpiritLevel = 0,
                HuntEncounter = configured with { MinimumDanger = 1, TravelMaximumChancePercent = 100 }
            };
            var drained = WorldCodec.Clone(world);
            drained.HexMap!.DemoSpiritField!.Cells[target.ToString()] = new(target, 0, 0);
            var trip = Travel("s07-ranked-predator", target.ToString(), actor.Id);
            long at = HexNavigation.Duration(world, actor, trip.TargetId) * DiscreteTime.SecondsPerStep(world);

            WorldState Arrive(WorldState start)
            {
                var simulator = new SimulationEngine(start);
                simulator.Submit(trip);
                simulator.AdvanceTo(at);
                return simulator.Snapshot();
            }

            var low = Arrive(drained);
            var high = Arrive(world);
            string encounter = trip.Id + ":predator";
            string wolfId = "hunt-wolf:" + target;
            var plain = low.Characters.Single(person => person.Id == wolfId);
            var ranked = high.Characters.Single(person => person.Id == wolfId);
            int expected = Math.Min(rankRules.MaximumRank, SpiritualEnergy.BaseLevel(target, field.Veins));
            Check(plain.DemoWolfRank == 0 && expected > 0 && ranked.DemoWolfRank == expected &&
                ranked.Health == plain.Health + expected * rankRules.HealthPerRank &&
                ranked.BaseAttack == plain.BaseAttack + expected * rankRules.AttackPerRank &&
                ranked.BaseDefense == plain.BaseDefense + expected * rankRules.DefensePerRank &&
                high.Events.Single(item => item.ActionId == encounter && item.Kind == "TravelPredatorEncounter").Detail ==
                low.Events.Single(item => item.ActionId == encounter && item.Kind == "TravelPredatorEncounter").Detail,
                "Local spirit changed encounter odds or failed to set the generated wolf's actual grade");

            string save = Path.Combine(Path.GetTempPath(), $"s07-ranked-wolf-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(save);
                store.Save(save, high);
                var restored = new SimulationEngine(store.Load(save)).Snapshot();
                Check(WorldCodec.Digest(high) == WorldCodec.Digest(restored) && restored.BoardBattle?.Id == encounter &&
                    restored.Characters.Single(person => person.Id == wolfId).DemoWolfRank == expected,
                    "Reading an active encounter rolled a new wolf rank");
                int wolfIndex = restored.Characters.FindIndex(person => person.Id == wolfId);
                restored.Characters[wolfIndex] = ranked with { DemoWolfRank = rankRules.MaximumRank + 1 };
                Reject(restored);
            }
            finally { if (File.Exists(save)) File.Delete(save); }
        }),
        ("S07 a ranked wolf matures at its own habitat without respawn, healing or duplicate growth after load", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(candidate => candidate.Id == "wanderer");
            var world = PlayableDemoScenario.Create("妖狼個體成長", 73419, role);
            var map = world.HexMap!;
            var field = map.DemoSpiritField!;
            var rules = map.DemoWildlifeDanger!.HuntEncounter!;
            var growth = rules.SpiritWolf!;
            var site = map.DemoSpiritDeposits!.Deposits[0].Cell;
            string place = RegionGeometry.LocalPlace(map, site);
            string region = RegionGeometry.At(map, site)!.Id;
            field.Cells[site.ToString()] = new(site, 1, 0);
            var wolf = DemoPredatorEncounters.AddWolf(world, map, site, region, place, rules, useLocalSpirit: true);
            int index = world.Characters.FindIndex(actor => actor.Id == wolf.Id);
            int injuredHealth = wolf.Health - 2;
            world.Characters[index] = wolf with { Health = injuredHealth };
            Check(wolf is { DemoWolfRank: 1, DemoWolfGrowthDay: 0 }, "The depleted habitat did not produce a young ranked individual");
            long daySeconds = DiscreteTime.SecondsPerStep(world) * world.Time!.Rules.TicksPerDay;
            long firstGrowth = daySeconds * growth.GrowthIntervalDays;
            var engine = new SimulationEngine(world);
            engine.AdvanceTo(firstGrowth - daySeconds);
            var before = engine.Snapshot();
            Check(before.Characters[index].DemoWolfRank == 1, "Wolf matured before its own waiting period");
            string save = Path.Combine(Path.GetTempPath(), $"s07-wolf-growth-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(save);
                store.Save(save, before);
                var replay = new SimulationEngine(store.Load(save));
                engine.AdvanceTo(firstGrowth + daySeconds);
                replay.AdvanceTo(firstGrowth + daySeconds);
                var after = replay.Snapshot();
                var grown = after.Characters[index];
                Check(WorldCodec.Digest(after) == WorldCodec.Digest(engine.Snapshot()) &&
                    grown.Id == wolf.Id && grown.DemoWolfRank == 2 && grown.DemoWolfGrowthDay == growth.GrowthIntervalDays &&
                    grown.BaseAttack == wolf.BaseAttack + growth.AttackPerRank &&
                    grown.BaseDefense == wolf.BaseDefense + growth.DefensePerRank && grown.Health == injuredHealth &&
                    after.Events.Count(item => item.ActionId == wolf.Id && item.Kind == "SpiritWolfMatured") == 1 &&
                    after.HexMap!.EcologyCombatants![wolf.Id] == map.EcologyCombatants![wolf.Id],
                    "A growing wolf was reset, healed for free, rerolled, or promoted twice");
                string completed = Path.ChangeExtension(save, ".matured.sqlite");
                try
                {
                    store.Save(completed, after);
                    var originalOutput = Console.Out;
                    using var captured = new StringWriter();
                    try
                    {
                        Console.SetOut(captured);
                        Cultivation.Headless.DemoSoakAudit.EcologySnapshot(completed);
                    }
                    finally { Console.SetOut(originalOutput); }
                    using var audit = System.Text.Json.JsonDocument.Parse(captured.ToString());
                    var combatant = audit.RootElement.GetProperty("Combatants").EnumerateArray()
                        .Single(entry => entry.GetProperty("Id").GetString() == wolf.Id);
                    var maturation = audit.RootElement.GetProperty("WolfMaturations").EnumerateArray().Single();
                    Check(combatant.GetProperty("WolfRank").GetInt32() == 2 &&
                        combatant.GetProperty("WolfGrowthDay").GetInt64() == growth.GrowthIntervalDays &&
                        maturation.GetProperty("WolfId").GetString() == wolf.Id,
                        "The real ecology audit did not correlate the saved individual and its maturation event");
                }
                finally { if (File.Exists(completed)) File.Delete(completed); }
                after.Characters[index] = grown with { DemoWolfGrowthDay = growth.GrowthIntervalDays + 2 };
                Reject(after);
            }
            finally { if (File.Exists(save)) File.Delete(save); }
        }),
        ("S06 a regional buyer can fund the first local herb delivery without prior trades", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(candidate => candidate.Id == "wanderer");
            var world = PlayableDemoScenario.Create("First public herb order", 73420, role);
            var region = world.HexMap!.Regional!.Regions[1];
            int official = world.Characters.FindIndex(character => character.Id == world.ControlledCharacterId);
            var buyer = world.Characters[official] with { RegionId = region.Id, HexPosition = region.Town, DemoLocationId = "town" };
            world.Characters[official] = buyer;
            int supplier = world.Characters.FindIndex(character => character.Id != buyer.Id && character.RegionId == region.Id && !character.Hostile &&
                character.TestProfession == TestProfession.None && character.OrganizationId is null);
            var seller = world.Characters[supplier] with { HexPosition = region.Town, DemoLocationId = "town", Aspiration = Aspiration.Wealth,
                DesiredStones = Inventory.Balance(world, world.Characters[supplier].Id, "spirit-stone") + 100 };
            world.Characters[supplier] = seller;
            long stock = Inventory.Balance(world, seller.Id, "herb");
            if (stock > 0) world.Ledger.Add(new(world.NextSequence++, 0, "s06-plant-stock", seller.Id, region.ResourceOwner, "herb", stock, "FixtureTransfer"));
            decimal reference = MarketOrders.Reference(world, region.MarketOwner, "herb");
            long price = (long)decimal.Ceiling(reference);
            world.Ledger.Add(new(world.NextSequence++, 0, "s06-buying-funds", "$genesis", buyer.Id, "spirit-stone", price, "Genesis"));
            Check(MarketOrderDecisions.RestockHerbs(world, seller, DecisionSource.Npc) is null, "The supplier invented an order");
            var engine = new SimulationEngine(world);
            engine.Submit(new("s06-first-herb-bid", buyer.Id, region.MarketOwner, "herb", 1, 0,
                DecisionSource.Player, ActionKind.PlaceMarketBuy, LimitPrice: price));
            engine.AdvanceTo(MarketOrders.Duration(world));
            var local = engine.Snapshot();
            Check(local.Time!.MarketOrders!.Fills.Count == 0, "Fixture must begin without an herb trade");
            var fundedSeller = seller with { DesiredStones = Inventory.Balance(local, seller.Id, "spirit-stone") };
            var legacy = WorldCodec.Clone(local);
            legacy.Characters[supplier] = fundedSeller;
            var legacyMarket = legacy.Time!.MarketOrders!;
            legacyMarket.Settings = legacyMarket.Settings with
            {
                Rules = legacyMarket.Settings.Rules with { DemoContinueTradeAfterSavings = false }
            };
            Check(MarketOrderDecisions.RestockHerbs(legacy, fundedSeller, DecisionSource.Npc) is null,
                "A legacy save must retain its original savings rule");
            seller = fundedSeller;
            local.Characters[supplier] = seller;
            var trip = MarketOrderDecisions.RestockHerbs(local, seller, DecisionSource.Npc);
            Check(trip is { Kind: ActionKind.Travel } && trip.TargetId == region.Resource.ToString() &&
                local.Time.MarketOrders.Knowledge[seller.Id].ContainsKey(region.MarketOwner + ":herb"),
                "A visible funded regional request did not start the first herb trip");
            var offsite = WorldCodec.Clone(local);
            var atField = seller with { HexPosition = region.Resource, DemoLocationId = "grove" };
            offsite.Characters[supplier] = atField;
            offsite.Time!.MarketOrders!.Knowledge.Remove(seller.Id);
            Check(MarketOrderDecisions.RestockHerbs(offsite, atField, DecisionSource.Npc) is null,
                "A supplier at the field used live remote book facts");
            engine = new SimulationEngine(local);
            void Complete(ActionIntent intent, long ticks)
            {
                engine.Submit(intent);
                engine.AdvanceTo(engine.WorldTimeSeconds!.Value + ticks * DiscreteTime.SecondsPerStep(world));
            }
            Complete(trip!, HexNavigation.Duration(local, seller, region.Resource.ToString()));
            var arriving = engine.Snapshot();
            var collector = arriving.Characters[supplier];
            var gather = MarketOrderDecisions.RestockHerbs(arriving, collector, DecisionSource.Npc);
            Check(gather is { Kind: ActionKind.Gather }, "Supplier did not gather the physical herb");
            Complete(gather!, world.Rules.GatherTicks);
            var collected = engine.Snapshot();
            var returnTrip = MarketOrderDecisions.RestockHerbs(collected, collected.Characters[supplier], DecisionSource.Npc);
            Check(returnTrip is { Kind: ActionKind.Travel } && returnTrip.TargetId == region.Town.ToString() &&
                collected.Ledger.Any(entry => entry.To == seller.Id && entry.ActionId == gather!.Id && entry.Reason == "Gathered"),
                "Collected herbs did not come from the local field or return to the town");
            Complete(returnTrip!, HexNavigation.Duration(collected, collected.Characters[supplier], region.Town.ToString()));
            var returned = engine.Snapshot();
            var sale = MarketOrderDecisions.LocalMaterialOrder(returned, returned.Characters[supplier], DecisionSource.Npc);
            Check(sale is { Kind: ActionKind.PlaceMarketSell, ResourceId: "herb" }, "The delivered herb was not offered locally");
            engine.Submit(sale!);
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value + MarketOrders.Duration(world));
            var traded = engine.Snapshot();
            Check(traded.Time!.MarketOrders!.Fills.Single() is { BuyOrderId: "s06-first-herb-bid", ResourceId: "herb", Quantity: 1 } &&
                Inventory.Balance(traded, buyer.Id, "herb") == Inventory.Balance(world, buyer.Id, "herb") + 1,
                "The buyer did not receive the cultivated herb at the first real trade");
        }),
        ("QT-F03 a sect leader sells only stocked surplus to a real local herbal buyer", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "merchant");
            var world = PlayableDemoScenario.Create("Sect herb surplus", 73419, role);
            var facilities = world.SectFacilities!;
            var region = world.HexMap!.Regional!.Regions[0];
            string owner = facilities.OrganizationId;
            string buyer = world.ControlledCharacterId;
            string seller = world.Organizations.Single(item => item.Id == owner).LeaderId!;
            int buyerIndex = world.Characters.FindIndex(actor => actor.Id == buyer);
            int sellerIndex = world.Characters.FindIndex(actor => actor.Id == seller);
            var leader = world.Characters[sellerIndex] with
            {
                RegionId = region.Id, HexPosition = region.Resource, DemoLocationId = "grove"
            };
            world.Characters[sellerIndex] = leader;
            world.Characters[buyerIndex] = world.Characters[buyerIndex] with
            {
                RegionId = region.Id, HexPosition = region.Town, DemoLocationId = "town"
            };
            long held = Inventory.Balance(world, owner, "herb");
            world.SectFacilities = facilities with { ReservedHerbs = checked((int)held) };
            world.Ledger.Add(new(world.NextSequence++, 0, "surplus-herb-fixture", "$genesis", owner, "herb", 3, "Genesis"));
            long price = (long)decimal.Ceiling(MarketOrders.Reference(world, region.MarketOwner, "herb"));
            world.Ledger.Add(new(world.NextSequence++, 0, "surplus-herb-buyer-funds", "$genesis", buyer, "spirit-stone", 5 * price, "Genesis"));
            var bid = new ActionIntent("funded-sect-herb-bid", buyer, region.MarketOwner, "herb", 5, 0,
                DecisionSource.Player, ActionKind.PlaceMarketBuy, LimitPrice: price);
            long duration = MarketOrders.Duration(world);
            var engine = new SimulationEngine(world);
            engine.Submit(bid);
            engine.AdvanceTo(duration);
            var market = engine.Snapshot();
            Check(MarketOrderDecisions.SectHerbOrder(market, leader, DecisionSource.Npc) is null,
                "The leader saw a market bid without visiting the venue");
            market.Characters[sellerIndex] = leader = leader with { HexPosition = region.Town, DemoLocationId = "town" };
            var offer = MarketOrderDecisions.SectHerbOrder(market, leader, DecisionSource.Npc);
            Check(offer is { Kind: ActionKind.PlaceMarketSell, Quantity: 3 } && offer.OrganizationId == owner &&
                ActionValidator.Validate(market, offer with { Quantity = 4 }) is not null,
                "The listing did not restrict quantity to the sect's unreserved stock");
            var legacy = WorldCodec.Clone(market);
            var legacyBook = legacy.Time!.MarketOrders!;
            legacyBook.Settings = legacyBook.Settings with { Rules = legacyBook.Settings.Rules with { DemoSectHerbSales = false } };
            Check(MarketOrderDecisions.SectHerbOrder(legacy, leader, DecisionSource.Npc) is null,
                "The surplus policy was retroactively enabled in an older order book.");
            long cash = Inventory.Balance(market, owner, "spirit-stone");
            long buyerStock = Inventory.Balance(market, buyer, "herb");
            engine = new SimulationEngine(market);
            engine.Submit(offer!);
            engine.AdvanceTo(2 * duration);
            var traded = engine.Snapshot();
            var book = traded.Time!.MarketOrders!;
            Check(book.Fills.Single(row => row.BuyOrderId == bid.Id && row.SellOrderId == offer!.Id).Quantity == 3 &&
                Inventory.Balance(traded, owner, "herb") == held && Inventory.Balance(traded, owner, "spirit-stone") == cash + 3 * price &&
                Inventory.Balance(traded, buyer, "herb") == buyerStock + 3 && book.Orders[bid.Id].Remaining == 2,
                "The funded sale did not conserve held reserves, buyer goods, and selling revenue");

            var journeyWorld = WorldCodec.Clone(market);
            journeyWorld.SectFacilities = journeyWorld.SectFacilities! with { ReservedHerbs = checked((int)held + 1) };
            journeyWorld.Characters[sellerIndex] = leader with { HexPosition = region.Resource, DemoLocationId = "grove" };
            var traveler = journeyWorld.Characters[sellerIndex];
            Check(MarketOrderDecisions.SectHerbOrder(journeyWorld, traveler, DecisionSource.Npc) is null,
                "A fresh visit with too little surplus did not delay another survey");
            var journey = new SimulationEngine(journeyWorld);
            long step = DiscreteTime.SecondsPerStep(journeyWorld);
            long revisit = duration + step * journeyWorld.Time!.Rules.TicksPerDay *
                journeyWorld.Time.MarketOrders!.Settings.Rules.DefaultExpiryDays + step;
            journey.AdvanceTo(revisit);
            var ready = journey.Snapshot();
            traveler = ready.Characters[sellerIndex];
            var visit = MarketOrderDecisions.SectHerbOrder(ready, traveler, DecisionSource.Npc);
            Check(visit is { Kind: ActionKind.Travel, TargetId: "town", OrganizationId: null } &&
                ready.Time!.MarketOrders!.Orders[bid.Id].Phase == MarketOrderPhase.Expired &&
                ready.Time.MarketOrders.Fills.Count == 0,
                "The seller did not visit the historically known market without reading fresh remote demand");
            journey.Submit(visit!);
            long travel = HexNavigation.Duration(ready, traveler, visit!.TargetId);
            journey.AdvanceTo(revisit + (travel + 2) * step);
            var arrived = journey.Snapshot();
            traveler = arrived.Characters[sellerIndex];
            Check(traveler.HexPosition == region.Town &&
                MarketOrderDecisions.SectHerbOrder(arrived, traveler, DecisionSource.Npc) is null &&
                arrived.Time!.MarketOrders!.Knowledge[traveler.Id][region.MarketOwner + ":herb"].Bids.Length == 0 &&
                Inventory.Balance(arrived, owner, "herb") >= held && arrived.Time.MarketOrders.Fills.Count == 0,
                "An actual trip into an empty market invented a buy order or moved reserved herbs");

            var supply = WorldCodec.Clone(traded);
            var home = RegionGeometry.Resolve(supply.HexMap!, leader, "sect")!.Value;
            supply.Characters[sellerIndex] = leader = supply.Characters[sellerIndex] with { HexPosition = home, DemoLocationId = "sect" };
            var acceptance = DemoMarketTransport.SectHerbReplenishment(supply, leader, DecisionSource.Npc);
            Check(acceptance is { Kind: ActionKind.AcceptSectWork }, "A depleted treasury with known demand did not start normal sect work");
            var supplyEngine = new SimulationEngine(supply);
            supplyEngine.Submit(acceptance!);
            supplyEngine.AdvanceTo(2 * duration + 2 * step);
            var work = supplyEngine.Snapshot();
            leader = work.Characters[sellerIndex];
            var toGrove = DemoMarketTransport.SectHerbReplenishment(work, leader, DecisionSource.Npc);
            Check(toGrove is { Kind: ActionKind.Travel, TargetId: "grove" } &&
                work.SectWorkAssignments.Any(item => item.ActorId == leader.Id && item.ProductId == "herb"),
                "Replenishment travel bypassed the paid work assignment");
            supplyEngine.Submit(toGrove!);
            long workTravel = HexNavigation.Duration(work, leader, toGrove!.TargetId);
            supplyEngine.AdvanceTo(2 * duration + (workTravel + 4) * step);
            var atGrove = supplyEngine.Snapshot();
            leader = atGrove.Characters[sellerIndex];
            var gather = DemoMarketTransport.SectHerbReplenishment(atGrove, leader, DecisionSource.Npc);
            Check(leader.HexPosition == region.Resource && gather is { Kind: ActionKind.SectGather },
                "Arrival did not use the real local herbal work command");
            supplyEngine.Submit(gather!);
            supplyEngine.AdvanceTo(supplyEngine.WorldTimeSeconds!.Value + (atGrove.Rules.GatherTicks + 2) * step);
            var replenished = supplyEngine.Snapshot();
            Check(replenished.SectWorkReceipts.Any(row => row.Id == gather!.Id && row.Success) &&
                Inventory.Balance(replenished, owner, "herb") == held + 1 &&
                Inventory.Balance(replenished, region.ResourceOwner, "herb") ==
                    Inventory.Balance(atGrove, region.ResourceOwner, "herb") - 1 &&
                replenished.Time!.MarketOrders!.Fills.Count == 1,
                "The new work generated inventory without depleting the actual grove or created a sale before returning");
        }),
        ("S07 a local buyer funds an observed wildlife hunt and the resulting hide trades once", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "merchant");
            var world = PlayableDemoScenario.Create("Local hunt", 73419, role);
            var market = world.Time!.MarketOrders!;
            var town = world.HexMap!.Regional!.Regions[0];
            int position = world.Characters.FindIndex(actor => actor.Id != world.ControlledCharacterId && !actor.Hostile &&
                actor.OrganizationId is null && actor.TestProfession == TestProfession.None && actor.RegionId == town.Id);
            var hunter = world.Characters[position] with { Aspiration = Aspiration.Wealth, HexPosition = town.Town, DemoLocationId = "town",
                DesiredStones = Inventory.Balance(world, world.Characters[position].Id, "spirit-stone") + 100 };
            world.Characters[position] = hunter;
            long hides = Inventory.Balance(world, hunter.Id, "beast-hide");
            if (hides > 0)
                world.Ledger.Add(new(world.NextSequence++, 0, "hunt-fixture-initial-stock", hunter.Id, "consumed", "beast-hide", hides, "FixtureTransfer"));
            Check(DemoSmallGameDecisions.Choose(world, hunter, DecisionSource.Npc) is null, "The NPC used an unseen or nonexistent demand");
            var bid = new ActionIntent("hunt-hide-bid", world.ControlledCharacterId, town.MarketOwner, "beast-hide", 1, 0,
                DecisionSource.Player, ActionKind.PlaceMarketBuy, LimitPrice: market.Settings.BasePrices["beast-hide"]);
            long update = DiscreteTime.SecondsPerStep(world);
            long command = MarketOrders.Duration(world);
            var engine = new SimulationEngine(world);
            engine.Submit(bid);
            engine.AdvanceTo(command);

            var present = engine.Snapshot();
            var savedHunter = hunter with { DesiredStones = Inventory.Balance(present, hunter.Id, "spirit-stone") };
            var oldEconomy = WorldCodec.Clone(present);
            oldEconomy.Characters[position] = savedHunter;
            var oldBook = oldEconomy.Time!.MarketOrders!;
            oldBook.Settings = oldBook.Settings with
            {
                Rules = oldBook.Settings.Rules with { DemoContinueTradeAfterSavings = false }
            };
            Check(DemoSmallGameDecisions.Choose(oldEconomy, savedHunter, DecisionSource.Npc) is null,
                "Legacy hunting behavior at the savings threshold changed");
            hunter = savedHunter;
            present.Characters[position] = hunter;
            var trip = DemoSmallGameDecisions.Choose(present, hunter, DecisionSource.Npc);
            Check(trip is { Kind: ActionKind.Travel } && present.Time!.MarketOrders!.Knowledge[hunter.Id].ContainsKey(town.MarketOwner + ":beast-hide"),
                "The NPC did not record demand and pick an adjacent known hunting plot");
            var wildlife = RegionGeometry.Resolve(present.HexMap!, hunter, trip!.TargetId)!.Value;
            Check(wildlife.DistanceTo(town.Town) == 1, "The hunter planned with remote habitat truth");
            present.RandomState = Enumerable.Range(1, 1000).Select(seed => (ulong)seed).First(seed =>
                (int)((ulong)new SeededRandom(seed).NextUInt32() * 100 >> 32) < 10);
            engine = new SimulationEngine(present);
            engine.Submit(trip);
            long arrival = command + HexNavigation.Duration(present, hunter, trip.TargetId) * update;
            engine.AdvanceTo(arrival);
            var arrived = engine.Snapshot();
            hunter = arrived.Characters.Single(actor => actor.Id == hunter.Id);
            var lowYieldForecast = WorldCodec.Clone(arrived);
            var state = lowYieldForecast.HexMap!.DemoWildHunting!;
            lowYieldForecast.HexMap.DemoWildHunting = new()
            {
                Rules = state.Rules with { MarketMinimumAbundance = 100 },
                Hunts = state.Hunts
            };
            Check(DemoSmallGameDecisions.Choose(lowYieldForecast, hunter, DecisionSource.Npc) is
                { Kind: ActionKind.Travel } resting && resting.TargetId == town.Town.ToString() &&
                DemoWildHuntingActions.Abundance(lowYieldForecast, hunter.Id, wildlife) is > 0,
                "Commercial hunter depleted a personally observed low-yield site rather than leaving it to recover");
            var hunt = DemoSmallGameDecisions.Choose(arrived, hunter, DecisionSource.Npc);
            Check(hunt?.Kind == ActionKind.HuntSmallGame, "Arrived NPC did not use the actual hunting action");
            engine.Submit(hunt!);
            long finished = arrival + update;
            engine.AdvanceTo(finished);
            var harvested = engine.Snapshot();
            Check(harvested.HexMap!.DemoWildHunting!.Hunts.Single(row => row.ActionId == hunt!.Id).HideQuantity == 1 &&
                Inventory.Balance(harvested, hunter.Id, "beast-hide") == 1, "The NPC had no genuine hide harvest");

            var back = DemoSmallGameDecisions.Choose(harvested, hunter, DecisionSource.Npc);
            Check(back?.Kind == ActionKind.Travel, "The NPC did not return to the observed market");
            engine.Submit(back!);
            long townArrival = finished + HexNavigation.Duration(harvested, hunter, back!.TargetId) * update;
            engine.AdvanceTo(townArrival);
            var ready = engine.Snapshot();
            hunter = ready.Characters.Single(actor => actor.Id == hunter.Id);
            var sell = MarketOrderDecisions.LocalMaterialOrder(ready, hunter, DecisionSource.Npc);
            Check(sell is { Kind: ActionKind.PlaceMarketSell, ResourceId: "beast-hide" }, "The actual hunter did not offer the harvested asset");
            engine.Submit(sell!);
            engine.AdvanceTo(townArrival + command);
            var settled = engine.Snapshot();
            Check(settled.Time!.MarketOrders!.Fills.Count(fill => fill.BuyOrderId == bid.Id && fill.SellOrderId == sell!.Id) == 1 &&
                Inventory.Balance(settled, hunter.Id, "beast-hide") == 0 && settled.HexMap!.DemoWildHunting!.Hunts.Count == 1,
                "The genuine harvest was duplicated or did not fill the actual bid");
        }),
        ("S06 a paid finite settlement mine supplies the local smith and stops after the reserve is exhausted", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "merchant");
            var world = PlayableDemoScenario.Create("Finite town ore", 73419, role);
            var map = world.HexMap!;
            var town = map.Regional!.Regions[0].Town;
            var source = world.Settlements.Single(settlement =>
                map.Sites.Any(site => site.Id == settlement.SiteId && site.Anchor == town));
            var daily = world.SettlementDailyEconomy!;
            world.SettlementDailyEconomy = daily with { Mines = daily.Mines! with { OrePerDeposit = 3 } };
            foreach (var settlement in world.Settlements)
                for (int n = 0; n < settlement.Buildings.Count; n++)
                    if (settlement.Buildings[n].OreRemaining.HasValue)
                        settlement.Buildings[n] = settlement.Buildings[n] with { OreRemaining = 3 };
            var mine = source.Buildings.Single(building => building.Kind == SettlementBuildingKind.Mine);
            Check(mine.EmployeeCount > 0 && Inventory.Balance(world, source.OrganizationId, "mineral") == 0,
                "The mine must use existing residents and no free starting mineral stock");
            var smith = world.Characters.Single(actor => actor.Id == "npc:07");
            world.Characters[world.Characters.IndexOf(smith)] = smith = smith with { HexPosition = town, DemoLocationId = "town" };
            foreach (var (item, quantity) in DemoMarketTransport.MaterialRequirements(world, smith, world.LifeSystem!))
            {
                long deficit = quantity - Inventory.Balance(world, smith.Id, item);
                if (item != "mineral" && deficit > 0)
                    world.Ledger.Add(new(world.NextSequence++, 0, $"mine-fixture:{item}", "$genesis", smith.Id, item, deficit, "Genesis"));
            }
            Check(MarketOrderDecisions.LocalMaterialOrder(world, smith, DecisionSource.Npc)?.ResourceId != "mineral",
                "The smith attempted to buy absent ore");
            var simulator = new SimulationEngine(world);
            long day = world.Time!.Rules.TicksPerDay * DiscreteTime.SecondsPerStep(world);
            simulator.AdvanceTo(day);
            var snapshot = simulator.Snapshot();
            var purchase = MarketOrderDecisions.LocalMaterialOrder(snapshot, smith, DecisionSource.Npc);
            Check(purchase is { Kind: ActionKind.SettlementBuy, ResourceId: "mineral" } && purchase.TargetId == source.Id,
                "The smith did not find the actual local shop deposit output");
            simulator.Submit(purchase!);
            simulator.AdvanceTo(day * 3);
            var settled = simulator.Snapshot();
            var spent = settled.Settlements.Single(town => town.Id == source.Id).Buildings.Single(building => building.Id == mine.Id);
            var paid = settled.SettlementDays.Where(row => row.SettlementId == source.Id && row.BuildingId == mine.Id).ToArray();
            Check(spent.OreRemaining == 0 && spent.EmployeeCount == 0 && paid.Length <= 2 && paid.Sum(row => row.Quantity) == 3 &&
                Inventory.Balance(settled, source.OrganizationId, "mineral") == 2 && Inventory.Balance(settled, smith.Id, "mineral") == 1,
                "Mine production, settlement purchase and exhausted jobs did not preserve the finite balance");
            var loaded = WorldCodec.Deserialize(WorldCodec.Serialize(settled));
            Check(WorldCodec.Digest(loaded) == WorldCodec.Digest(settled), "Depleted stock did not survive save and reload");
        }),
        ("S06 the smith buys real ore at the town book and settles it through refinement", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "merchant");
            var world = PlayableDemoScenario.Create("Ore supply", 73419, role);
            var region = world.HexMap!.Regional!.Regions[0];
            string seller = world.ControlledCharacterId;
            var smith = world.Characters.Single(actor => actor.Id == "npc:07");
            int position = world.Characters.IndexOf(smith);
            world.Characters[position] = smith = smith with { HexPosition = region.Town, DemoLocationId = "town" };
            long price = world.SettlementRules!.Prices.Single(item => item.Item == "mineral").Sell;
            Check(world.Time!.MarketOrders!.Settings.BasePrices["mineral"] == price &&
                Inventory.Balance(world, smith.Id, "mineral") == 0, "The ore reference must use the settlement price and supply no stock");
            foreach (var (item, required) in DemoMarketTransport.MaterialRequirements(world, smith, world.LifeSystem!))
                if (item != "mineral") Seed(smith.Id, item, Math.Max(0, required - Inventory.Balance(world, smith.Id, item)));
            Seed(smith.Id, "spirit-stone", Math.Max(0, price - Inventory.Balance(world, smith.Id, "spirit-stone")));
            Seed(seller, "mineral", 1);
            long sellerMoney = Inventory.Balance(world, seller, "spirit-stone");
            long ironBefore = Inventory.Balance(world, smith.Id, "iron-material");
            var offer = new ActionIntent("ore-fixture-offer", seller, region.MarketOwner, "mineral", 1, 0,
                DecisionSource.Player, ActionKind.PlaceMarketSell, LimitPrice: price);
            var engine = new SimulationEngine(world);
            long step = MarketOrders.Duration(world);
            engine.Submit(offer);
            engine.AdvanceTo(step);
            var buy = MarketOrderDecisions.LocalMaterialOrder(engine.Snapshot(), smith, DecisionSource.Npc);
            Check(buy is { Kind: ActionKind.PlaceMarketBuy, ResourceId: "mineral", Quantity: 1 }, "Smith did not choose an ordinary local ore purchase");
            engine.Submit(buy!);
            engine.AdvanceTo(2 * step);
            var supplied = engine.Snapshot();
            Check(supplied.Time!.MarketOrders!.Fills.Single(fill => fill.BuyOrderId == buy!.Id).SellOrderId == offer.Id &&
                Inventory.Balance(supplied, seller, "mineral") == 0 && Inventory.Balance(supplied, seller, "spirit-stone") == sellerMoney + price &&
                Inventory.Balance(supplied, smith.Id, "mineral") == 1, "Purchase bypassed finite stock or true payment");
            var refine = new ActionIntent("refine-bought-ore", smith.Id, smith.Id, "refine-iron", 1, 0,
                DecisionSource.Npc, ActionKind.CraftLifeItem);
            engine.Submit(refine);
            engine.AdvanceTo(2 * step);
            var work = engine.Snapshot().LifeSystem!.Work.Single(item => item.Intent.Id == refine.Id);
            engine.AdvanceTo(work.DueAtSeconds ?? work.DueTick * DiscreteTime.SecondsPerStep(world));
            var finished = engine.Snapshot();
            Check(Inventory.Balance(finished, smith.Id, "mineral") == 0 &&
                Inventory.Balance(finished, smith.Id, "iron-material") == ironBefore + 1 &&
                finished.LifeSystem!.Receipts.Count(item => item.ActionId == refine.Id) == 1, "Paid ore did not fund exactly one normal batch");

            var stalled = WorldCodec.Clone(supplied);
            long stockFloor = stalled.LifeSystem!.Recipes.Single(recipe => recipe.Id == "refine-iron").DesiredStock!.Value;
            long excess = Inventory.Balance(stalled, smith.Id, "iron-material") - stockFloor;
            Check(excess > 0, "The regression needs below-target iron and existing ore");
            stalled.Ledger.Add(new(stalled.NextSequence++, stalled.Clock.Tick, "fixture-leftover-iron", smith.Id,
                "consumed", "iron-material", excess, "FixtureTransfer"));
            Check(MarketOrderDecisions.LocalMaterialOrder(stalled, smith, DecisionSource.Npc)?.ResourceId != "iron-material",
                "A smith with existing ore continued issuing iron buy orders");
            var processing = LifeDecisions.Evaluate(stalled, smith, DecisionSource.Npc)
                .SingleOrDefault(choice => choice.Intent.Kind == ActionKind.CraftLifeItem && choice.Intent.ResourceId == "refine-iron");
            Check(processing is not null && ActionValidator.Validate(stalled, processing.Intent) is null,
                "The standalone refinement target blocked ore processing below the required smithing reserve");
            var resumed = new SimulationEngine(stalled);
            resumed.Submit(processing!.Intent);
            resumed.AdvanceTo(resumed.WorldTimeSeconds!.Value);
            var active = resumed.Snapshot().LifeSystem!.Work.Single(item => item.Intent.Id == processing.Intent.Id);
            resumed.AdvanceTo(active.DueAtSeconds ?? active.DueTick * DiscreteTime.SecondsPerStep(stalled));
            var outputs = resumed.Snapshot();
            Check(Inventory.Balance(outputs, smith.Id, "mineral") == 0 &&
                Inventory.Balance(outputs, smith.Id, "iron-material") == stockFloor + 1 &&
                outputs.LifeSystem!.Receipts.Count(item => item.ActionId == processing.Intent.Id) == 1,
                "The autonomous refinement candidate did not consume exactly one paid ore and deliver its regular output");

            void Seed(string owner, string item, long quantity)
            {
                if (quantity > 0) world.Ledger.Add(new(world.NextSequence++, 0, $"ore-fixture:{owner}:{item}", "$genesis", owner, item, quantity, "Genesis"));
            }
        }),
        ("S06 a physician can deliver surplus herbs while retaining enough medicine for patients", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "merchant");
            var world = PlayableDemoScenario.Create("醫師餘藥", 73419, role);
            var region = world.HexMap!.Regional!.Regions[0];
            var physician = world.Characters.Single(actor => actor.Id == "npc:01");
            Check(physician.TestProfession == TestProfession.Physician, "The scenario did not provide its physician");
            var reserves = DemoMarketTransport.MaterialRequirements(world, physician, world.LifeSystem!);
            Stock("herb", reserves["herb"] * 4);
            Stock("ointment", reserves["ointment"]);
            Stock("spirit-stone", physician.DesiredStones);
            long price = world.Time!.MarketOrders!.Settings.BasePrices["herb"];
            var bid = new ActionIntent("physician-surplus-bid", world.ControlledCharacterId, region.MarketOwner,
                "herb", 2, 0, DecisionSource.Player, ActionKind.PlaceMarketBuy, LimitPrice: price);
            var engine = new SimulationEngine(world);
            Check(DemoMarketTransport.Survey(world, physician, DecisionSource.Npc) is null,
                "A physician left for an optional sale during the configured work shift");
            long shiftEnd = world.SettlementDailyEconomy!.Ages!.HoursPerShift!.Value * 3600L;
            engine.AdvanceTo(shiftEnd);
            engine.Submit(bid);
            engine.AdvanceTo(shiftEnd + MarketOrders.Duration(world));
            var observed = engine.Snapshot();
            var medicalDuty = WorldCodec.Clone(observed);
            int patientIndex = medicalDuty.Characters.FindIndex(candidate => candidate.Id != physician.Id &&
                candidate.Id != world.ControlledCharacterId && !candidate.Hostile);
            medicalDuty.Characters[patientIndex] = medicalDuty.Characters[patientIndex] with
            {
                RegionId = physician.RegionId, DemoLocationId = physician.DemoLocationId,
                HexPosition = physician.HexPosition, Health = 50
            };
            Check(DemoMarketTransport.Survey(medicalDuty, physician, DecisionSource.Npc) is null,
                "A physician left a visible patient before the local treatment");
            var trip = DemoMarketTransport.Survey(observed, physician, DecisionSource.Npc);
            Check(trip is { Kind: ActionKind.Travel }, "Eligible physician did not choose the actual local market");
            engine.Submit(trip!);
            long arrival = MarketOrders.Now(observed) + HexNavigation.Duration(observed, physician, trip!.TargetId) *
                DiscreteTime.SecondsPerStep(observed);
            engine.AdvanceTo(arrival);
            var arrived = engine.Snapshot();
            var seller = arrived.Characters.Single(actor => actor.Id == physician.Id);
            var offer = MarketOrderDecisions.LocalMaterialOrder(arrived, seller, DecisionSource.Npc);
            Check(offer is { Kind: ActionKind.PlaceMarketSell, ResourceId: "herb", Quantity: 2 },
                "An actual local offer did not use only the surplus");
            engine.Submit(offer!);
            engine.AdvanceTo(arrival + MarketOrders.Duration(arrived));
            var after = engine.Snapshot();
            Check(after.Time!.MarketOrders!.Fills.Any(fill => fill.BuyOrderId == bid.Id && fill.SellOrderId == offer!.Id) &&
                Inventory.Balance(after, physician.Id, "herb") >= reserves["herb"] &&
                Inventory.Balance(after, physician.Id, "ointment") >= reserves["ointment"],
                "Medical holdings or the settled trade diverged");

            void Stock(string item, long minimum)
            {
                long deficit = minimum - Inventory.Balance(world, physician.Id, item);
                if (deficit > 0)
                    world.Ledger.Add(new(world.NextSequence++, 0, $"physician-surplus:{item}", "$genesis",
                        physician.Id, item, deficit, "Genesis"));
            }
        }),
        ("S06 a funded smith can sell surplus materials at a fair local bid without abandoning production stock", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "merchant");
            var world = PlayableDemoScenario.Create("市集餘料", 73419, role);
            var region = world.HexMap!.Regional!.Regions[0];
            const string item = "beast-hide";
            const string smithId = "npc:07";
            var smith = world.Characters.Single(actor => actor.Id == smithId);
            Check(smith.TestProfession == TestProfession.Smith, "Fixture requires the actual smith");
            int index = world.Characters.IndexOf(smith);
            world.Characters[index] = smith with { HexPosition = region.Town, DemoLocationId = "town" };
            long reserve = world.LifeSystem!.Recipes.Where(recipe => recipe.Skill == LifeSkillKind.Smithing)
                .Select(recipe => recipe.Inputs.GetValueOrDefault(item)).Max();
            long owned = Inventory.Balance(world, smithId, item);
            long stockForSurvey = Math.Max(reserve + 2, reserve * (1 + world.Time!.MarketOrders!.Settings.Rules.DemoMarketSurveyBatches!.Value));
            if (owned < stockForSurvey)
                world.Ledger.Add(new(world.NextSequence++, 0, "surplus-test-stock", "$genesis", smithId, item, stockForSurvey - owned, "Genesis"));
            long funds = Inventory.Balance(world, smithId, "spirit-stone");
            if (funds < smith.DesiredStones)
                world.Ledger.Add(new(world.NextSequence++, 0, "surplus-test-cash", "$genesis", smithId, "spirit-stone", smith.DesiredStones - funds, "Genesis"));
            var buyer = world.ControlledCharacterId;
            world.Ledger.Add(new(world.NextSequence++, 0, "surplus-cross-route-meals",
                "$genesis", smithId, "food", 10, "Genesis"));
            long price = world.Time!.MarketOrders!.Settings.BasePrices[item];
            var bid = new ActionIntent("surplus-test-bid", buyer, region.MarketOwner, item, 2, 0,
                DecisionSource.Player, ActionKind.PlaceMarketBuy, LimitPrice: price);
            var opened = new SimulationEngine(world);
            opened.Submit(bid);
            opened.AdvanceTo(600);
            var observed = opened.Snapshot();
            Check(observed.Time!.MarketOrders!.Orders[bid.Id].Phase == MarketOrderPhase.Open, "The buyer did not post a live bid");
            var seller = observed.Characters.Single(actor => actor.Id == smithId);
            var comparable = WorldCodec.Clone(observed);
            var settings = comparable.Time!.MarketOrders!.Settings;
            comparable.Time.MarketOrders.Settings = settings with { Rules = settings.Rules with { DemoSurplusBidRatio = null } };
            Check(MarketOrderDecisions.LocalMaterialOrder(comparable, seller, DecisionSource.Npc)?.Kind != ActionKind.PlaceMarketSell,
                "The legacy rules unexpectedly offered a surplus sale");
            var belowReference = WorldCodec.Clone(observed);
            var belowReferenceMarket = belowReference.Time!.MarketOrders!;
            belowReferenceMarket.Settings = belowReferenceMarket.Settings with
            {
                BasePrices = new(belowReferenceMarket.Settings.BasePrices) { [item] = price + 1 }
            };
            Check(MarketOrderDecisions.LocalMaterialOrder(belowReference, seller, DecisionSource.Npc)?.Kind != ActionKind.PlaceMarketSell,
                "The funded smith accepted a bid below the regional reference");
            var distant = seller with { HexPosition = smith.HexPosition, DemoLocationId = smith.DemoLocationId };
            Check(MarketOrderDecisions.LocalMaterialOrder(observed, distant, DecisionSource.Npc) is null,
                "The absent smith used the live local order book");
            var blind = WorldCodec.Clone(observed);
            blind.Characters[index] = distant;
            Check(DemoMarketTransport.Choose(blind, distant, DecisionSource.Npc) is null,
                "The smith must not navigate toward a bid never observed");
            var noBid = WorldCodec.Clone(world);
            noBid.Characters[index] = distant;
            var inquiry = DemoMarketTransport.Survey(noBid, distant, DecisionSource.Npc);
            var awayFromBid = DemoMarketTransport.Survey(blind, distant, DecisionSource.Npc);
            Check(inquiry is { Kind: ActionKind.Travel } && awayFromBid is { Kind: ActionKind.Travel } &&
                awayFromBid.TargetId == inquiry.TargetId &&
                awayFromBid.DecisionDetail == inquiry.DecisionDetail,
                "The survey used remote bidding information");
            var inquiryEngine = new SimulationEngine(noBid);
            inquiryEngine.Submit(inquiry!);
            inquiryEngine.AdvanceTo(HexNavigation.Duration(noBid, distant, inquiry!.TargetId) * DiscreteTime.SecondsPerStep(noBid));
            var surveyed = inquiryEngine.Snapshot();
            var visitor = surveyed.Characters[index];
            Check(MarketOrderDecisions.LocalMaterialOrder(surveyed, visitor, DecisionSource.Npc)?.Kind != ActionKind.PlaceMarketSell &&
                surveyed.Time!.MarketOrders!.Knowledge[smithId][$"{region.MarketOwner}:{item}"].Bids.Length == 0 &&
                surveyed.Time.MarketOrders.Fills.Count == 0, "An empty market created a sale or did not record the visit");
            surveyed.Characters[index] = distant;
            Check(DemoMarketTransport.Survey(surveyed, distant, DecisionSource.Npc) is null,
                "An empty survey immediately sent the merchant back to the same market");
            var order = MarketOrderDecisions.LocalMaterialOrder(observed, seller, DecisionSource.Npc);
            Check(order is { Kind: ActionKind.PlaceMarketSell, Quantity: 2 } && order.ResourceId == item,
                "The new rules did not offer the owned surplus to the local bid");
            var stockGoal = WorldCodec.Clone(observed);
            long heldForWork = Inventory.Balance(stockGoal, smithId, item) - 1;
            var plannedSeller = seller with { InventoryGoals =
                [new(InventoryGoalHorizon.Short, item, reserve), new(InventoryGoalHorizon.Long, item, heldForWork)] };
            stockGoal.Characters[index] = plannedSeller;
            Check(MarketOrderDecisions.LocalMaterialOrder(stockGoal, plannedSeller, DecisionSource.Npc) is
                { Kind: ActionKind.PlaceMarketSell, Quantity: 1 },
                "The local sale spent stock reserved by the larger goal or counted the same inventory twice");
            var delayedSale = new SimulationEngine(stockGoal);
            delayedSale.Submit(order!);
            delayedSale.AdvanceTo(MarketOrders.Now(stockGoal) + DiscreteTime.SecondsPerStep(stockGoal));
            var rejectedSale = delayedSale.Snapshot();
            Check(!rejectedSale.Time!.MarketOrders!.Orders.ContainsKey(order!.Id) &&
                rejectedSale.Events.Any(entry => entry.ActionId == order.Id && entry.Kind == "Rejected" &&
                    entry.Detail.Contains("庫存目標", StringComparison.Ordinal)) &&
                Inventory.Balance(rejectedSale, smithId, item) == heldForWork + 1,
                "A previously selected autonomous sale ignored the later inventory goal at admission.");
            var delivery = WorldCodec.Clone(observed);
            delivery.Characters[index] = distant;
            var deliveryMarket = delivery.Time!.MarketOrders!;
            string memoryKey = $"{region.MarketOwner}:{item}";
            var memory = deliveryMarket.Knowledge[smithId][memoryKey];
            deliveryMarket.Knowledge[smithId][memoryKey] = memory with { ExpiresAt = MarketOrders.Now(delivery) };
            Check(DemoMarketTransport.Choose(delivery, distant, DecisionSource.Npc) is null,
                "The smith departed after the known quote expired");
            deliveryMarket.Knowledge[smithId][memoryKey] = memory;
            var trip = DemoMarketTransport.Choose(delivery, distant, DecisionSource.Npc);
            Check(trip is { Kind: ActionKind.Travel }, "The learned and reachable bid did not schedule a physical trip");
            var retainedDelivery = WorldCodec.Clone(delivery);
            var retainedCarrier = distant with
            {
                InventoryGoals = [new(InventoryGoalHorizon.Long, item, Inventory.Balance(delivery, smithId, item))]
            };
            retainedDelivery.Characters[index] = retainedCarrier;
            Check(DemoMarketTransport.Choose(retainedDelivery, retainedCarrier, DecisionSource.Npc) is null,
                "A remembered bid dispatched stock reserved for later use");
            var unsurveyed = WorldCodec.Clone(noBid);
            unsurveyed.Characters[index] = retainedCarrier;
            Check(inquiry!.DecisionDetail!.Contains($"（{item}）", StringComparison.Ordinal) &&
                DemoMarketTransport.Survey(unsurveyed, retainedCarrier, DecisionSource.Npc)?.DecisionDetail?
                    .Contains($"（{item}）", StringComparison.Ordinal) != true,
                "A market survey used a resource whose entire stock was reserved.");
            var shipment = new SimulationEngine(delivery);
            shipment.Submit(trip!);
            long arrivedAt = checked(MarketOrders.Now(delivery) +
                HexNavigation.Duration(delivery, distant, trip!.TargetId) * DiscreteTime.SecondsPerStep(delivery));
            shipment.AdvanceTo(arrivedAt);
            var arrived = shipment.Snapshot();
            var carrier = arrived.Characters.Single(actor => actor.Id == smithId);
            Check(HexNavigation.Position(arrived.HexMap!, carrier) == region.Town &&
                Inventory.Balance(arrived, smithId, item) == Inventory.Balance(delivery, smithId, item) &&
                arrived.Time!.MarketOrders!.Fills.Count == 0,
                "Delivery must carry actual stock and may not settle while traveling");
            var localSale = MarketOrderDecisions.LocalMaterialOrder(arrived, carrier, DecisionSource.Npc);
            Check(localSale is { Kind: ActionKind.PlaceMarketSell, Quantity: 2 }, "The delivered stock did not match the live bid");
            shipment.Submit(localSale!);
            shipment.AdvanceTo(arrivedAt + MarketOrders.Duration(arrived));
            Check(shipment.Snapshot().Time!.MarketOrders!.Fills.Single().BuyOrderId == bid.Id,
                "The delivery must use normal matching at the destination");
            var cross = WorldCodec.Clone(observed);
            var crossMap = cross.HexMap!;
            var frontier = crossMap.Regional!.Routes.Where(route => route.Open && (route.FromRegion == region.Id || route.ToRegion == region.Id))
                .Select(route => route.FromRegion == region.Id ? route.To : route.From)
                .MinBy(cell => cell.DistanceTo(region.Town));
            var carrierAway = seller with { RegionId = RegionGeometry.At(crossMap, frontier)!.Id,
                HexPosition = frontier, DemoLocationId = RegionGeometry.LocalPlace(crossMap, frontier) };
            cross.Characters[index] = carrierAway;
            var legacyCross = WorldCodec.Clone(cross);
            var legacyBook = legacyCross.Time!.MarketOrders!;
            legacyBook.Settings = legacyBook.Settings with { Rules = legacyBook.Settings.Rules with { DemoCrossRegionQuoteTicks = null } };
            Check(DemoMarketTransport.Choose(legacyCross, carrierAway, DecisionSource.Npc) is null,
                "The old market snapshot unexpectedly traveled across regions");
            var crossTrip = DemoMarketTransport.Choose(cross, carrierAway, DecisionSource.Npc);
            Check(crossTrip is { Kind: ActionKind.Travel } && crossTrip.TargetId == region.Town.ToString(),
                $"The merchant did not follow its known other-region quote. Route={HexNavigation.Duration(cross, carrierAway, region.Town.ToString())}; " +
                $"deadline={cross.Time!.MarketOrders!.Knowledge[smithId][memoryKey].CrossRegionExpiresAt}");
            var crossEngine = new SimulationEngine(cross);
            crossEngine.Submit(crossTrip!);
            long crossArrival = MarketOrders.Now(cross) + HexNavigation.Duration(cross, carrierAway, crossTrip!.TargetId) *
                DiscreteTime.SecondsPerStep(cross);
            crossEngine.AdvanceTo(crossArrival);
            var across = crossEngine.Snapshot();
            Check(across.Characters[index].HexPosition == region.Town &&
                across.Time!.MarketOrders!.Fills.Count == 0 &&
                Inventory.Balance(across, smithId, item) == Inventory.Balance(cross, smithId, item),
                "Cross-region shipment delivered or changed the goods before reaching market");
            var crossSale = MarketOrderDecisions.LocalMaterialOrder(across, across.Characters[index], DecisionSource.Npc);
            Check(crossSale is { Kind: ActionKind.PlaceMarketSell, Quantity: 2 }, "Cross-region carrier could not sell the owned goods after arrival");
            crossEngine.Submit(crossSale!);
            crossEngine.AdvanceTo(crossArrival + MarketOrders.Duration(across));
            Check(crossEngine.Snapshot().Time!.MarketOrders!.Fills.Single().BuyOrderId == bid.Id,
                "Cross-region delivery did not pay from the original funded order");

            var staggered = new SimulationEngine(world);
            var lowBid = bid with { Id = "surplus-test-earlier-low-bid", LimitPrice = price - 1 };
            staggered.Submit(lowBid);
            staggered.AdvanceTo(MarketOrders.Duration(world));
            var beforeFair = staggered.Snapshot();
            long lowExpiry = beforeFair.Time!.MarketOrders!.Orders[lowBid.Id].ExpiresAt;
            var lowQuote = MarketOrders.Observe(beforeFair, smithId, region.MarketOwner, item)!;
            Check(lowQuote.Bids.Length == 1 && lowQuote.CrossRegionExpiresAt is null,
                "The visible below-reference bid was made actionable across regions");
            long duration = MarketOrders.Duration(world);
            staggered.AdvanceTo(lowExpiry - 2 * duration);
            staggered.Submit(bid);
            staggered.AdvanceTo(lowExpiry - duration);
            var bothBids = staggered.Snapshot();
            var fairQuote = MarketOrders.Observe(bothBids, smithId, region.MarketOwner, item)!;
            Check(fairQuote.Bids.Length == 2 && fairQuote.CrossRegionExpiresAt > lowExpiry &&
                fairQuote.CrossRegionExpiresAt <= bothBids.Time!.MarketOrders!.Orders[bid.Id].ExpiresAt,
                "The observed fair bid incorrectly inherited the low bid's earlier expiry");
            var travelingSmith = bothBids.Characters[index] with
            {
                RegionId = carrierAway.RegionId, HexPosition = frontier, DemoLocationId = carrierAway.DemoLocationId
            };
            bothBids.Characters[index] = travelingSmith;
            Check(DemoMarketTransport.Choose(bothBids, travelingSmith, DecisionSource.Npc) is { Kind: ActionKind.Travel },
                "The carrier did not use the actual valid bid's travel window");

            opened.Submit(order!);
            opened.AdvanceTo(1200);
            var settled = opened.Snapshot();
            Check(Inventory.Balance(settled, smithId, item) >= reserve &&
                settled.Time!.MarketOrders!.Fills.Count(fill => fill.BuyOrderId == bid.Id && fill.SellOrderId == order!.Id) == 1,
                "The actual market did not conserve reserve stock and fill once");
        }),
        ("S04 actual unbridged travel spends crossing stamina and stops safely when exhausted", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("渡河體力", 73419, role);
            var map = world.HexMap!;
            var land = map.Tiles.Where(tile => HexNavigation.Passable(tile) && HexNavigation.Cost(map, tile) == 1)
                .ToDictionary(tile => tile.Coord);
            var (from, to) = land.Keys.SelectMany(a => a.Neighbors().Where(b => land.ContainsKey(b) &&
                RegionGeometry.At(map, a) == RegionGeometry.At(map, b) && RegionGeometry.HasRiverEdge(map, a, b) &&
                land[a].PlaceId is null && land[b].PlaceId is null).Select(b => (a, b))).First();
            var roleIndex = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var player = world.Characters[roleIndex];
            var expectedRules = world.StaminaRules!;
            WorldState Run(bool bridge, int stamina)
            {
                var fixture = WorldCodec.Clone(world);
                fixture.HexMap!.Bridges = bridge ? [new(from, to)] : null;
                fixture.Characters[roleIndex] = player with
                {
                    HexPosition = from, RegionId = RegionGeometry.At(map, from)!.Id,
                    DemoLocationId = RegionGeometry.LocalPlace(map, from),
                    Stamina = player.Stamina! with { Current = stamina }
                };
                var request = Travel("river-crossing-travel", to.ToString(), player.Id);
                var error = ActionValidator.Validate(fixture, request);
                Check(error is null, $"Travel fixture rejected: {error}");
                long ticks = HexNavigation.StepCost(fixture.HexMap!, from, land[to]);
                long expectedStamina = StaminaCalculator.Cost(ActionKind.Travel, expectedRules) +
                    (bridge ? 0 : map.Regional!.Frontier!.Rules.Rivers!.CrossingStamina!.Value);
                var forecast = HexTravelKnowledge.Estimate(fixture, fixture.Characters[roleIndex], to.ToString(), nearbyOnly: true);
                Check(forecast is { } present && present with { HighestPredatorChance = null } ==
                    new HexTravelEstimate(ticks, TimeActions.Cost(fixture, request), expectedStamina),
                    "Forecast diverged from the travel cost or bridge discount");
                var distant = land.Keys.First(cell => cell.DistanceTo(from) > 1 &&
                    RegionGeometry.At(map, cell) == RegionGeometry.At(map, from));
                Check(HexTravelKnowledge.Estimate(fixture, fixture.Characters[roleIndex], distant.ToString(), nearbyOnly: true) is null,
                    "Forecast disclosed an unobserved route");
                var engine = new SimulationEngine(fixture);
                engine.Submit(request);
                long seconds = HexNavigation.StepCost(fixture.HexMap!, from, land[to]) * DiscreteTime.SecondsPerStep(fixture);
                engine.AdvanceTo(seconds);
                return engine.Snapshot();
            }
            int cost = map.Regional!.Frontier!.Rules.Rivers!.CrossingStamina!.Value;
            var crossed = Run(false, 100);
            var bridged = Run(true, 100);
            var stopped = Run(false, StaminaCalculator.Cost(ActionKind.Travel, expectedRules));
            Check(crossed.Characters[roleIndex].HexPosition == to && bridged.Characters[roleIndex].HexPosition == to &&
                crossed.Characters[roleIndex].Stamina!.Current == bridged.Characters[roleIndex].Stamina!.Current - cost &&
                crossed.Events.Count(e => e.Kind == "RiverCrossingStaminaSpent") == 1 &&
                bridged.Events.All(e => e.Kind != "RiverCrossingStaminaSpent"), "Crossing or bridge stamina diverged");
            Check(stopped.Characters[roleIndex].HexPosition == from && stopped.HexMap!.Journeys.Count == 0 &&
                stopped.Events.Any(e => e.Kind == "TravelInterrupted" && e.Detail == "渡河體力不足") &&
                stopped.Events.All(e => e.Kind != "RiverCrossingStaminaSpent"), "Insufficient stamina did not stop before the river");
        }),
        ("S04 the published coast is deterministic across chunks and survives SQLite", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("北方海岸", 73419, role);
            var before = world.HexMap!.Tiles.ToArray();
            var reverse = WorldCodec.Clone(world);
            var old = WorldCodec.Clone(world);
            old.HexMap!.Regional!.Frontier = new()
            {
                Rules = old.HexMap.Regional.Frontier!.Rules with { NorthCoast = null }
            };
            var left = new HexCoord(5, 0);
            var right = new HexCoord(20, 0);
            RegionalFrontierGeneration.Observe(world.HexMap, left);
            RegionalFrontierGeneration.Observe(world.HexMap, right);
            RegionalFrontierGeneration.Observe(reverse.HexMap!, right);
            RegionalFrontierGeneration.Observe(reverse.HexMap!, left);
            RegionalFrontierGeneration.Observe(old.HexMap, left);
            Check(world.HexMap.Tiles.Take(before.Length).SequenceEqual(before) &&
                world.HexMap.Tiles.Count == before.Length + 512, "Generation modified already-published land");
            Check(world.HexMap.Tiles.OrderBy(tile => (tile.Coord.Q, tile.Coord.R)).SequenceEqual(
                    reverse.HexMap!.Tiles.OrderBy(tile => (tile.Coord.Q, tile.Coord.R))),
                "Coast depends on discovery order");
            Check(old.HexMap.Tiles.All(tile => tile.Terrain != HexTerrain.Ocean),
                "An earlier rules snapshot generated a new coastline");
            var water = world.HexMap.Tiles.Where(tile => tile.Terrain == HexTerrain.Ocean)
                .Select(tile => tile.Coord).ToHashSet();
            Check(water.Count > 0 && water.Contains(new(15, -16)) && water.Contains(new(16, -16)),
                "Coast did not continue across the frontier seam");
            var shore = world.HexMap.Tiles.First(tile => HexNavigation.Passable(tile) &&
                tile.Coord.Neighbors().Any(water.Contains) && FreshWater.At(world.HexMap, tile.Coord) == FreshWaterLevel.Ordinary);
            var sea = shore.Coord.Neighbors().First(water.Contains);
            Check(HexNavigation.Path(world.HexMap, shore.Coord, sea) is null,
                "The generated coast allowed walking into the ocean");
            string file = Path.Combine(Path.GetTempPath(), "s04-coast-" + Guid.NewGuid() + ".sqlite");
            try
            {
                var store = WorldStores.ForPath(file);
                store.Save(file, world);
                var reload = store.Load(file);
                Check(WorldCodec.Digest(reload) == WorldCodec.Digest(world) &&
                    FreshWater.At(reload.HexMap!, shore.Coord) == FreshWaterLevel.Ordinary,
                    "The coast or freshwater changed after saving");
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }),
        ("S06 ordinary herb carriers follow only personally known regional bids and deliver owned goods", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("散修運交藥草", 73419, role);
            var map = world.HexMap!;
            var region = map.Regional!.Regions[0];
            int buyerIndex = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var buyer = world.Characters[buyerIndex] with
                { HexPosition = region.Town, DemoLocationId = "town", RegionId = region.Id };
            world.Characters[buyerIndex] = buyer;
            int carrierIndex = world.Characters.FindIndex(actor => actor.Id != buyer.Id && !actor.Hostile &&
                actor.TestProfession == TestProfession.None && actor.OrganizationId is null);
            var origin = map.Regional.Routes.Where(route => route.Open && (route.FromRegion == region.Id || route.ToRegion == region.Id))
                .Select(route => route.FromRegion == region.Id ? route.To : route.From).MinBy(cell => cell.DistanceTo(region.Town));
            var carrier = world.Characters[carrierIndex] with
            {
                Aspiration = Aspiration.Wealth, HexPosition = region.Town, DemoLocationId = "town", RegionId = region.Id
            };
            carrier = carrier with { DesiredStones = Inventory.Balance(world, carrier.Id, "spirit-stone") };
            world.Characters[carrierIndex] = carrier;
            world.Ledger.Add(new(world.NextSequence++, 0, "ordinary-herb-cargo", region.ResourceOwner, carrier.Id, "herb", 1, "FixtureTransfer"));
            world.Ledger.Add(new(world.NextSequence++, 0, "ordinary-herb-rations", "$genesis", carrier.Id, "food", 10, "Genesis"));
            long price = world.Time!.MarketOrders!.Settings.BasePrices["herb"];
            var bid = new ActionIntent("ordinary-herb-bid", buyer.Id, region.MarketOwner, "herb", 1, 0,
                DecisionSource.Player, ActionKind.PlaceMarketBuy, LimitPrice: price);
            var engine = new SimulationEngine(world);
            engine.Submit(bid);
            engine.AdvanceTo(MarketOrders.Duration(world));
            var observed = engine.Snapshot();
            var localSale = MarketOrderDecisions.LocalMaterialOrder(observed, observed.Characters[carrierIndex], DecisionSource.Npc);
            var facts = observed.Time!.MarketOrders!.Knowledge.GetValueOrDefault(carrier.Id);
            Check(localSale is { Kind: ActionKind.PlaceMarketSell } &&
                facts?.GetValueOrDefault(region.MarketOwner + ":herb")?.Bids.Length == 1,
                "A normal local decision did not learn the actual funded public bid");
            map = observed.HexMap!;
            carrier = observed.Characters[carrierIndex] with
            {
                RegionId = RegionGeometry.At(map, origin)!.Id, HexPosition = origin,
                DemoLocationId = RegionGeometry.LocalPlace(map, origin)
            };
            observed.Characters[carrierIndex] = carrier;
            Check(DemoMarketTransport.Choose(observed, carrier, DecisionSource.Npc) is null,
                "A real bid revealed a route the carrier had never seen");
            var road = HexNavigation.Path(map, origin, region.Town)!;
            foreach (var cell in road)
                observed.Events.Add(new(observed.NextSequence++, observed.Clock.Tick, "ordinary-herb-prior-route",
                    "HexArrived", $"{carrier.Id}:{cell}"));

            var old = WorldCodec.Clone(observed);
            var oldMarket = old.Time!.MarketOrders!;
            oldMarket.Settings = oldMarket.Settings with { Rules = oldMarket.Settings.Rules with { DemoContinueTradeAfterSavings = false } };
            Check(DemoMarketTransport.Choose(old, carrier, DecisionSource.Npc) is null,
                "A legacy savings-goal carrier started a new remote dispatch");
            var unprovisioned = WorldCodec.Clone(observed);
            long provisions = Inventory.Balance(unprovisioned, carrier.Id, "food");
            unprovisioned.Ledger.Add(new(unprovisioned.NextSequence++, unprovisioned.Clock.Tick, "fixture-unprovisioned-trip",
                carrier.Id, "consumed", "food", provisions, "FixtureTransfer"));
            unprovisioned.Time!.TravelRations = new() { Rules = unprovisioned.Time.TravelRations!.Rules with { StepsPerRation = 1 } };
            Check(DemoMarketTransport.Choose(unprovisioned, carrier, DecisionSource.Npc) is null,
                "An optional post-savings delivery began without required rations");
            var unobserved = WorldCodec.Clone(observed);
            unobserved.Time!.MarketOrders!.Knowledge.Remove(carrier.Id);
            MarketOrderDecisions.LocalMaterialOrder(unobserved, carrier, DecisionSource.Npc);
            Check(DemoMarketTransport.Choose(unobserved, carrier, DecisionSource.Npc) is null,
                "An owner outside the market acquired current bids before visiting");
            var trip = DemoMarketTransport.Choose(observed, carrier, DecisionSource.Npc);
            Check(trip is { Kind: ActionKind.Travel } && trip.TargetId == region.Town.ToString(),
                "The ordinary carrier did not follow its own quote and mapped road");
            long arrival = MarketOrders.Now(observed) +
                HexNavigation.Duration(observed, carrier, trip!.TargetId) * DiscreteTime.SecondsPerStep(observed);
            engine = new SimulationEngine(observed);
            engine.Submit(trip);
            engine.AdvanceTo(arrival);
            var delivered = engine.Snapshot();
            var present = delivered.Characters[carrierIndex];
            Check(present.HexPosition == region.Town && delivered.Time!.MarketOrders!.Fills.Count == 0,
                "The cargo sold without reaching its intended market");
            var injured = WorldCodec.Clone(delivered);
            injured.Characters[carrierIndex] = present with { Health = 55 };
            Check(MarketOrderDecisions.LocalMaterialOrder(injured, injured.Characters[carrierIndex], DecisionSource.Npc) is null,
                "A carrier with low health sold the only held treatment herb");
            var sale = MarketOrderDecisions.LocalMaterialOrder(delivered, present, DecisionSource.Npc);
            Check(sale is { Kind: ActionKind.PlaceMarketSell, Quantity: 1, ResourceId: "herb" },
                "The existing local market did not use the real delivered cargo");
            engine.Submit(sale!);
            engine.AdvanceTo(arrival + MarketOrders.Duration(delivered));
            var settled = engine.Snapshot();
            var fill = settled.Time!.MarketOrders!.Fills.Single();
            Check(fill.BuyOrderId == bid.Id && fill.Quantity == 1 && Inventory.Balance(settled, carrier.Id, "herb") == 0,
                "The ordinary carrier's herb or payment bypassed matching or sold twice");
        }),
        ("S04 fresh forest forage provides a finite daily source for travel provisions and restores exactly", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Forest provisions", 73419, role);
            var map = world.HexMap!;
            int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var actor = world.Characters[index];
            var forest = map.Tiles.First(tile => tile.Forest && !tile.Mountain && HexNavigation.Passable(tile) &&
                tile.PlaceId is null && tile.Settlement is null &&
                !map.Sites.Any(site => site.Anchor == tile.Coord) && RegionGeometry.At(map, tile.Coord)?.Id == actor.RegionId &&
                tile.Coord.Neighbors().Any(cell => HexNavigation.Path(map, tile.Coord, cell)?.Count == 1));
            actor = actor with { HexPosition = forest.Coord, DemoLocationId = forest.Coord.ToString() };
            world.Characters[index] = actor;
            var goal = forest.Coord.Neighbors().First(cell => HexNavigation.Path(map, forest.Coord, cell)?.Count == 1);
            var meals = world.Time!.TravelRations!.Rules;
            world.Time.TravelRations = new() { Rules = meals with { StepsPerRation = 1 } };
            var rules = map.DemoForage!.Rules;
            int limit = rules.ForestDailyLimit + (FreshWater.At(map, forest.Coord) == FreshWaterLevel.Abundant ? rules.AbundantWaterBonus : 0);
            long startingFood = Inventory.Balance(world, actor.Id, "food");
            Check(DemoForageActions.Available(world, actor.Id, forest.Coord) == limit &&
                DemoForageActions.Available(world, actor.Id, goal) is null, "Foraging crossed out of the current forest tile");
            var planned = Travel("s04-foraged-trip", goal.ToString(), actor.Id);
            Check(DemoTravelMeals.LocalProvision(world, actor, planned) is { Kind: ActionKind.GatherWildFood, Plan.ResumeTravelTarget: not null },
                "Travel preparations could not plan to forage in the current forest");

            var engine = new SimulationEngine(world);
            long tick = DiscreteTime.SecondsPerStep(world);
            ActionIntent Gather(int attempt) => new($"s04-forage-{attempt}", actor.Id, forest.Coord.ToString(), "food", 1, 0,
                DecisionSource.Player, ActionKind.GatherWildFood);
            for (int attempt = 0; attempt <= limit; attempt++)
            {
                engine.Submit(Gather(attempt));
                engine.AdvanceTo((attempt + 1) * tick);
            }
            var depleted = engine.Snapshot();
            Check(Inventory.Balance(depleted, actor.Id, "food") == startingFood + limit &&
                depleted.HexMap!.DemoForage!.Harvests.Count == limit && DemoForageActions.Available(depleted, actor.Id, forest.Coord) == 0,
                "Forage issued outside the actual daily limit");
            var restored = new SimulationEngine(WorldCodec.Clone(depleted));
            restored.AdvanceTo(tick * world.Time.Rules.TicksPerDay);
            Check(DemoForageActions.Available(restored.Snapshot(), actor.Id, forest.Coord) == limit,
                "Forage did not recover at the same world day after reading the save");
        }),
        ("S04 shore food distinguishes water habitats, keeps land travel and pays a shared daily limit once", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Shore provisions", 73419, role);
            var map = world.HexMap!;
            var originalRules = map.DemoForage!.Rules;
            var amounts = originalRules.Shore ?? throw new InvalidDataException("Missing shore rules");
            RegionalFrontierGeneration.Observe(map, new HexCoord(5, 0));
            RegionalFrontierGeneration.Observe(map, new HexCoord(20, 0));
            var terrain = map.Tiles.ToDictionary(tile => tile.Coord);
            var anchors = map.Sites.Select(site => site.Anchor).ToHashSet();
            var banks = map.Tiles.Where(tile => !tile.Forest && HexNavigation.Passable(tile) &&
                tile.PlaceId is null && tile.Settlement is null && !anchors.Contains(tile.Coord));
            (bool River, bool Lake, bool Coast) Waters(HexCoord cell)
            {
                var near = cell.Neighbors().Where(terrain.ContainsKey).Select(next => terrain[next]).ToArray();
                return (near.Any(tile => !HexNavigation.IsWater(tile) && RegionGeometry.HasRiverEdge(map, cell, tile.Coord)),
                    near.Any(tile => tile.Terrain == HexTerrain.Lake), near.Any(tile => tile.Terrain == HexTerrain.Ocean));
            }
            var river = banks.First(tile => Waters(tile.Coord) is (true, false, false)).Coord;
            var lake = banks.First(tile => Waters(tile.Coord) is (false, true, false)).Coord;
            var coast = banks.First(tile => Waters(tile.Coord) is (false, false, true)).Coord;
            var dry = banks.First(tile => Waters(tile.Coord) is (false, false, false)).Coord;
            int index = world.Characters.FindIndex(person => person.Id == world.ControlledCharacterId);
            var actor = world.Characters[index];
            void Place(HexCoord cell) => world.Characters[index] = actor = actor with
            {
                HexPosition = cell, RegionId = RegionGeometry.At(map, cell)!.Id, DemoLocationId = cell.ToString()
            };
            foreach (var (cell, limit) in new (HexCoord, int?)[] {
                (river, amounts.RiverDailyLimit), (lake, amounts.LakeDailyLimit), (coast, amounts.CoastDailyLimit), (dry, null) })
            {
                Place(cell);
                Check(DemoForageActions.Available(world, actor.Id, cell) == limit,
                    "The local shore capacity did not follow its water habitat");
            }
            var water = lake.Neighbors().First(cell => terrain.GetValueOrDefault(cell)?.Terrain == HexTerrain.Lake);
            Check(HexNavigation.Path(map, lake, water) is null, "A shore food activity opened water travel");
            Place(lake);
            var legacy = WorldCodec.Deserialize(WorldCodec.Serialize(world));
            legacy.HexMap!.DemoForage = new() { Rules = originalRules with { Shore = null } };
            var legacyJson = WorldCodec.Serialize(legacy);
            Check(!legacyJson.Contains("\"Shore\"", StringComparison.Ordinal) &&
                DemoForageActions.Available(WorldCodec.Deserialize(legacyJson), actor.Id, lake) is null,
                "A snapshot without shore rules silently acquired a new supply");
            var engine = new SimulationEngine(world);
            long initial = Inventory.Balance(world, actor.Id, "food");
            long tick = DiscreteTime.SecondsPerStep(world);
            for (int i = 0; i <= amounts.LakeDailyLimit; i++)
            {
                engine.Submit(new($"lake-provision:{i}", actor.Id, lake.ToString(), "food", 1, 0,
                    DecisionSource.Player, ActionKind.GatherWildFood));
                engine.AdvanceTo((i + 1) * tick);
            }
            var depleted = engine.Snapshot();
            Check(Inventory.Balance(depleted, actor.Id, "food") == initial + amounts.LakeDailyLimit &&
                depleted.HexMap!.DemoForage!.Harvests.Count == amounts.LakeDailyLimit &&
                DemoForageActions.Available(depleted, actor.Id, lake) == 0,
                "The real shoreline issued beyond its shared daily supply");
            string path = Path.Combine(Path.GetTempPath(), $"s04-shore-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = new SqliteWorldStore();
                store.Save(path, depleted);
                var loaded = store.Load(path);
                Check(DemoForageActions.Available(loaded, actor.Id, lake) == 0 &&
                    WorldCodec.Digest(loaded) == WorldCodec.Digest(depleted),
                    "SQLite did not preserve the shoreline limit or issued receipts");
                var restored = new SimulationEngine(loaded);
                restored.AdvanceTo(tick * world.Time!.Rules.TicksPerDay);
                Check(DemoForageActions.Available(restored.Snapshot(), actor.Id, lake) == amounts.LakeDailyLimit,
                    "The original daily shore supply did not reset after loading");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }),
        ("S04 a newly established site keeps prior shore receipts and blocks later gathering", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "sect-leader");
            var world = PlayableDemoScenario.Create("Shore site history", 73419, role);
            var map = world.HexMap!;
            var lakes = map.Tiles.Where(tile => tile.Terrain == HexTerrain.Lake).Select(tile => tile.Coord).ToHashSet();
            int actorIndex = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var actor = world.Characters[actorIndex];
            int tileIndex = map.Tiles.FindIndex(tile => !tile.Forest && HexNavigation.Passable(tile) &&
                tile.Settlement is null && tile.PlaceId is null && !map.Sites.Any(site => site.Anchor == tile.Coord) &&
                tile.Coord.Neighbors().Any(lakes.Contains) && RegionGeometry.At(map, tile.Coord) is not null);
            var anchor = map.Tiles[tileIndex].Coord;
            world.Characters[actorIndex] = actor with
            {
                HexPosition = anchor, RegionId = RegionGeometry.At(map, anchor)!.Id, DemoLocationId = anchor.ToString()
            };
            map.Tiles[tileIndex] = map.Tiles[tileIndex] with { LocalOrganizationId = actor.OrganizationId };
            var template = map.Sites.First(site => site.OrganizationId == actor.OrganizationId);
            var site = template with { Id = "shore-history-outpost", Anchor = anchor };
            var simulation = new SimulationEngine(world);
            var gather = new ActionIntent("before-shore-site", actor.Id, anchor.ToString(), "food", 1, 0,
                DecisionSource.Player, ActionKind.GatherWildFood);
            simulation.Submit(gather);
            simulation.AdvanceTo(DiscreteTime.SecondsPerStep(world) * 2L);
            Check(simulation.Snapshot().HexMap!.DemoForage!.Harvests.Single().ActionId == gather.Id &&
                simulation.EstablishHexSite(site, "after-shore-foraging", actor.Id),
                "A valid earlier harvest prevented the normal site establishment");
            var occupied = simulation.Snapshot();
            WorldIntegrity.Validate(occupied);
            Check(DemoForageActions.Available(occupied, actor.Id, anchor) is null &&
                occupied.HexMap!.DemoForage!.Harvests.Single().ActionId == gather.Id,
                "A new site erased the existing harvest or still permitted further gathering");
        }),
        ("S04 a traveler without a shop can hunt one real ration and continue the saved route", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Travel hunting", 73419, role);
            var map = world.HexMap!;
            int index = world.Characters.FindIndex(actor => actor.Id != world.ControlledCharacterId && !actor.Hostile &&
                actor.RegionId == map.Regional!.Regions[0].Id && Inventory.Balance(world, actor.Id, "food") == 0);
            var actor = world.Characters[index];
            var origin = map.Tiles.First(tile => tile.Terrain == HexTerrain.Plains && HexNavigation.Passable(tile) &&
                !tile.Mountain && !tile.Forest && tile.PlaceId is null && tile.Settlement is null &&
                RegionGeometry.At(map, tile.Coord)?.Id == actor.RegionId &&
                !map.Tiles.Any(neighbor => tile.Coord.IsAdjacentTo(neighbor.Coord) &&
                    (HexNavigation.IsWater(neighbor) || RegionGeometry.HasRiverEdge(map, tile.Coord, neighbor.Coord))) &&
                tile.Coord.Neighbors().Any(cell => HexNavigation.Path(map, tile.Coord, cell)?.Count == 1)).Coord;
            actor = actor with { HexPosition = origin, DemoLocationId = origin.ToString() };
            world.Characters[index] = actor;
            var goal = origin.Neighbors().First(cell => HexNavigation.Path(map, origin, cell)?.Count == 1);
            var rules = world.Time!.TravelRations!.Rules;
            world.Time.TravelRations = new() { Rules = rules with { StepsPerRation = 1 } };
            world.RandomState = 1;
            var planned = Travel("s04-wild-provisions", goal.ToString(), actor.Id, DecisionSource.Npc);
            var hunt = DemoTravelMeals.LocalProvision(world, actor, planned);
            Check(hunt is { Kind: ActionKind.HuntSmallGame } && hunt.TargetId == origin.ToString(),
                "Travel planning did not use the local hunt as the food source");
            var engine = new SimulationEngine(world);
            engine.Submit(hunt!);
            long tick = DiscreteTime.SecondsPerStep(world);
            engine.AdvanceTo(tick);
            var supplied = engine.Snapshot();
            Check(Inventory.Balance(supplied, actor.Id, "food") == 1 &&
                supplied.HexMap!.DemoWildHunting!.Hunts.Single().Caught, "The traveler did not obtain actual local food");
            AutonomousDecisions.Queue(supplied, new UtilityPlanner(), requestedActors: [actor.Id]);
            var resumed = supplied.Pending.Single(item => item.Intent.ActorId == actor.Id).Intent;
            Check(resumed.Kind == ActionKind.Travel && resumed.TargetId == planned.TargetId,
                "The hunt erased the traveler's original destination");
            engine = new SimulationEngine(supplied);
            engine.AdvanceTo(12 * tick);
            var arrived = engine.Snapshot();
            Check(arrived.Characters.Single(item => item.Id == actor.Id).HexPosition == goal &&
                arrived.Ledger.Count(entry => entry.ActionId == resumed.Id && entry.Reason == "TravelRationConsumed") == 1 &&
                arrived.HexMap!.DemoWildHunting!.Hunts.Count == 1, "The traveler did not consume one real ration on the original route");
        }),
        ("S04 buys affordable food for a known local departure before spending it on the route", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Travel provisions", 73419, role);
            var map = world.HexMap!;
            var town = map.Regional!.Regions[0].Town;
            var settlement = world.Settlements.Single(item => map.Sites.Any(site => site.Id == item.SiteId && site.Anchor == town));
            int index = world.Characters.FindIndex(actor => actor.Id != world.ControlledCharacterId && !actor.Hostile &&
                actor.RegionId == map.Regional.Regions[0].Id && Inventory.Balance(world, actor.Id, "food") == 0);
            var traveler = world.Characters[index] with { HexPosition = town, DemoLocationId = RegionGeometry.LocalPlace(map, town) };
            world.Characters[index] = traveler;
            var meals = world.Time!.TravelRations!;
            world.Time.TravelRations = new() { Rules = meals.Rules with { StepsPerRation = 1 } };
            world.Time.TravelRations.Progress[traveler.Id] = new(0, 1);
            world.Ledger.Add(new(world.NextSequence++, 0, "s04-capital", "$genesis", traveler.Id, "spirit-stone", 20, "Genesis"));
            world.Ledger.Add(new(world.NextSequence++, 0, "s04-local-food", "$genesis", settlement.OrganizationId, "food", 200, "Genesis"));
            var visible = town.Neighbors().First(cell => HexNavigation.Path(map, town, cell)?.Count == 1);
            var hidden = map.Tiles.First(tile => HexNavigation.Passable(tile) && tile.Coord.DistanceTo(town) == 2 &&
                HexNavigation.Path(map, town, tile.Coord)?.Count == 2).Coord;
            var travel = Travel("s04-provisioned-trip", visible.ToString(), traveler.Id, DecisionSource.Npc);
            Check(DemoTravelMeals.LocalProvision(world, traveler, travel with { TargetId = hidden.ToString() }) is null,
                "Provision planning used terrain the traveler had never seen");
            var purchase = DemoTravelMeals.LocalProvision(world, traveler, travel);
            Check(purchase is { Kind: ActionKind.SettlementBuy, Quantity: 1, ResourceId: "food" } && purchase.TargetId == settlement.Id,
                "The traveler did not request an affordable meal from the current settlement");
            var poor = WorldCodec.Clone(world);
            long unitPrice = poor.SettlementRules!.Prices.Single(price => price.Item == "food").Sell;
            long cash = Inventory.Balance(poor, traveler.Id, "spirit-stone");
            poor.Ledger.Add(new(poor.NextSequence++, 0, "s04-ration-budget", traveler.Id, "consumed", "spirit-stone",
                cash - unitPrice, "FixtureTransfer"));
            poor.Events.Add(new(poor.NextSequence++, poor.Clock.Tick, "s04-known-longer-route", "HexArrived", $"{traveler.Id}:{hidden}"));
            var longer = travel with { Id = "s04-partial-rations", TargetId = hidden.ToString() };
            var partial = DemoTravelMeals.LocalProvision(poor, traveler, longer);
            Check(poor.Time!.TravelRations!.Needed(traveler.Id, 2) == 2 &&
                partial is { Kind: ActionKind.SettlementBuy, Quantity: 1 } && partial.Plan?.ResumeTravelTarget == longer.TargetId,
                "A traveler who could not pay for the entire trip skipped the one affordable ration");
            var saving = WorldCodec.Clone(world);
            saving.Events.Add(new(saving.NextSequence++, saving.Clock.Tick, "s04-saving-traveler-route", "HexArrived", $"{traveler.Id}:{hidden}"));
            var savingTraveler = traveler with { InventoryGoals = [new(InventoryGoalHorizon.Long, "spirit-stone", cash - unitPrice)] };
            saving.Characters[index] = savingTraveler;
            Check(DemoTravelMeals.LocalProvision(saving, savingTraveler, longer) is { Kind: ActionKind.SettlementBuy, Quantity: 1 },
                "A planned ration purchase failed to use just the funds above the saved money reserve");
            var poorEngine = new SimulationEngine(poor);
            poorEngine.Submit(partial!);
            poorEngine.AdvanceTo(4 * DiscreteTime.SecondsPerStep(poor));
            var supplied = poorEngine.Snapshot();
            Check(supplied.Ledger.Count(entry => entry.ActionId == partial!.Id && entry.Quantity == unitPrice &&
                    entry.From == traveler.Id && entry.Reason == "SettlementShopPayment") == 1 &&
                Inventory.Balance(supplied, traveler.Id, "food") == 1,
                "Partially filling the ration budget did not use the normal paid settlement receipt");
            var engine = new SimulationEngine(world);
            long tick = DiscreteTime.SecondsPerStep(world);
            engine.Submit(purchase!);
            engine.AdvanceTo(4 * tick);
            var funded = engine.Snapshot();
            Check(funded.Ledger.Any(entry => entry.ActionId == purchase!.Id && entry.To == traveler.Id && entry.Reason == "SettlementShopGoods") &&
                funded.Ledger.Any(entry => entry.ActionId == purchase!.Id && entry.From == traveler.Id && entry.Reason == "SettlementShopPayment") &&
                DemoTravelMeals.LocalProvision(funded, traveler, travel) is null, "The local purchase was not settled or was planned twice");
            var restored = WorldCodec.Clone(funded);
            Check(restored.Plans.Single(plan => plan.ActorId == traveler.Id) is
                { Steps: [ActionKind.Travel], ResumeTravelTarget: not null }, "The accepted purchase lost the original route on reload");
            AutonomousDecisions.Queue(restored, new UtilityPlanner(), requestedActors: [traveler.Id]);
            var resumed = restored.Pending.Single(item => item.Intent.ActorId == traveler.Id).Intent;
            Check(resumed is { Kind: ActionKind.Travel } && resumed.TargetId == travel.TargetId,
                "The NPC did not resume the original route after the purchase");
            engine = new SimulationEngine(restored);
            engine.AdvanceTo(12 * tick);
            var arrived = engine.Snapshot();
            Check(arrived.Characters.Single(actor => actor.Id == traveler.Id).HexPosition == visible &&
                Inventory.Balance(arrived, traveler.Id, "food") == 0 &&
                arrived.Ledger.Count(entry => entry.ActionId == resumed.Id && entry.Reason == "TravelRationConsumed") == 1 &&
                arrived.Time!.TravelRations!.Progress[traveler.Id].MissedMeals == 1 &&
                arrived.Plans.All(plan => plan.ActorId != traveler.Id),
                "The paid ration was not consumed on arrival or earlier hunger history was lost");
        }),
        ("S04 NPC makes one known settlement detour for rations and resumes after SQLite restore", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("繞路口糧", 73419, role);
            var map = world.HexMap!;
            var region = map.Regional!.Regions[0];
            var town = region.Town;
            var settlement = world.Settlements.Single(item => map.Sites.Any(site => site.Id == item.SiteId && site.Anchor == town));
            var pair = (from origin in town.Neighbors()
                        from goal in town.Neighbors()
                        where origin != goal && origin.IsAdjacentTo(goal) &&
                            RegionGeometry.At(map, origin)?.Id == region.Id && RegionGeometry.At(map, goal)?.Id == region.Id &&
                            HexNavigation.Path(map, origin, town)?.Count == 1 &&
                            HexNavigation.Path(map, town, goal)?.Count == 1 &&
                            HexNavigation.Path(map, origin, goal)?.Count == 1
                        select (Origin: origin, Goal: goal)).First();
            var candidate = world.Characters.FindIndex(actor => actor.Id != world.ControlledCharacterId && !actor.Hostile &&
                actor.RegionId == region.Id && Inventory.Balance(world, actor.Id, "food") == 0);
            var actor = world.Characters[candidate] with
                { HexPosition = pair.Origin, DemoLocationId = RegionGeometry.LocalPlace(map, pair.Origin) };
            world.Characters[candidate] = actor;
            map.DemoForage = null;
            map.DemoWildHunting = null;
            world.Time!.TravelRations = new() { Rules = world.Time.TravelRations!.Rules with { StepsPerRation = 1 } };
            world.Ledger.Add(new(world.NextSequence++, 0, "s04-detour-budget", "$genesis", actor.Id, "spirit-stone", 20, "Genesis"));
            world.Ledger.Add(new(world.NextSequence++, 0, "s04-detour-food", "$genesis", settlement.OrganizationId, "food", 200, "Genesis"));
            var travel = Travel("s04-detour-trip", pair.Goal.ToString(), actor.Id, DecisionSource.Npc);
            var detour = DemoTravelMeals.LocalProvision(world, actor, travel);
            Check(detour is { Kind: ActionKind.Travel, Plan: { Steps: [ActionKind.Travel, ActionKind.SettlementBuy, ActionKind.Travel] } } &&
                detour.TargetId == town.ToString() && detour.Plan.ResumeTravelTarget == travel.TargetId &&
                detour.Plan.RationDetourSettlementId == settlement.Id,
                "An affordable known one-step detour did not retain both itinerary legs");
            Check(ActionValidator.Validate(world, detour! with { TargetId = travel.TargetId }) is not null,
                "A ration detour plan could be dispatched to the wrong first stop");

            var legacy = WorldCodec.Clone(world);
            legacy.Time!.TravelRations = new() { Rules = legacy.Time.TravelRations!.Rules with { MaximumDetourSteps = 0 } };
            Check(DemoTravelMeals.LocalProvision(legacy, actor, travel) is null, "The compatible old snapshot used detours");
            var engine = new SimulationEngine(world);
            engine.Submit(detour!);
            long tick = DiscreteTime.SecondsPerStep(world);
            engine.AdvanceTo(4 * tick);
            var atTown = engine.Snapshot();
            var arrived = atTown.Characters[candidate];
            Check(arrived.HexPosition == town && atTown.Plans.Single(plan => plan.ActorId == actor.Id) is
                { Steps: [ActionKind.SettlementBuy, ActionKind.Travel], RationDetourSettlementId: not null },
                "Detour arrival lost the itinerary or tried to spend before reaching the town");

            string file = Path.Combine(Path.GetTempPath(), $"s04-ration-detour-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(file);
                store.Save(file, atTown);
                var restored = store.Load(file);
                var soldOut = WorldCodec.Clone(restored);
                long pantry = Inventory.Balance(soldOut, settlement.OrganizationId, "food");
                soldOut.Ledger.Add(new(soldOut.NextSequence++, soldOut.Clock.Tick, "s04-detour-sold-out",
                    settlement.OrganizationId, "consumed", "food", pantry, "FixtureTransfer"));
                AutonomousDecisions.Queue(soldOut, new UtilityPlanner(), requestedActors: [actor.Id]);
                var fallback = soldOut.Pending.Single(item => item.Intent.ActorId == actor.Id).Intent;
                Check(fallback.Kind == ActionKind.Travel && fallback.TargetId == travel.TargetId &&
                    fallback.Plan?.RationDetourSettlementId is null,
                    "Depleted stock sent the actor to a second market or lost the original itinerary");
                AutonomousDecisions.Queue(restored, new UtilityPlanner(), requestedActors: [actor.Id]);
                var purchase = restored.Pending.Single(item => item.Intent.ActorId == actor.Id).Intent;
                Check(purchase is { Kind: ActionKind.SettlementBuy, Quantity: 1 } && purchase.TargetId == settlement.Id,
                    "A restored detour did not buy at the actual reached settlement");
                engine = new SimulationEngine(restored);
                engine.AdvanceTo(8 * tick);
                var paid = engine.Snapshot();
                Check(paid.Ledger.Count(entry => entry.ActionId == purchase.Id && entry.Reason == "SettlementShopPayment" &&
                        entry.From == actor.Id) == 1 && paid.Plans.Single(plan => plan.ActorId == actor.Id) is
                    { Steps: [ActionKind.Travel], RationDetourSettlementId: null }, "Detour purchase did not settle exactly once");
                AutonomousDecisions.Queue(paid, new UtilityPlanner(), requestedActors: [actor.Id]);
                var resume = paid.Pending.Single(item => item.Intent.ActorId == actor.Id).Intent;
                Check(resume.Kind == ActionKind.Travel && resume.TargetId == travel.TargetId,
                    "The actor planned another detour instead of resuming");
                engine = new SimulationEngine(paid);
                engine.AdvanceTo(12 * tick);
                var done = engine.Snapshot();
                Check(done.Characters[candidate].HexPosition == pair.Goal &&
                    done.Ledger.Count(entry => entry.From == actor.Id && entry.ActionId == resume.Id &&
                        entry.Reason == "TravelRationConsumed") == 1,
                    "The NPC did not use its real purchased food on the original destination leg");
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }),
        ("S04 severe hunger comes to rest on the arrived tile without negative stamina", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Hunger exhaustion", 73419, role);
            int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var actor = world.Characters[index];
            var map = world.HexMap!;
            var from = HexNavigation.Position(map, actor);
            var to = from.Neighbors().First(cell => HexNavigation.Path(map, from, cell)?.Count == 1 &&
                !HexNavigation.IsUnbridgedRiverCrossing(map, from, cell));
            int ordinary = StaminaCalculator.Cost(ActionKind.Travel, world.StaminaRules!);
            var rules = world.Time!.TravelRations!.Rules;
            world.Time.TravelRations = new() { Rules = rules with { StepsPerRation = 1, HungryStamina = ordinary } };
            world.Characters[index] = actor with { Stamina = actor.Stamina! with { Current = ordinary } };
            long food = Inventory.Balance(world, actor.Id, "food");
            if (food > 0) world.Ledger.Add(new(world.NextSequence++, 0, "s04-empty-rations", actor.Id, "consumed", "food", food, "FixtureTransfer"));
            var engine = new SimulationEngine(world);
            var departure = Travel("s04-exhaustion-trip", to.ToString(), actor.Id);
            engine.Submit(departure);
            long arrival = HexNavigation.Duration(world, world.Characters[index], to.ToString()) * DiscreteTime.SecondsPerStep(world);
            engine.AdvanceTo(arrival);
            var exhausted = engine.Snapshot();
            Check(exhausted.Characters[index].HexPosition == to &&
                exhausted.Characters[index].Stamina is { Current: 0, Unconscious: true, Resting: true } &&
                exhausted.HexMap!.Journeys.Count == 0 &&
                exhausted.Time!.ActionRuntime!.Actions[departure.Id].Phase == ActionPhase.Interrupted &&
                exhausted.Events.Count(item => item.ActionId == departure.Id && item.Kind == "TravelRationMissed") == 1,
                "The traveler overcharged stamina, continued walking exhausted, or lost the last real position");
        }),
        ("S04 travel across short commands eats actual food and restores hunger progress exactly", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Travel rations", 73419, role);
            var map = world.HexMap!;
            var ration = world.Time!.TravelRations!.Rules with { StepsPerRation = 2 };
            world.Time.TravelRations = new() { Rules = ration };
            string player = world.ControlledCharacterId;
            var actor = world.Characters.Single(character => character.Id == player);
            var from = HexNavigation.Position(map, actor);
            var to = from.Neighbors().First(cell => map.Tiles.Any(tile => tile.Coord == cell && HexNavigation.Passable(tile)) &&
                RegionGeometry.Allows(map, from, cell) && !HexNavigation.IsUnbridgedRiverCrossing(map, from, cell));
            long pantry = Inventory.Balance(world, player, "food");
            if (pantry > 0) world.Ledger.Add(new(world.NextSequence++, 0, "travel-ration-fixture-clear", player, "consumed", "food", pantry, "FixtureTransfer"));
            world.Ledger.Add(new(world.NextSequence++, 0, "travel-ration-fixture", "$genesis", player, "food", 1, "Genesis"));
            var engine = new SimulationEngine(world);
            Walk(engine, to, "ration-1");
            var midpoint = engine.Snapshot();
            var halfway = midpoint.Characters.Single(character => character.Id == player);
            Check(midpoint.Time!.TravelRations!.Progress[player].Steps == 1 && Inventory.Balance(midpoint, player, "food") == 1 &&
                HexTravelKnowledge.Estimate(midpoint, halfway, from.ToString(), nearbyOnly: true)?.Rations == 1,
                "Travel did not save distance between short commands or forecast the meal");
            var resumed = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(midpoint)));
            Walk(engine, from, "ration-2");
            Walk(resumed, from, "ration-2");
            var fed = engine.Snapshot();
            Check(Inventory.Balance(fed, player, "food") == 0 && fed.Ledger.Count(item => item.Reason == "TravelRationConsumed") == 1 &&
                fed.Time!.TravelRations!.Progress.GetValueOrDefault(player) is null &&
                WorldCodec.Digest(fed) == WorldCodec.Digest(resumed.Snapshot()), "One meal was not charged exactly once across the reload");
            Walk(engine, to, "ration-3");
            var before = engine.Snapshot().Characters.Single(character => character.Id == player);
            Walk(engine, from, "ration-4");
            var starved = engine.Snapshot();
            var after = starved.Characters.Single(character => character.Id == player);
            Check(after.Health == before.Health - ration.HungryHealth && after.Mindset == before.Mindset - ration.HungryMindset &&
                before.Stamina!.Current - after.Stamina!.Current == ration.HungryStamina + StaminaCalculator.Cost(ActionKind.Travel, world.StaminaRules!) &&
                starved.Time!.TravelRations!.Progress[player].MissedMeals == 1 &&
                starved.Events.Count(item => item.Kind == "TravelRationMissed") == 1 &&
                starved.Ledger.Count(item => item.Reason == "TravelRationConsumed") == 1, "Missing food did not apply one real hunger penalty");

            void Walk(SimulationEngine simulator, HexCoord target, string id)
            {
                var before = simulator.Snapshot();
                var traveler = before.Characters.Single(character => character.Id == player);
                long steps = HexNavigation.Duration(before, traveler, target.ToString());
                simulator.Submit(Travel(id, target.ToString(), player));
                simulator.AdvanceTo(simulator.WorldTimeSeconds!.Value + steps * DiscreteTime.SecondsPerStep(world));
                Check(simulator.Snapshot().Characters.Single(character => character.Id == player).HexPosition == target, "The ration journey failed");
            }
        }),
        ("S04 heavy inventory changes actual travel AP time and stamina while overload blocks departure", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Travel burden", 73419, role);
            var map = world.HexMap!;
            var rules = map.TravelLoadRules!;
            var player = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
            var from = HexNavigation.Position(map, player);
            var to = from.Neighbors().First(cell => map.Tiles.Any(tile => tile.Coord == cell && HexNavigation.Passable(tile)) &&
                RegionGeometry.Allows(map, from, cell) && !HexNavigation.IsUnbridgedRiverCrossing(map, from, cell));
            var request = Travel("s04-load-trip", to.ToString(), player.Id);
            var light = HexTravelKnowledge.Estimate(world, player, request.TargetId, nearbyOnly: true)!.Value;
            var heavyWorld = WorldCodec.Clone(world);
            PutWood(heavyWorld, rules.BurdenWeight);
            var heavy = HexTravelKnowledge.Estimate(heavyWorld, player, request.TargetId, nearbyOnly: true)!.Value;
            Check(DemoTravelLoad.For(heavyWorld, player) is { Overloaded: false, Burden: not null } &&
                heavy.DurationTicks == light.DurationTicks + rules.BurdenTicksPerStep &&
                heavy.ActionPoints == heavy.DurationTicks && heavy.Stamina == light.Stamina + rules.BurdenStaminaPerStep,
                "Travel estimate did not include the configured burden");
            var engine = new SimulationEngine(heavyWorld);
            engine.Submit(request);
            engine.AdvanceTo(0);
            var ongoing = engine.Snapshot();
            Check(ongoing.HexMap!.Journeys.Single().Burden == new HexTravelBurden(rules.BurdenTicksPerStep, rules.BurdenStaminaPerStep) &&
                ongoing.Time!.Charges.Any(charge => charge.ActionId == request.Id && charge.Cost == heavy.ActionPoints),
                "The accepted journey did not charge the displayed AP or keep its burden");
            var resumed = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(ongoing)));
            long due = heavy.DurationTicks * DiscreteTime.SecondsPerStep(world);
            resumed.AdvanceTo(due);
            engine.AdvanceTo(due);
            var arrived = engine.Snapshot();
            Check(WorldCodec.Digest(arrived) == WorldCodec.Digest(resumed.Snapshot()) &&
                arrived.Characters.Single(actor => actor.Id == player.Id).HexPosition == to &&
                arrived.Events.Count(item => item.ActionId == request.Id && item.Kind == "TravelBurdenStaminaSpent") == 1,
                "Heavy travel did not complete with exactly one burden cost after reload");

            var blocked = WorldCodec.Clone(world);
            PutWood(blocked, rules.MaximumWeight + 2);
            Check(DemoTravelLoad.For(blocked, player) is { Overloaded: true } && ActionValidator.Validate(blocked, request) is not null,
                "The hard limit did not prevent travel");
            blocked.HexMap!.TravelLoadRules = null;
            Check(ActionValidator.Validate(blocked, request) is null, "The new limit altered legacy movement");

            void PutWood(WorldState fixture, int weight) => fixture.Ledger.Add(new(fixture.NextSequence++, 0,
                "travel-load-fixture", "$genesis", player.Id, "wood", weight / rules.ItemWeight["wood"], "Genesis"));
        }),
        ("S04 mountain headwaters merge across a region boundary and keep their lake outlet on reload", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("River courses", 73419, role);
            var repeated = PlayableDemoScenario.Create("River courses", 73419, role);
            var map = world.HexMap!;
            var rivers = map.RiverNetwork!;
            Check(rivers.Reaches.Count > 0 && rivers.Reaches.SequenceEqual(repeated.HexMap!.RiverNetwork!.Reaches) &&
                rivers.Reaches.SequenceEqual(WorldCodec.Deserialize(WorldCodec.Serialize(world)).HexMap!.RiverNetwork!.Reaches),
                "Fresh river courses changed with the same seed or on reload");
            var legacy = WorldCodec.Clone(world);
            var legacyMap = legacy.HexMap!;
            var oldFrontier = legacyMap.Regional!.Frontier!;
            legacyMap.RiverNetwork = null;
            legacyMap.Regional.Frontier = new()
            {
                Rules = oldFrontier.Rules with { Rivers = oldFrontier.Rules.Rivers! with { MountainHeadwaters = null } },
                Published = oldFrontier.Published
            };
            var restoredLegacy = WorldCodec.Deserialize(WorldCodec.Serialize(legacy)).HexMap!;
            Check(restoredLegacy.RiverNetwork is null && Enumerable.Range(-64, 129)
                .Any(row => RegionGeometry.HasRiverEdge(restoredLegacy, new(-1, row), new(0, row - 1))),
                "Legacy river bands were replaced on reload");

            var firstPeak = new HexCoord(12, 20);
            var secondPeak = new HexCoord(11, 21);
            var lake = new HexCoord(18, 20);
            map.Tiles = map.Tiles.Select(tile => tile with
            {
                Terrain = tile.Coord == lake ? HexTerrain.Lake : HexTerrain.Plains,
                Mountain = tile.Coord == firstPeak || tile.Coord == secondPeak
            }).ToList();
            var frontier = map.Regional!.Frontier!;
            map.Regional.Frontier = new() { Rules = frontier.Rules with { NorthCoast = null } };
            HexRiverGeneration.EnableFresh(map);
            var reaches = map.RiverNetwork!.Reaches.ToDictionary(reach => reach.From, reach => reach.To);
            var tiles = map.Tiles.ToDictionary(tile => tile.Coord);
            HexRiverGeneration.Validate(map, tiles);
            Check(reaches.ContainsKey(firstPeak) && reaches.ContainsKey(secondPeak) &&
                reaches.Any(pair => RegionGeometry.At(map, pair.Key) != RegionGeometry.At(map, pair.Value)) &&
                reaches.Values.GroupBy(cell => cell).Any(group => group.Key != lake && group.Count() > 1),
                "The two sources failed to merge or cross the regional seam");
            Check(reaches.Where(pair => !reaches.ContainsKey(pair.Value)).All(pair => pair.Value == lake),
                "A source failed to reach the lake");
            Check(reaches.All(pair => RegionGeometry.HasRiverEdge(map, pair.Key, pair.Value) &&
                RegionGeometry.HasRiverEdge(map, pair.Value, pair.Key)), "A saved reach is not visible to shared navigation");

            var coastMap = repeated.HexMap!;
            var northPeak = new HexCoord(6, 1);
            coastMap.Tiles = coastMap.Tiles.Select(tile => tile with { Terrain = HexTerrain.Plains, Mountain = tile.Coord == northPeak }).ToList();
            HexRiverGeneration.EnableFresh(coastMap);
            var course = coastMap.RiverNetwork!.Reaches.ToArray();
            Check(course.Any(reach => reach.From.R == 0 && reach.To.R == -1), "The river did not descend across the northern frontier");
            var old = coastMap.Tiles.ToArray();
            int worldWidth = coastMap.Regional!.Rules.Width * coastMap.Regional.Regions.Count;
            for (int q = 0; q < worldWidth; q += coastMap.Regional.Frontier!.Rules.ChunkSize)
                RegionalFrontierGeneration.Observe(coastMap, new(q, 0));
            HexRiverGeneration.Validate(coastMap, coastMap.Tiles.ToDictionary(tile => tile.Coord));
            Check(coastMap.Tiles.Take(old.Length).SequenceEqual(old) && coastMap.RiverNetwork.Reaches.SequenceEqual(course) &&
                course.Any(reach => coastMap.Tiles.Any(tile => tile.Coord == reach.To && tile.Terrain == HexTerrain.Ocean)),
                "Publishing the coastal chunk changed old land or failed to reveal the sea outlet");

            var next = reaches[firstPeak];
            var previous = next.Neighbors().First(cell => cell != firstPeak && map.Tiles.Any(tile => tile.Coord == cell));
            tiles[previous] = tiles[previous] with { Mountain = true };
            map.RiverNetwork = new([new(firstPeak, next), new(next, firstPeak), new(previous, next)]);
            try { HexRiverGeneration.Validate(map, tiles); }
            catch (InvalidDataException) { return; }
            throw new Exception("A rooted river cycle survived validation");
        }),
        ("S05 worn settlement production stops until actual supplies and resident labor repair it", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Building maintenance", 73419, role);
            var settlement = world.Settlements.First(item => item.Buildings.Any(building => building.Kind == SettlementBuildingKind.Farm));
            var farm = settlement.Buildings.Single(item => item.Kind == SettlementBuildingKind.Farm);
            int workingAge = world.SettlementDailyEconomy!.Ages!.WorkingAge;
            settlement.ResidentsByAge = new() { [workingAge] = 1 };
            settlement.Population = settlement.WorkingPopulation = 1;
            for (int index = 0; index < settlement.Buildings.Count; index++)
            {
                var building = settlement.Buildings[index];
                settlement.Buildings[index] = building with { EmployeeCount = building.Id == farm.Id ? 1 : 0 };
            }
            var rules = world.SettlementDailyEconomy!.Maintenance! with { IntervalDays = 1, Wear = 65, Repair = 80 };
            world.SettlementDailyEconomy = world.SettlementDailyEconomy with { Maintenance = rules };
            long wood = Inventory.Balance(world, settlement.OrganizationId, "wood");
            if (wood > 0)
                world.Ledger.Add(new(world.NextSequence++, 0, "s05-no-repair-supplies", settlement.OrganizationId, "consumed", "wood", wood, "FixtureTransfer"));
            const string carrier = "s05-fixture-carrier";
            world.Organizations.Add(new(carrier, "Maintenance supplier"));
            world.Ledger.Add(new(world.NextSequence++, 0, "s05-carrier-materials", "$genesis", carrier, "wood", 1000, "Genesis"));
            world.Ledger.Add(new(world.NextSequence++, 0, "s05-carrier-capital", "$genesis", carrier, "spirit-stone", 100, "Genesis"));
            long day = world.Time!.Rules.TicksPerDay * DiscreteTime.SecondsPerStep(world);
            var engine = new SimulationEngine(world);
            engine.AdvanceTo(day);
            var worn = engine.Snapshot();
            var tail = worn.Settlements.Single(item => item.Id == settlement.Id);
            Check(tail.Buildings.Single(item => item.Id == farm.Id).Condition == 35 &&
                tail.Maintenance?.Single() is { Worn: true, Repaired: false }, "Repair incurred no resource constraint");
            worn.Ledger.Add(new(worn.NextSequence++, worn.Clock.Tick, "s05-repair-delivery", carrier, tail.OrganizationId, "wood", 1000, "FixtureTransfer"));
            worn.Ledger.Add(new(worn.NextSequence++, worn.Clock.Tick, "s05-funded-wages", carrier, tail.OrganizationId, "spirit-stone", 100, "FixtureTransfer"));
            engine = new SimulationEngine(worn);
            engine.AdvanceTo(2 * day);
            var repaired = engine.Snapshot();
            var restored = repaired.Settlements.Single(item => item.Id == settlement.Id);
            Check(restored.Buildings.Single(item => item.Id == farm.Id).Condition == 100 &&
                restored.Maintenance?.Last() is { Worn: false, Repaired: true, WorkerShift: 1 } &&
                !repaired.SettlementDays.Any(item => item.SettlementId == settlement.Id && item.BuildingId == farm.Id &&
                    item.Tick == 2L * world.Time.Rules.TicksPerDay), "A stopped farm ran before the next funded repair");
            var payment = repaired.Ledger.Where(item => item.Tick == 2L * world.Time.Rules.TicksPerDay &&
                item.From == settlement.OrganizationId && item.Reason.StartsWith("BuildingMaintenance", StringComparison.Ordinal)).ToArray();
            Check(payment.Length == 2 && payment.Any(item => item.ResourceId == "wood" && item.Quantity == rules.Wood && item.To == "consumed") &&
                payment.Any(item => item.ResourceId == "spirit-stone" && item.Quantity == rules.Wage && item.To == settlement.ResidentsAccountId),
                "The repair did not debit actual wood and pay the resident labor");
            engine = new SimulationEngine(WorldCodec.Clone(repaired));
            engine.AdvanceTo(3 * day);
            Check(engine.Snapshot().SettlementDays.Any(item => item.SettlementId == settlement.Id && item.BuildingId == farm.Id &&
                item.Tick == 3L * world.Time.Rules.TicksPerDay), "A repaired farm did not resume normal production after reload");
        }),
        ("S04 paid farm production uses its freshwater level and persists the actual harvest", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("農田淡水", 73419, role);
            var waterRules = world.SettlementDailyEconomy!.FarmWater!;
            Check(waterRules.Yield(100, FreshWaterLevel.Scarce) == 75 &&
                waterRules.Yield(100, FreshWaterLevel.Ordinary) == 100 &&
                waterRules.Yield(100, FreshWaterLevel.Abundant) == 125, "The configured productivity tiers diverged");
            var prior = WorldCodec.Clone(world);
            prior.SettlementDailyEconomy = prior.SettlementDailyEconomy! with { FarmWater = null };
            var normal = new SimulationEngine(world);
            var legacy = new SimulationEngine(prior);
            long day = world.Time!.Rules.TicksPerDay * DiscreteTime.SecondsPerStep(world);
            normal.AdvanceTo(day);
            legacy.AdvanceTo(day);
            var harvest = normal.Snapshot();
            var priorHarvest = legacy.Snapshot();
            var rows = harvest.SettlementDays.Where(row => row.Output == "food").ToArray();
            Check(rows.Length > 0 && rows.Any(row => row.FarmWater != FreshWaterLevel.Ordinary),
                "The fixture needs actual farm work outside the neutral tier");
            foreach(var record in rows)
            {
                var farm = harvest.Settlements.Single(town => town.Id == record.SettlementId)
                    .Buildings.Single(building => building.Id == record.BuildingId);
                var level = FreshWater.At(harvest.HexMap!, farm.Position);
                var before = priorHarvest.SettlementDays.Single(row => row.Id == record.Id);
                Check(record.FarmWater == level && before.FarmWater is null &&
                    record.WorkerHours == before.WorkerHours && record.Wages == before.Wages &&
                    record.Quantity == waterRules.Yield(before.Quantity, level) &&
                    harvest.Ledger.Where(entry => entry.ActionId == record.Id && entry.Reason == "SettlementProduced")
                        .Sum(entry => entry.Quantity) == record.Quantity,
                    "Actual paid production altered wages or diverged from the saved freshwater rate");
            }
            string file = Path.Combine(Path.GetTempPath(), "s04-farm-water-" + Guid.NewGuid() + ".sqlite");
            try
            {
                var store = WorldStores.ForPath(file);
                store.Save(file, harvest);
                Check(WorldCodec.Digest(store.Load(file)) == WorldCodec.Digest(harvest),
                    "The freshwater production evidence was lost on reload");
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }),
        ("S07 small-game hunting at the current hex depletes abundance, recovers and settles once after reload", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("Small game", 73419, role);
            var map = world.HexMap!;
            int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var actor = world.Characters[index];
            var region = map.Regional!.Regions.Single(item => item.Id == actor.RegionId);
            var tile = map.Tiles.First(item => item.Forest && item.Terrain == HexTerrain.Plains && HexNavigation.Passable(item) && item.Settlement is null &&
                item.PlaceId is null && RegionGeometry.At(map, item.Coord) == region);
            var cultivation = actor.MortalCultivation!;
            var attributes = new Dictionary<MortalAttribute, int>(cultivation.BaseAttributes) { [MortalAttribute.Sensitivity] = 30 };
            actor = actor with { HexPosition = tile.Coord, DemoLocationId = tile.Coord.ToString(),
                MortalCultivation = cultivation with { BaseAttributes = attributes } };
            world.Characters[index] = actor;
            int before = DemoWildHuntingActions.Abundance(world, actor.Id, tile.Coord)!.Value;
            var huntRules = map.DemoWildHunting!.Rules;
            var perception = world.DemoAttributes!.Attributes.Single(item => item.Id == DemoAttribute.Senses);
            decimal effective = DemoAttributeCalculator.Value(world, actor, perception).EffectiveValue;
            int chance = huntRules.Senses!.Chance(before, effective);
            Check(chance > before, "The test needs an observable senses advantage");
            var fixtureSeeds = new SeededRandom(73419);
            world.RandomState = Enumerable.Range(0, 1000)
                .Select(_ => ((ulong)fixtureSeeds.NextUInt32() << 32) | fixtureSeeds.NextUInt32()).First(seed =>
            {
                int roll = (int)((ulong)new SeededRandom(seed).NextUInt32() * 100 >> 32);
                return roll >= before && roll < chance;
            });
            var expectedDraw = new SeededRandom(world.RandomState);
            _ = expectedDraw.NextUInt32();
            string actionId = Enumerable.Range(0, 1000).Select(number => $"s07-small-game:{number}")
                .First(id => DemoWildHuntingActions.RareHide(world, tile, huntRules, id, 1, caught: true).Bonus > 0);
            var hunt = new ActionIntent(actionId, actor.Id, tile.Coord.ToString(), "food", 1, 0,
                DecisionSource.Player, ActionKind.HuntSmallGame);
            var remote = region.Town;
            Check(DemoWildHuntingActions.Abundance(world, actor.Id, remote) is null &&
                ActionValidator.Validate(world, hunt with { TargetId = remote.ToString() }) is not null,
                "Remote hunting disclosed information or passed validation");
            var existing = WorldCodec.Clone(world);
            existing.HexMap!.DemoWildHunting = null;
            Check(ActionValidator.Validate(existing, hunt) is not null, "A legacy snapshot unexpectedly enabled hunting");
            existing.HexMap.DemoWildHunting = new() { Rules = huntRules with { Senses = null } };
            var oldEngine = new SimulationEngine(existing);
            oldEngine.Submit(hunt);
            oldEngine.AdvanceTo(DiscreteTime.SecondsPerStep(existing));
            Check(oldEngine.Snapshot().HexMap!.DemoWildHunting!.Hunts.Single() is { Caught: false, Attempt: null },
                "A legacy hunting snapshot changed its unmodified abundance chance");

            var engine = new SimulationEngine(world);
            engine.Submit(hunt);
            engine.AdvanceTo(0);
            string file = Path.Combine(Path.GetTempPath(), "s07-small-game-" + Guid.NewGuid() + ".sqlite");
            try
            {
                var store = WorldStores.ForPath(file);
                store.Save(file, engine.Snapshot());
                var resumed = new SimulationEngine(store.Load(file));
                long finish = DiscreteTime.SecondsPerStep(world);
                engine.AdvanceTo(finish);
                resumed.AdvanceTo(finish);
                var result = resumed.Snapshot();
                var receipt = result.HexMap!.DemoWildHunting!.Hunts.Single();
                int reduced = DemoWildHuntingActions.Abundance(result, actor.Id, tile.Coord)!.Value;
                Check(receipt.Attempt == new DemoWildHuntAttempt(effective, chance, world.RandomState, expectedDraw.State),
                    "The held senses and exact seeded roll inputs did not survive reload");
                var fabricated = WorldCodec.Clone(result);
                fabricated.HexMap!.DemoWildHunting!.Hunts[0] = receipt with
                {
                    Attempt = receipt.Attempt! with { RandomAfter = expectedDraw.State ^ 1 }
                };
                Reject(fabricated);
                Check(WorldCodec.Digest(result) == WorldCodec.Digest(engine.Snapshot()) && receipt.Caught &&
                    result.Ledger.Count(entry => entry.ActionId == hunt.Id && entry.ResourceId == "food" && entry.To == actor.Id) == 1 &&
                    result.Time!.Charges.Any(charge => charge.ActionId == hunt.Id && charge.Cost == 1) &&
                    result.Characters.Single(item => item.Id == actor.Id).Stamina!.Current < actor.Stamina!.Current && reduced < before,
                    "Hunt failed to settle with the same draw, costs, reward and depletion after reload");
                Check(receipt.RareHideRoll is { } rareRoll && rareRoll < huntRules.RareForestHide!.ChancePercent &&
                    receipt.HideQuantity == huntRules.HideYield + huntRules.RareForestHide.ExtraHide &&
                    result.Ledger.Count(entry => entry.ActionId == hunt.Id && entry.ResourceId == "beast-hide" &&
                        entry.To == actor.Id && entry.Quantity == receipt.HideQuantity) == 1 &&
                    result.Events.Count(entry => entry.ActionId == hunt.Id && entry.Kind == "WildHuntRareHide") == 1 &&
                    result.RandomState == expectedDraw.State,
                    "The rare forest reward changed the normal draw or was issued more than once");
                resumed.Submit(hunt);
                resumed.AdvanceTo(finish + DiscreteTime.SecondsPerStep(world));
                Check(resumed.Snapshot().HexMap!.DemoWildHunting!.Hunts.Count == 1, "A replay duplicated the hunt");
                resumed.AdvanceTo(3L * world.Time!.Rules.TicksPerDay * DiscreteTime.SecondsPerStep(world));
                Check(DemoWildHuntingActions.Abundance(resumed.Snapshot(), actor.Id, tile.Coord) == before,
                    "Abundance did not restore through the normal calendar");
                result.HexMap.DemoWildHunting.Hunts.Clear();
                try { _ = new SimulationEngine(result); }
                catch (InvalidDataException) { return; }
                throw new Exception("An unbacked hunt reward survived loading");
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }),
        ("S04 static freshwater takes the strongest nearby source and water tiles block travel", () =>
        {
            var lake = new HexTile(new(0, 0), HexTerrain.Lake);
            var ocean = new HexTile(new(3, 0), HexTerrain.Ocean);
            var map = new HexMapState
            {
                Tiles = [lake, new(new(1, 0)), new(new(2, 0)), ocean, new(new(4, 0)), new(new(5, 0))]
            };
            Check(FreshWater.At(map, new(1, 0)) == FreshWaterLevel.Abundant &&
                FreshWater.At(map, new(2, 0)) == FreshWaterLevel.Ordinary &&
                FreshWater.At(map, new(4, 0)) == FreshWaterLevel.Ordinary &&
                FreshWater.At(map, new(5, 0)) == FreshWaterLevel.Scarce &&
                FreshWater.At(map, ocean.Coord) == FreshWaterLevel.Scarce,
                "Freshwater ranges did not match lake and coastal geography");
            Check(!HexNavigation.Passable(lake) && !HexNavigation.Passable(ocean) &&
                HexNavigation.Path(map, new(2, 0), new(4, 0)) is null,
                "Lake or ocean permitted walking");
        }),
        ("S04 saved bridges remove only the river cost in both directions", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).First();
            var world = PlayableDemoScenario.Create("河岸橋梁", 73419, role);
            var map = world.HexMap!;
            var tiles = map.Tiles.Where(HexNavigation.Passable).ToDictionary(tile => tile.Coord);
            var endpoints = tiles.Values.SelectMany(from => from.Coord.Neighbors()
                .Where(to => tiles.ContainsKey(to) && RegionGeometry.HasRiverEdge(map, from.Coord, to) &&
                    RegionGeometry.Allows(map, from.Coord, to))
                .Select(to => (From: from, To: tiles[to]))).First();
            var (a, b) = endpoints;
            int fee = map.Regional!.Frontier!.Rules.Rivers!.CrossingTicks;
            Check(HexNavigation.StepCost(map, a.Coord, b) - HexNavigation.Cost(map, b) == fee &&
                FreshWater.At(map, a.Coord) == FreshWaterLevel.Abundant, "Expected a river crossing and river freshwater");
            map.Bridges = [new(a.Coord, b.Coord)];
            string folder = Path.Combine(Path.GetTempPath(), "s04-bridge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var store = new SqliteWorldStore();
            string path = Path.Combine(folder, "bridge.sqlite");
            try
            {
                store.Save(path, world);
                var loaded = store.Load(path);
                var saved = loaded.HexMap!;
                Check(HexNavigation.StepCost(saved, a.Coord, b) == HexNavigation.Cost(saved, b) &&
                    HexNavigation.StepCost(saved, b.Coord, a) == HexNavigation.Cost(saved, a) &&
                    FreshWater.At(saved, a.Coord) == FreshWaterLevel.Abundant,
                    "The bridge did not preserve both travel directions or altered freshwater");
                saved.Bridges!.Add(new(b.Coord, a.Coord));
                Reject(loaded);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
                Directory.Delete(folder);
            }
        }),
        ("D07 a resident can fill a local medicine bid while keeping one dose for self-care", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).First();
            var world = PlayableDemoScenario.Create("居民市集供藥", 73420, role);
            var region = world.HexMap!.Regional!.Regions[1];
            var physician = world.Characters.Single(actor => actor.RegionId == region.Id && actor.TestProfession == TestProfession.Physician);
            var seller = world.Characters.Single(actor => actor.RegionId == region.Id && actor.TestProfession == TestProfession.None &&
                Inventory.Balance(world, actor.Id, "herb") == 6);
            long cash = Inventory.Balance(world, seller.Id, "spirit-stone");
            if (cash > 0)
                world.Ledger.Add(new(world.NextSequence++, 0, "fixture:cash", seller.Id, region.MarketOwner, "spirit-stone", cash, "FixtureTransfer"));
            world.Ledger.Add(new(world.NextSequence++, 0, "fixture:medicine", "$genesis", seller.Id, "ointment", 1, "Genesis"));
            var purchase = MarketOrderDecisions.LocalMaterialOrder(world, physician, DecisionSource.Npc);
            Check(purchase is { Kind: ActionKind.PlaceMarketBuy, ResourceId: "ointment" }, "Physician did not request local medicine");
            var engine = new SimulationEngine(world);
            engine.Submit(purchase!);
            engine.AdvanceTo(600);
            var opened = engine.Snapshot();
            Check(opened.Time!.MarketOrders!.Orders[purchase!.Id].Phase == MarketOrderPhase.Open, "Medicine bid did not open");
            Check(MarketOrderDecisions.LocalMaterialOrder(opened, seller, DecisionSource.Npc) is null, "Resident sold the last self-care dose");
            var donor = opened.Characters.First(actor => actor.Id != seller.Id && Inventory.Balance(opened, actor.Id, "ointment") > 0);
            opened.Ledger.Add(new(opened.NextSequence++, opened.Clock.Tick, "fixture:surplus", donor.Id, seller.Id, "ointment", 1, "FixtureTransfer"));
            var offer = MarketOrderDecisions.LocalMaterialOrder(opened, seller, DecisionSource.Npc);
            Check(offer is { Kind: ActionKind.PlaceMarketSell, ResourceId: "ointment", Quantity: 1 }, "Resident did not offer the spare dose");
            engine = new SimulationEngine(opened);
            engine.Submit(offer!);
            engine.AdvanceTo(1200);
            var settled = engine.Snapshot();
            Check(settled.Time!.MarketOrders!.Fills.Any(fill => fill.BuyOrderId == purchase.Id && fill.SellOrderId == offer!.Id &&
                fill.VenueId == region.MarketOwner && fill.Quantity == 1) && Inventory.Balance(settled, seller.Id, "ointment") == 1 &&
                Inventory.Balance(settled, seller.Id, "spirit-stone") == purchase.LimitPrice,
                "Local medicine trade did not settle with the reserved dose and payment intact");
        }),
        ("S10 a market reference weights only the latest fills for the selected venue and resource", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).First();
            var world = PlayableDemoScenario.Create("Reference price window", 73419, role);
            var book = world.Time!.MarketOrders!;
            var venue = book.Settings.Rules.Venues[0].Id;
            var other = book.Settings.Rules.Venues[1].Id;
            book.Settings = book.Settings with { Rules = book.Settings.Rules with { ReferenceTradeWindow = 2 } };
            book.Fills.AddRange([
                new("old", "buy", "sell", venue, "herb", 8, 1, 1),
                new("elsewhere", "buy", "sell", other, "herb", 1, 50, 2),
                new("recent-one", "buy", "sell", venue, "herb", 2, 6, 3),
                new("other-item", "buy", "sell", venue, "ointment", 1, 100, 4),
                new("recent-two", "buy", "sell", venue, "herb", 3, 9, 5)
            ]);
            Check(MarketOrders.Reference(world, venue, "herb") == 39m / 5 &&
                MarketOrders.Reference(world, other, "herb") == 50 &&
                MarketOrders.Reference(world, venue, "ointment") == 100, "Market reference used a fill outside its venue, resource or window");
        }),
        ("S06 a cash-short pharmacist lists only spare medicine and receives the existing buyer's funds", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).First();
            var world = PlayableDemoScenario.Create("Local pharmacy offer", 73420, role);
            var region = world.HexMap!.Regional!.Regions[1];
            var seller = world.Characters.Single(actor => actor.RegionId == region.Id && actor.TestProfession == TestProfession.Pharmacist);
            var buyer = world.Characters.Single(actor => actor.RegionId == region.Id && actor.TestProfession == TestProfession.Physician);
            long cash = Inventory.Balance(world, seller.Id, "spirit-stone");
            world.Ledger.Add(new(world.NextSequence++, 0, "offer:cash", seller.Id, region.MarketOwner, "spirit-stone", cash, "FixtureTransfer"));
            long medicine = Inventory.Balance(world, seller.Id, "ointment");
            Check(medicine <= 2 && world.Time!.MarketOrders!.Orders.Count == 0, "Fixture needs an empty order book and at most two doses");
            if (medicine < 2)
                world.Ledger.Add(new(world.NextSequence++, 0, "offer:medicine", "$genesis", seller.Id, "ointment", 2 - medicine, "Genesis"));
            var settings = world.Time!.MarketOrders!.Settings;
            var savedRules = settings.Rules;
            world.Time.MarketOrders.Settings = settings with
            {
                Rules = savedRules with
                {
                    DemoMedicineOfferReserve = null, DemoMedicineOfferIntervalDays = null, DemoMedicineReprice = false,
                    DemoPharmacistSurplusListings = false
                }
            };
            Check(MarketOrderDecisions.LocalMaterialOrder(world, seller, DecisionSource.Npc) is null, "A legacy book listed medicine without a bid");
            world.Time.MarketOrders.Settings = settings with { Rules = savedRules with { DemoMedicineOfferReserve = 0 } };
            Reject(world);
            world.Time.MarketOrders.Settings = settings;

            var ask = MarketOrderDecisions.LocalMaterialOrder(world, seller, DecisionSource.Npc);
            Check(ask is { Kind: ActionKind.PlaceMarketSell, Quantity: 1, ResourceId: "ointment", LimitPrice: > 0 },
                "The pharmacist did not offer precisely one spare dose");
            var engine = new SimulationEngine(world);
            engine.Submit(ask!);
            engine.AdvanceTo(600);
            var listed = engine.Snapshot();
            Check(listed.Time!.MarketOrders!.Orders[ask!.Id].Phase == MarketOrderPhase.Open &&
                listed.Time.MarketOrders.Fills.Count == 0 &&
                Inventory.Balance(listed, MarketOrders.Account(ask.Id), "ointment") == 1 &&
                Inventory.Balance(listed, seller.Id, "ointment") == 1 &&
                MarketOrderDecisions.LocalMaterialOrder(listed, seller, DecisionSource.Npc) is null,
                "Listing transferred anything beyond the spare dose or created a sale");
            var expiredEngine = new SimulationEngine(listed);
            expiredEngine.AdvanceTo(listed.Time.MarketOrders.Orders[ask.Id].ExpiresAt);
            var expired = expiredEngine.Snapshot();
            Check(expired.Time!.MarketOrders!.Orders[ask.Id].Phase == MarketOrderPhase.Expired &&
                Inventory.Balance(expired, seller.Id, "ointment") == 2 &&
                MarketOrderDecisions.LocalMaterialOrder(expired, seller, DecisionSource.Npc) is null,
                "Expired stock did not return or the pharmacist immediately reposted");
            string path = Path.Combine(Path.GetTempPath(), $"s06-medicine-listing-{Guid.NewGuid():N}.sqlite");
            try
            {
                var store = WorldStores.ForPath(path);
                store.Save(path, expired);
                var reloaded = store.Load(path);
                Check(MarketOrderDecisions.LocalMaterialOrder(reloaded, seller, DecisionSource.Npc) is null,
                    "Reload cleared the listing interval");
                var waiting = new SimulationEngine(reloaded);
                long intervalEnd = (long)savedRules.DemoMedicineOfferIntervalDays!.Value * world.Time.Rules.TicksPerDay *
                    DiscreteTime.SecondsPerStep(world);
                waiting.AdvanceTo(intervalEnd);
                var bargaining = waiting.Snapshot();
                Check(MarketOrderDecisions.LocalMaterialOrder(bargaining, seller, DecisionSource.Npc) is
                    { Kind: ActionKind.PlaceMarketSell, Quantity: 1 } markedDown && markedDown.LimitPrice == ask.LimitPrice - 1,
                    "A pharmacist did not lower an expired listing by one unit at the first legal boundary");
                var costFloor = WorldCodec.Clone(bargaining);
                var costBook = costFloor.Time!.MarketOrders!;
                costBook.Settings.BasePrices["herb"] = ask.LimitPrice!.Value / 2;
                Check(MarketOrderDecisions.LocalMaterialOrder(costFloor, seller, DecisionSource.Npc)?.LimitPrice == ask.LimitPrice,
                    "A pharmacist offered medicine below the replacement cost of its herbs");
                var fixedPrice = WorldCodec.Clone(bargaining);
                var fixedBook = fixedPrice.Time!.MarketOrders!;
                fixedBook.Settings = fixedBook.Settings with { Rules = fixedBook.Settings.Rules with { DemoMedicineReprice = false } };
                Check(MarketOrderDecisions.LocalMaterialOrder(fixedPrice, seller, DecisionSource.Npc)?.LimitPrice == ask.LimitPrice,
                    "An existing save without adaptive pricing changed its next quote");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
            var clinicalBid = MarketOrderDecisions.LocalMaterialOrder(expired, buyer, DecisionSource.Npc);
            Check(clinicalBid is { Kind: ActionKind.PlaceMarketBuy, ResourceId: "ointment" }, "A doctor did not request already funded medicine");
            expiredEngine.Submit(clinicalBid!);
            expiredEngine.AdvanceTo(expiredEngine.WorldTimeSeconds!.Value + MarketOrders.Duration(expired));
            var urgent = expiredEngine.Snapshot();
            Check(MarketOrderDecisions.LocalMaterialOrder(urgent, seller, DecisionSource.Npc) is
                { Kind: ActionKind.PlaceMarketSell, Quantity: 1 },
                "A clinician's funded bid was ignored during the passive listing interval");
            long buyerCash = Inventory.Balance(listed, buyer.Id, "spirit-stone");
            var bid = MarketOrderDecisions.LocalMaterialOrder(listed, buyer, DecisionSource.Npc);
            Check(bid is { Kind: ActionKind.PlaceMarketBuy, ResourceId: "ointment" }, "The local buyer did not seek recorded medicine");
            engine.Submit(bid!);
            engine.AdvanceTo(1200);
            var settled = engine.Snapshot();
            var fill = settled.Time!.MarketOrders!.Fills.Single();
            Check(fill.BuyOrderId == bid!.Id && fill.SellOrderId == ask.Id && fill.Quantity == 1 &&
                Inventory.Balance(settled, seller.Id, "spirit-stone") == fill.UnitPrice &&
                Inventory.Balance(settled, buyer.Id, "spirit-stone") == buyerCash - fill.UnitPrice &&
                Inventory.Balance(settled, seller.Id, "ointment") == 1,
                "The existing money and medicine were not conserved by market settlement");
        }),
        ("S06 a solvent pharmacist offers one spare dose only when local replacement is affordable", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).First();
            var world = PlayableDemoScenario.Create("Solvent pharmacy offer", 73420, role);
            var region = world.HexMap!.Regional!.Regions[1];
            var seller = world.Characters.Single(actor => actor.RegionId == region.Id && actor.TestProfession == TestProfession.Pharmacist);
            var buyer = world.Characters.Single(actor => actor.RegionId == region.Id && actor.TestProfession == TestProfession.Physician);
            var book = world.Time!.MarketOrders!;
            Check(!book.Settings.Rules.DemoPharmacistSurplusListings,
                "A fresh Demo enabled unsustained passive medicine offers");
            var settings = book.Settings with { Rules = book.Settings.Rules with { DemoPharmacistSurplusListings = true } };
            long reserve = settings.Rules.DemoMedicineOfferReserve!.Value;
            GrantUpTo("ointment", reserve + 2);
            GrantUpTo("herb", 20);
            GrantUpTo("spirit-stone", seller.DesiredStones);
            long stock = Inventory.Balance(world, seller.Id, "ointment");
            long cash = Inventory.Balance(world, seller.Id, "spirit-stone");
            long buyerCash = Inventory.Balance(world, buyer.Id, "spirit-stone");

            book.Settings = settings with { Rules = settings.Rules with { DemoPharmacistSurplusListings = false } };
            Check(MarketOrderDecisions.LocalMaterialOrder(world, seller, DecisionSource.Npc) is null,
                "A legacy book changed a solvent pharmacist's listing policy");
            book.Settings = settings with { Rules = settings.Rules with { DemoMedicineOfferIntervalDays = null, DemoMedicineReprice = false } };
            Reject(world);
            book.Settings = settings;
            long herbPrice = settings.BasePrices["herb"];
            settings.BasePrices["herb"] = settings.BasePrices["ointment"];
            Check(MarketOrderDecisions.LocalMaterialOrder(world, seller, DecisionSource.Npc) is null,
                "A solvent pharmacist posted below local ingredient replacement cost");
            settings.BasePrices["herb"] = herbPrice;

            var ask = MarketOrderDecisions.LocalMaterialOrder(world, seller, DecisionSource.Npc);
            Check(ask is { Kind: ActionKind.PlaceMarketSell, Quantity: 1, ResourceId: "ointment" },
                "A solvent pharmacist did not list one spare dose");
            var engine = new SimulationEngine(world);
            engine.Submit(ask!);
            engine.AdvanceTo(MarketOrders.Duration(world));
            var listed = engine.Snapshot();
            Check(listed.Time!.MarketOrders!.Orders[ask!.Id].Phase == MarketOrderPhase.Open &&
                listed.Time.MarketOrders.Fills.Count == 0 && Inventory.Balance(listed, seller.Id, "spirit-stone") == cash &&
                Inventory.Balance(listed, MarketOrders.Account(ask.Id), "ointment") == 1 &&
                Inventory.Balance(listed, seller.Id, "ointment") == stock - 1 && stock - 1 >= reserve,
                "A listing created proceeds or consumed the reserve");
            var bid = MarketOrderDecisions.LocalMaterialOrder(listed, buyer, DecisionSource.Npc);
            Check(bid is { Kind: ActionKind.PlaceMarketBuy, ResourceId: "ointment" }, "The physician did not post the normal funded bid");
            engine.Submit(bid!);
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value + MarketOrders.Duration(listed));
            var settled = engine.Snapshot();
            var fill = settled.Time!.MarketOrders!.Fills.Single();
            Check(fill.BuyOrderId == bid!.Id && fill.SellOrderId == ask.Id && fill.Quantity == 1 &&
                Inventory.Balance(settled, seller.Id, "spirit-stone") == cash + fill.UnitPrice &&
                Inventory.Balance(settled, buyer.Id, "spirit-stone") == buyerCash - fill.UnitPrice,
                "The regular market did not conserve funds and the dose");
            Check(MarketOrderDecisions.LocalMaterialOrder(settled, seller, DecisionSource.Npc) is null,
                "A solvent pharmacist immediately reposted after a sale");

            void GrantUpTo(string resource, long target)
            {
                long shortage = target - Inventory.Balance(world, seller.Id, resource);
                if (shortage > 0)
                    world.Ledger.Add(new(world.NextSequence++, 0, $"solvent:{resource}", "$genesis", seller.Id, resource, shortage, "Genesis"));
            }
        }),
        ("S06 a mildly injured resident autonomously buys an affordable real dose before resting", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).First();
            var world = PlayableDemoScenario.Create("居民購藥驗收", 73420, role);
            var region = world.HexMap!.Regional!.Regions[1];
            var pharmacist = world.Characters.Single(actor => actor.RegionId == region.Id && actor.TestProfession == TestProfession.Pharmacist);
            int index = world.Characters.FindIndex(actor => actor.RegionId == region.Id && actor.TestProfession == TestProfession.None &&
                actor.LifeSkills is not null && Inventory.Balance(world, actor.Id, "herb") == 6);
            var resident = world.Characters[index] with { Health = 60 };
            world.Characters[index] = resident;
            long funds = Inventory.Balance(world, resident.Id, "spirit-stone");
            if (funds != 4)
                world.Ledger.Add(new(world.NextSequence++, 0, "patient:funds",
                    funds < 4 ? region.MarketOwner : resident.Id, funds < 4 ? resident.Id : region.MarketOwner,
                    "spirit-stone", Math.Abs(funds - 4), "FixtureTransfer"));
            long medicine = Inventory.Balance(world, resident.Id, "ointment");
            if (medicine > 0)
                world.Ledger.Add(new(world.NextSequence++, 0, "patient:used-stock", resident.Id, pharmacist.Id, "ointment", medicine, "FixtureTransfer"));
            if (Inventory.Balance(world, pharmacist.Id, "ointment") == 0)
                world.Ledger.Add(new(world.NextSequence++, 0, "patient:pharmacy-stock", "$genesis", pharmacist.Id, "ointment", 1, "Genesis"));
            Check(MarketOrderDecisions.LocalPatientPurchase(world, resident, DecisionSource.Npc) is null,
                "No visible supply was required for a purchase");
            var engine = new SimulationEngine(world);
            var offer = new ActionIntent("patient:actual-offer", pharmacist.Id, region.MarketOwner, "ointment", 1, 0,
                DecisionSource.Npc, ActionKind.PlaceMarketSell, LimitPrice: 4);
            engine.Submit(offer);
            engine.AdvanceTo(600);
            var open = engine.Snapshot();
            Check(MarketOrderDecisions.LocalPatientPurchase(open, resident, DecisionSource.Npc) is { LimitPrice: 4, Quantity: 1 } &&
                MarketOrderDecisions.LocalPatientPurchase(open, resident with { Health = 100 }, DecisionSource.Npc) is null &&
                MarketOrderDecisions.LocalPatientPurchase(open, resident with { SeverelyInjured = true }, DecisionSource.Npc) is null,
                "Ordinary self-care ignored the actual quote or tried to replace severe medical treatment");
            var memory = WorldCodec.Clone(open);
            var settings = memory.Time!.MarketOrders!.Settings;
            memory.Time.MarketOrders.Settings = settings with { Rules = settings.Rules with { DemoPatientPurchaseHealth = null } };
            Check(MarketOrderDecisions.LocalPatientPurchase(memory, resident, DecisionSource.Npc) is null,
                "A legacy market unexpectedly gained a patient purchase");
            open.Time!.EventDecisions!.Ready.Clear();
            EventDecisions.Request(open, resident.Id, DecisionTrigger.Startup);
            var scheduler = new SimulationEngine(open);
            scheduler.AdvanceTo(2400, autonomous: true);
            var treated = scheduler.Snapshot();
            var fill = treated.Time!.MarketOrders!.Fills.SingleOrDefault(item => item.SellOrderId == offer.Id);
            string actions = string.Join(", ", treated.Events.Where(item => item.Detail.Contains(resident.Id, StringComparison.Ordinal) ||
                item.ActionId.Contains(resident.Id, StringComparison.Ordinal)).TakeLast(12).Select(item => $"{item.Kind}={item.Detail}"));
            Check(fill is { UnitPrice: 4, Quantity: 1 } && treated.Time.MarketOrders.Orders[fill.BuyOrderId].OwnerId == resident.Id &&
                treated.Ledger.Count(item => item.ActionId == fill.Id && item.To == pharmacist.Id && item.ResourceId == "spirit-stone" && item.Quantity == 4) == 1 &&
                Inventory.Balance(treated, resident.Id, "spirit-stone") == 0,
                $"The actual NPC did not buy and pay from its four coins. Actions [{actions}]");
            Check(treated.Events.Any(item => item.Kind == "MedicineUsed" && item.Detail == resident.Id + ":ointment") &&
                treated.Characters[index].Health > resident.Health,
                $"The real dose did not treat the patient. Health {treated.Characters[index].Health}; actions [{actions}]");
        }),
        ("D07 a local pharmacist can afford an open ask below the reference price", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).First();
            var world = PlayableDemoScenario.Create("市集低價掛單", 73420, role);
            var region = world.HexMap!.Regional!.Regions[1];
            var buyer = world.Characters.Single(actor => actor.RegionId == region.Id && actor.TestProfession == TestProfession.Pharmacist);
            var seller = world.Characters.Single(actor => actor.RegionId == region.Id && actor.TestProfession == TestProfession.None &&
                Inventory.Balance(world, actor.Id, "herb") == 6);
            long reference = world.Time!.MarketOrders!.Settings.BasePrices["herb"];
            long cash = Inventory.Balance(world, buyer.Id, "spirit-stone");
            long herbs = Inventory.Balance(world, buyer.Id, "herb");
            Check(reference > 1 && cash >= 1, "Fixture cannot offer an ask below the reference price");
            if (cash > 1) world.Ledger.Add(new(world.NextSequence++, 0, "fixture:cash", buyer.Id, region.MarketOwner, "spirit-stone", cash - 1, "FixtureTransfer"));
            if (herbs > 0) world.Ledger.Add(new(world.NextSequence++, 0, "fixture:stock", buyer.Id, region.ResourceOwner, "herb", herbs, "FixtureTransfer"));
            Check(MarketOrderDecisions.LocalMaterialOrder(world, buyer, DecisionSource.Npc) is null, "Buyer ordered before it could afford a quote");
            var engine = new SimulationEngine(world);
            var offer = new ActionIntent("low-ask", seller.Id, region.MarketOwner, "herb", 1, 0, DecisionSource.Npc,
                ActionKind.PlaceMarketSell, LimitPrice: 1);
            engine.Submit(offer);
            engine.AdvanceTo(600);
            var opened = engine.Snapshot();
            var purchase = MarketOrderDecisions.LocalMaterialOrder(opened, buyer, DecisionSource.Npc);
            Check(purchase is { Kind: ActionKind.PlaceMarketBuy, LimitPrice: 1, Quantity: 1 },
                "Buyer ignored an affordable local ask because its cash was below the reference price");
            engine.Submit(purchase!);
            engine.AdvanceTo(1200);
            var settled = engine.Snapshot();
            Check(settled.Time!.MarketOrders!.Fills.Any(fill => fill.SellOrderId == offer.Id && fill.BuyOrderId == purchase!.Id &&
                fill.UnitPrice == 1 && fill.Quantity == 1) && Inventory.Balance(settled, buyer.Id, "herb") == 1,
                "Affordable ask failed to settle through the normal order book");
        }),
        ("D08 autonomous explorers skip an observed closed den after its finite loot is removed", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).First();
            var world = PlayableDemoScenario.Create("秘境耗盡", 73419, role);
            var map = world.HexMap!;
            var den = map.NodeHistory!.Single(node => node.Kind == HexWorldNodeKind.MonsterDen);
            int actorIndex = world.Characters.FindIndex(actor => actor.MonsterKind == MonsterKind.None &&
                actor.RegionId == "valley" && actor.Id != world.ControlledCharacterId);
            var actor = world.Characters[actorIndex];
            world.Characters[actorIndex] = actor with { HexPosition = den.Anchor, DemoLocationId = "dungeon" };
            var explore = new ActionIntent("empty-den", actor.Id, "dungeon", "combat", 1, 0,
                DecisionSource.Npc, ActionKind.ExploreDungeon);
            Check(DungeonActions.Validate(world, explore) is null, "Open den rejected exploration");
            map.NodeHistory![map.NodeHistory.IndexOf(den)] = den with { ClosedAt = 0, ClosureEvent = "fixture:closed" };
            Check(DungeonActions.Validate(world, explore) is null, "Closed den with remaining loot rejected exploration");
            long herbs = Inventory.Balance(world, den.Id, "herb");
            world.Ledger.Add(new(world.NextSequence++, 0, "fixture:foraged", den.Id, actor.Id, "herb", herbs, "DungeonForaged"));
            Check(DungeonActions.Validate(world, explore) is null, "Closed den with only a manual rejected exploration");
            var manual = world.Items.Single(item => item.Id.StartsWith("manual:", StringComparison.Ordinal) &&
                Inventory.Balance(world, den.Id, item.Id) > 0);
            world.Ledger.Add(new(world.NextSequence++, 0, "fixture:manual", den.Id, actor.Id, manual.Id, 1, "DungeonManualRecovered"));
            Check(DungeonActions.Validate(world, explore)?.Contains("exhausted") == true, "NPC explored an exhausted den");
            Check(DungeonActions.Validate(world, explore with { Source = DecisionSource.Player }) is null,
                "Player was prevented from inspecting the exhausted site");
            world.Characters[actorIndex] = actor;
            Check(DungeonActions.Validate(world, explore) is null, "Distant NPC learned the den's contents without visiting");
        }),
        ("D02 corner discovery publishes all adjacent chunks together", () =>
        {
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).First();
            var world = PlayableDemoScenario.Create("角落分區", 73419, role);
            var map = world.HexMap!;
            var corner = new HexCoord(0, 0);
            int count = map.Tiles.Count;
            RegionalFrontierGeneration.Observe(map, corner);
            var chunks = map.Regional!.Frontier!.Published;
            Check(chunks.Keys.SequenceEqual(new[] { "hex:-1:0", "hex:0:-1" }) && map.Tiles.Count == count + 512 &&
                map.Tiles[count].Coord == new HexCoord(0, -16) && map.Tiles[count + 256].Coord == new HexCoord(-16, 0),
                "Unexpected neighboring chunks: " + string.Join(", ", chunks.Keys) + $"; tiles {count}->{map.Tiles.Count}");
            var discovered = map.Tiles.ToArray();
            RegionalFrontierGeneration.Observe(map, corner);
            Check(map.Tiles.SequenceEqual(discovered), "Repeated discovery changed published terrain");
            var restored = WorldCodec.Deserialize(WorldCodec.Serialize(world));
            Check(WorldCodec.Digest(restored) == WorldCodec.Digest(world), "Corner chunks did not survive save/load");
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".sqlite");
            try
            {
                var start = new HexCoord(-15, 4);
                var second = new HexCoord(-16, 4);
                int player = restored.Characters.FindIndex(actor => actor.Id == restored.ControlledCharacterId);
                restored.Characters[player] = restored.Characters[player] with { HexPosition = start,
                    RegionId = RegionGeometry.At(restored.HexMap!, start)!.Id, DemoLocationId = RegionGeometry.LocalPlace(restored.HexMap!, start) };
                var store = WorldStores.ForPath(path);
                store.Save(path, restored);
                var reopened = store.Load(path);
                var journey = new SimulationEngine(reopened);
                var trip = Travel("second-corner", second.ToString(), reopened.ControlledCharacterId);
                long advance = HexNavigation.Duration(reopened, reopened.Characters[player], trip.TargetId) * DiscreteTime.SecondsPerStep(reopened);
                journey.Submit(trip);
                journey.AdvanceTo(advance);
                var crossed = journey.Snapshot();
                Check(crossed.Characters[player].HexPosition == second && crossed.HexMap!.Regional!.Frontier!.Published.ContainsKey("hex:-2:0") &&
                    crossed.HexMap.Tiles.Take(discovered.Length).SequenceEqual(discovered), "Further travel changed older chunks or failed to expand");
            }
            finally { if (File.Exists(path)) File.Delete(path); }

            var invalid = PlayableDemoScenario.Create("重疊分區", 73419, role).HexMap!;
            invalid.Tiles.Add(new(new HexCoord(-1, 0)));
            var original = invalid.Tiles.ToArray();
            try { RegionalFrontierGeneration.Observe(invalid, corner); }
            catch (InvalidOperationException)
            {
                Check(invalid.Tiles.SequenceEqual(original) && invalid.Regional!.Frontier!.Published.Count == 0,
                    "A failed draft exposed part of the corner");
                return;
            }
            throw new Exception("Overlapping expansion was accepted");
        }),
        ("W1 axial distance matches all six neighbors and never wraps at integer limits", () =>
        {
            var origin = new HexCoord(-2, 3);
            var expected = new[] { new HexCoord(-1, 3), new(-1, 2), new(-2, 2), new(-3, 3), new(-3, 4), new(-2, 4) };
            Check(origin.Neighbors().SequenceEqual(expected) && expected.All(cell => origin.DistanceTo(cell) == 1 &&
                cell.IsAdjacentTo(origin)), "Invalid axial neighbors or distance");
            Check(origin.DistanceTo(new(2, 5)) == 6 && origin.DistanceTo(origin) == 0, "Invalid axial distance");
            var high = new HexCoord(int.MaxValue, int.MaxValue);
            var low = new HexCoord(int.MinValue, int.MinValue);
            Check(high.DistanceTo(low) == 8_589_934_590 && !high.IsAdjacentTo(low), "Axial distance overflow");
            Check(high.Neighbors().All(high.IsAdjacentTo) && low.Neighbors().All(low.IsAdjacentTo), "Wrapped boundary neighbors");
        }),
        ("W1 chunk address uses floor division and local coordinates across zero", () =>
        {
            Check(HexChunkAddress.FromCell(new(-1, -1), 4, 3) == new HexChunkAddress(-1, -1, 3, 2), "Negative cell crossed into chunk zero");
            Check(HexChunkAddress.FromCell(new(-4, -3), 4, 3) == new HexChunkAddress(-1, -1, 0, 0), "Negative boundary is off by one");
            Check(HexChunkAddress.FromCell(new(4, 3), 4, 3) == new HexChunkAddress(1, 1, 0, 0), "Positive boundary is off by one");
            for (int q = -9; q <= 9; q++)
            for (int r = -7; r <= 7; r++)
            {
                var address = HexChunkAddress.FromCell(new(q, r), 4, 3);
                Check(address.LocalQ is >= 0 and < 4 && address.LocalR is >= 0 and < 3 &&
                    address.ChunkQ * 4 + address.LocalQ == q && address.ChunkR * 3 + address.LocalR == r, "Chunk round trip lost a cell");
            }
            Check(HexChunkAddress.FromCell(new(int.MinValue, int.MaxValue), 3, 7) ==
                new HexChunkAddress(-715827883, 306783378, 1, 1), "Chunk overflow at integer limits");
            try { HexChunkAddress.FromCell(default, 0, 3); }
            catch (ArgumentOutOfRangeException) { return; }
            throw new Exception("Zero-width chunk accepted");
        }),
        ("Hex layout layers, weighted paths and blocked destinations", () =>
        {
            var w = HexWorldScenario.Create(); var map = w.HexMap!;
            Check(map.Tiles.Count == 80 && map.Tiles.Any(t => t.Mountain) && map.Tiles.Any(t => t.Forest) && map.Tiles.Any(t => t.Terrain == HexTerrain.Desert), "Missing natural layers");
            Check(map.Tiles.Any(t => t.LocalOrganizationId == "sect") && w.Organizations.All(o => (int)o.Kind != 0), "Organization territory missing or removed country remains");
            Check(new HexCoord(0, 0).Neighbors().Distinct().Count() == 6, "Invalid adjacency");
            var from = HexNavigation.Resolve(map, "town")!.Value; var target = HexNavigation.Resolve(map, "dungeon")!.Value;
            Check(HexNavigation.Path(map, from, target)!.SequenceEqual(HexNavigation.Path(map, from, target)!), "Unstable path");
            Check(HexNavigation.Path(map, from, new(5, 1)) is null && HexNavigation.Path(map, from, new(1, 1)) is null, "Water or mountains traversed");
            var player = w.Characters.Single(actor => actor.Id == w.ControlledCharacterId);
            var here = HexNavigation.Position(map, player);
            foreach (var blocked in new[] { new HexCoord(5, 1), new HexCoord(1, 1) })
            {
                Check(HexNavigation.Duration(map, blocked, blocked) == long.MaxValue, "Impassable origin received a zero-distance estimate");
                Check(HexNavigation.Duration(map, here, blocked) == long.MaxValue, "Blocked destination received a travel estimate");
                Check(HexTravel.Validate(w, Travel("unreachable", blocked.ToString())) is not null, "Blocked trip passed dispatch validation");
            }
            Check(HexNavigation.Duration(map, here, here) == 0 && HexTravel.Validate(w, Travel("already-here", here.ToString())) is not null,
                "Zero-distance trip passed dispatch validation");
            var shortMap = new HexMapState { Movement = new(1, 8, 9), Tiles = [new(new(0,0)), new(new(1,0), Forest: true), new(new(2,0)), new(new(0,1)), new(new(1,1))] };
            var weightedPath = HexNavigation.Path(shortMap, new(0,0), new(2,0), out long weightedCost);
            Check(weightedPath is { Count: 3 } && !weightedPath.Contains(new(1,0)) && weightedCost == 3 &&
                HexNavigation.Duration(shortMap, new(0,0), new(2,0)) == weightedCost,
                "Weighted movement estimate did not match the cheaper detour");
        }),
        ("D03 civilian routing detours around occupied cells and declines isolated jobs", () =>
        {
            var map = new HexMapState { Movement = new(1,1,1), Tiles = [
                new(new(0,0)),new(new(1,0)),new(new(2,0)),new(new(0,1)),new(new(1,1))] };
            var occupied = new HashSet<HexCoord> {new(1,0)};
            var estimator = new HexNavigation.DurationEstimator(map);
            var detour = HexNavigation.Path(map,new(0,0),new(2,0),out long cost,occupied);
            Check(detour is {Count:3} && cost==3 && HexNavigation.Duration(map,new(0,0),new(2,0),occupied)==cost && !detour.Any(occupied.Contains),"No safe detour");
            Check(estimator.Estimate(new(0,0), new(2,0), occupied) == cost, "Batch estimate missed the safe detour");
            occupied.Add(new(0,1));
            Check(HexNavigation.Path(map,new(0,0),new(2,0),out _,occupied) is null && HexNavigation.Duration(map,new(0,0),new(2,0),occupied)==long.MaxValue,"Unsafe migration route accepted");
            Check(estimator.Estimate(new(0,0), new(2,0), occupied) == long.MaxValue &&
                estimator.Estimate(new HexCoord(0,0), new(2,0)) == 2, "Batch estimate reused stale avoidance");
            Check(HexNavigation.Path(map,new(0,0),new(2,0))!.Count==2,"Civilian avoidance changed regular travel");
            var world = HexWorldScenario.Create();
            var actor = world.Characters.Single(person => person.Id == world.ControlledCharacterId) with { HexPosition = null };
            var indexed = new HexNavigation.DurationEstimator(world.HexMap!);
            foreach (var target in new[] { "dungeon", HexNavigation.Resolve(world.HexMap!, "dungeon")!.Value.ToString(), "hex:999:999", "unknown" })
                Check(indexed.Estimate(actor, target) == HexNavigation.Duration(world, actor, target),
                    "Batch estimate changed legacy place resolution, coordinate validation or actor fallback");
        }),
        ("Hex travel progresses one cell, preserves busy rules and resumes exactly", () =>
        {
            var w = HexWorldScenario.Create(); var engine = new SimulationEngine(w);
            var from = w.Characters.Single(c => c.Id == "player").HexPosition;
            engine.Submit(Travel("trip", "dungeon")); Check(engine.Step().Single().Accepted, "Trip rejected");
            Check(engine.Snapshot().Characters.Single(c => c.Id == "player").HexPosition == from, "Moved at submission");
            engine.Submit(new("busy", "player", "player", "pill", 1, 0, DecisionSource.Player, ActionKind.Cultivate));
            Check(!engine.Step().Single().Accepted, "Travelling actor worked");
            var mid = engine.Snapshot(); var moved = mid.Characters.Single(c => c.Id == "player").HexPosition;
            Check(moved != from && from!.Value.Neighbors().Contains(moved!.Value), "Did not complete adjacent step");
            var resumed = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(mid)));
            for (int n = 0; n < 30; n++) { engine.Step(); resumed.Step(); }
            Check(WorldCodec.Digest(engine.Snapshot()) == WorldCodec.Digest(resumed.Snapshot()), "Continuation diverged");
            Check(engine.Snapshot().Characters.Single(c => c.Id == "player").DemoLocationId == "dungeon", "Trip failed to arrive");
        }),
        ("Hex travel shares player NPC validation and rejects impossible movement", () =>
        {
            var w = HexWorldScenario.Create(); var engine = new SimulationEngine(w);
            engine.Submit(Travel("lake", "hex:5:1")); Check(!engine.Step().Single().Accepted, "Lake accepted");
            engine.Submit(Travel("npc", "sect", "npc:01", DecisionSource.Npc)); Check(engine.Step().Single().Accepted, "NPC hex movement unavailable");
            var corrupt = engine.Snapshot(); corrupt.HexMap!.Journeys[0].Remaining.Insert(0, new(99,99)); Reject(corrupt);
            corrupt = HexWorldScenario.Create(); corrupt.HexMap!.Tiles.Add(corrupt.HexMap.Tiles[0]); Reject(corrupt);
        }),
        ("Hex construction reserves, cancels once and refunds the organization", () =>
        {
            var w = HexWorldScenario.Create(); w.TestProcurement = null; w.ProcurementQuotes.Clear();
            var engine = new SimulationEngine(w);
            long money = Inventory.Balance(w, "sect", "spirit-stone"); long cost = w.HexMap!.BuildingDefinitions[0].Cost;
            engine.Submit(Build(w, "build", new(4,3))); Check(engine.Step().Single().Accepted, "Build rejected");
            Check(Inventory.Balance(engine.Snapshot(), "sect", "spirit-stone") == money - cost, "Budget not reserved");
            var missingMap = engine.Snapshot(); missingMap.HexMap = null; Reject(missingMap);
            var cancel = new ActionIntent("cancel", "player", "build", "spirit-stone", 1, 0, DecisionSource.Player, ActionKind.CancelBuilding, OrganizationId: "sect");
            engine.Submit(cancel); Check(engine.Step().Single().Accepted, "Cancel rejected");
            Check(Inventory.Balance(engine.Snapshot(), "sect", "spirit-stone") == money, "Refund mismatch");
            engine.Submit(cancel); Check(!engine.Step().Single().Accepted, "Refund replay accepted");
            engine.Submit(cancel with { Id = "again" }); Check(!engine.Step().Single().Accepted, "Second refund accepted");
            Check(engine.Snapshot().Scheduled.Count == 0, "Orphaned construction schedule");
        }),
        ("Hex construction validates ownership, slot, leader, budget and completion", () =>
        {
            var w = HexWorldScenario.Create(); var engine = new SimulationEngine(w);
            engine.Submit(Build(w, "outside", new(2,3))); Check(!engine.Step().Single().Accepted, "Built outside territory");
            engine.Submit(Build(w, "member", new(4,3), "npc:04", DecisionSource.Npc)); Check(!engine.Step().Single().Accepted, "Ordinary member built");
            var poor = HexWorldScenario.Create(); poor.HexMap!.BuildingDefinitions[0] = poor.HexMap.BuildingDefinitions[0] with { Cost = long.MaxValue };
            var poorEngine = new SimulationEngine(poor); poorEngine.Submit(Build(poor, "poor", new(4,3))); Check(!poorEngine.Step().Single().Accepted, "Insufficient budget accepted");
            engine.Submit(Build(w, "good", new(4,3))); Check(engine.Step().Single().Accepted, "Valid build rejected");
            for (int n = 0; n < w.HexMap!.BuildingDefinitions[0].Ticks; n++) engine.Step();
            var final = engine.Snapshot(); Check(final.HexMap!.Buildings.Single(b => b.Id == "good").Status == BuildingStatus.Complete, "Never completed");
            engine.Submit(Build(w, "occupied", new(4,3))); Check(!engine.Step().Single().Accepted, "Double building accepted");
            Check(final.Ledger.Count(e => e.ActionId == "good" && e.Reason == "BuildingConsumed") == 1, "Consumption mismatch");
        }),
        ("Hex lost territory suspends construction without consuming funds and can refund", () =>
        {
            var w = HexWorldScenario.Create(); var engine = new SimulationEngine(w);
            var build = Build(w, "lost-land", new(4,3));
            var plan = new NpcPlan(build.ActorId, "Build before travelling", [ActionKind.ConstructBuilding, ActionKind.Travel], 30, build.MissionId);
            engine.Submit(build with { Plan = plan }); engine.Step();
            var changed = engine.Snapshot(); int tile = changed.HexMap!.Tiles.FindIndex(t => t.Coord == new HexCoord(4,3));
            changed.HexMap.Tiles[tile] = changed.HexMap.Tiles[tile] with { LocalOrganizationId = "gang" };
            engine = new SimulationEngine(changed);
            for (int n = 0; n < 8; n++) engine.Step();
            var paused = engine.Snapshot();
            Check(paused.HexMap!.Buildings.Single(b => b.Id == "lost-land").Status == BuildingStatus.Suspended, "Construction did not suspend");
            Check(Inventory.Balance(paused, "$escrow:lost-land", "spirit-stone") == w.HexMap!.BuildingDefinitions[0].Cost, "Suspension consumed funds");
            Check(paused.Plans.Single(candidate => candidate.ActorId == build.ActorId).Steps.SequenceEqual(plan.Steps),
                "Suspended legacy construction changed its plan");
            engine.Submit(new("refund-lost", "player", "lost-land", "spirit-stone", 1, 0, DecisionSource.Player, ActionKind.CancelBuilding, OrganizationId: "sect"));
            Check(engine.Step().Single().Accepted, "Suspended building could not be cancelled");
            Check(engine.Snapshot().Plans.All(candidate => candidate.ActorId != build.ActorId), "Cancelled legacy construction retained its plan");
            var corrupt = HexWorldScenario.Create(); corrupt.HexMap!.BuildingDefinitions[0] = corrupt.HexMap.BuildingDefinitions[0] with { Cost = 0 }; Reject(corrupt);
        }),
        ("A rejected cancellation leaves an accepted construction plan intact", () =>
        {
            var world = HexWorldScenario.Create();
            var build = Build(world, "ongoing-build", new(4, 3));
            var plan = new NpcPlan(build.ActorId, "Build before travelling", [ActionKind.ConstructBuilding, ActionKind.Travel], 30, build.MissionId);
            var engine = new SimulationEngine(world);
            engine.Submit(build with { Plan = plan });
            Check(engine.Step().Single().Accepted, "Construction fixture did not start");
            var pending = engine.Snapshot();
            var restored = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(pending)));
            var refused = new ActionIntent("cancel-missing-build", build.ActorId, "missing-build", "spirit-stone", 1, 0,
                DecisionSource.Player, ActionKind.CancelBuilding, OrganizationId: "sect",
                Plan: new(build.ActorId, "Cancel before gathering", [ActionKind.CancelBuilding, ActionKind.Gather], 30));
            engine.Submit(refused);
            restored.Submit(refused);
            Check(!engine.Step().Single().Accepted && !restored.Step().Single().Accepted, "A missing building was cancelled");

            var afterRejection = engine.Snapshot();
            Check(afterRejection.Plans.Any(active => active.ActorId == build.ActorId && active.Steps.SequenceEqual(plan.Steps)),
                "An unaccepted command discarded the in-flight construction plan");
            var task = afterRejection.Scheduled.Single(entry => entry.Intent.Id == build.Id);
            while (engine.Snapshot().Clock.Tick < task.DueTick) { engine.Step(); restored.Step(); }
            var finished = engine.Snapshot();
            Check(finished.Plans.Single(active => active.ActorId == build.ActorId).Steps.SequenceEqual([ActionKind.Travel]) &&
                WorldCodec.Digest(finished) == WorldCodec.Digest(restored.Snapshot()), "Construction did not advance its original plan after reload");
        }),
        ("Hex constructed herb facility uses existing accepted work and stock", () =>
        {
            var w = HexWorldScenario.Create(); var engine = new SimulationEngine(w);
            engine.Submit(Build(w, "garden", new(4,3))); engine.Step(); for (int n = 0; n < 8; n++) engine.Step();
            engine.Submit(Travel("to-sect", "sect")); engine.Step(); for (int n = 0; n < 20; n++) engine.Step();
            engine.Submit(new("accept", "player", "sect", "herb", 1, 0, DecisionSource.Player, ActionKind.AcceptSectWork)); Check(engine.Step().Single().Accepted, "Work acceptance failed");
            var isolated = engine.Snapshot();
            var terrain = isolated.HexMap!;
            var grove = HexNavigation.Resolve(terrain, "grove")!.Value;
            for (int i = 0; i < terrain.Tiles.Count; i++)
                if (terrain.Tiles[i].Coord.IsAdjacentTo(grove))
                    terrain.Tiles[i] = terrain.Tiles[i] with { Mountain = true };
            isolated.PlayerAutoSchedule = true;
            AutonomousDecisions.Queue(isolated, new GatherAtGarden(), requestedActors: [isolated.ControlledCharacterId]);
            var fallback = isolated.Pending.Single(p => p.Intent.ActorId == isolated.ControlledCharacterId).Intent;
            Check(fallback.Kind == ActionKind.Transfer && fallback.DecisionDetail!.Contains("SectGather=") &&
                !fallback.DecisionDetail.Contains("Travel="), "Unreachable grove was presented as a travel candidate: " + fallback.DecisionDetail);
            engine.Submit(Travel("to-garden", "hex:4:3")); engine.Step(); for (int n = 0; n < 10; n++) engine.Step();
            var auto = engine.Snapshot();
            auto.PlayerAutoSchedule = true;
            AutonomousDecisions.Queue(auto, new GatherAtGarden(), requestedActors: [auto.ControlledCharacterId]);
            Check(auto.Pending.Any(p => p.Intent.ActorId == auto.ControlledCharacterId && p.Intent.Kind == ActionKind.SectGather),
                "Autonomous actor left the completed local herb facility for the original grove");
            engine.Submit(new("gather", "player", "grove", "herb", 1, 0, DecisionSource.Player, ActionKind.SectGather)); Check(engine.Step().Single().Accepted, "New building did not enable existing service");
            for (int n = 0; n < 5; n++) engine.Step();
            Check(engine.Snapshot().SectWorkReceipts.Any(r => r.Id == "gather" && r.Success), "No real work output");
        }),
        ("Hex saves preserve travel and construction while schema two remains demo", () =>
        {
            var engine = new SimulationEngine(HexWorldScenario.Create());
            engine.Submit(Build(engine.Snapshot(), "construction", new(4,3))); engine.Step();
            engine.Submit(Travel("npc-trip", "sect", "npc:01", DecisionSource.Npc)); engine.Step();
            string path = Path.Combine(Path.GetTempPath(), "hex-test-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var store = new JsonWorldStore(); store.Save(path, engine.Snapshot());
                var resumed = new SimulationEngine(store.Load(path));
                for (int n = 0; n < 20; n++) { engine.Step(); resumed.Step(); }
                Check(WorldCodec.Digest(engine.Snapshot()) == WorldCodec.Digest(resumed.Snapshot()), "Physical save diverged");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
            var demo = PlayerDemoScenario.Create("legacy"); var node = JsonNode.Parse(WorldCodec.Serialize(demo))!.AsObject(); node["SchemaVersion"] = 2; node.Remove("HexMap");
            try
            {
                File.WriteAllText(path, node.ToJsonString()); string source = File.ReadAllText(path);
                var loaded = new JsonWorldStore().Load(path); Check(loaded.HexMap is null && loaded.SchemaVersion == 3 && File.ReadAllText(path) == source, "Legacy migration changed world or source");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }),
        ("Hex autonomous economy advances and new game rebuilds the same scenario", () =>
        {
            var w = HexWorldScenario.Create(); var engine = new SimulationEngine(w);
            for (int n = 0; n < 160; n++) engine.Step(true);
            var final = engine.Snapshot();
            Check(final.Events.Any(e => e.Kind == "HexArrived" && !e.Detail.StartsWith("player:", StringComparison.Ordinal)), "NPCs never travelled");
            Check(final.SectWorkReceipts.Any(r => r.Success), "Economic work never succeeded");
            var reset = NewGameFactory.CreateLike(final, "重開"); Check(reset.HexMap is not null && reset.Clock.Tick == 0 && reset.HexMap.Journeys.Count == 0, "New hex save lost scenario");
        })
    };
}
