using Cultivation.AI;
using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

internal static class SocialTests
{
    private static void Check(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
    private static ActionIntent Act(string id, string actor, string target, ActionKind kind, string? offer = null) => new(id, actor, target, "social", 1, 0, actor == "player" ? DecisionSource.Player : DecisionSource.Npc, kind, SocialOfferId: offer);
    private static void Steps(SimulationEngine e, int n) { for (int i = 0; i < n; i++) e.Step(); }
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("QT-G01 directional relationships decay from their last interaction and preserve mentorship and history", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("疏遠與師承驗收", 73419, role, config);
            var rates = world.SocialRules!.RelationshipDetails!.Decay!;
            string first = world.ControlledCharacterId;
            int otherIndex = world.Characters.FindIndex(actor => actor.Id != first && !actor.Hostile);
            string other = world.Characters[otherIndex].Id;
            var recorded = new RelationshipState(first, other, -5, 6, 7, Cooperating: true)
            {
                Familiarity = 5, Awe = 2, LastInteraction = new("first-cooperation", 0, RelationshipInteractionKind.Cooperation)
            };
            world.Relationships.Add(recorded);
            world.Clock = world.Clock with { Tick = rates.DaysPerInterval * world.Time!.Rules.TicksPerDay };
            var saved = WorldCodec.Clone(world);
            string digest = WorldCodec.Digest(saved);
            var value = SocialActions.Relation(saved, first, other);
            Check(value == recorded with { Affinity = -4, Trust = 5, Grudge = 6, Familiarity = 3, Awe = 1 } &&
                WorldCodec.Digest(saved) == digest && SocialActions.Relation(saved, other, first) == new RelationshipState(other, first),
                "The derived scores overwrote history, lost the cooperation label or created a reverse relationship");
            saved.Characters[otherIndex] = saved.Characters[otherIndex] with { MentorId = first };
            Check(SocialActions.Relation(saved, first, other) == recorded, "Active mentorship did not delay decay");
            saved.Characters[otherIndex] = saved.Characters[otherIndex] with { MentorId = null };
            SocialActions.Adjust(saved, first, other, 1, 2, 0, actionId: "new-contact", kind: RelationshipInteractionKind.Assistance);
            SocialActions.Adjust(saved, first, other, 1, 2, 0, actionId: "new-contact", kind: RelationshipInteractionKind.Assistance);
            var refreshed = saved.Relationships.Single(item => item.FromId == first && item.ToId == other);
            Check(refreshed.Affinity == -3 && refreshed.Trust == 7 && refreshed.Familiarity == 4 &&
                refreshed.LastInteraction?.Tick == saved.Clock.Tick && SocialActions.Relation(saved, first, other) == refreshed,
                "A new interaction used stale scores, applied twice, or left the old decay clock");
            world.SocialRules = world.SocialRules with { RelationshipDetails = world.SocialRules.RelationshipDetails with { Decay = null } };
            Check(SocialActions.Relation(world, first, other) == recorded, "An older world adopted unconfigured decay");
        }),
        ("QT-G04 local authorized leaders sign a lasting non-aggression agreement which expires at its world deadline", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "sect-leader");
            var world = PlayableDemoScenario.Create("互不侵犯驗收", 73419, role, config);
            var player = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
            const string neighboringOrganization = "neighboring-pact-test";
            int index = world.Characters.FindIndex(actor => actor.Id != player.Id && !actor.Hostile && actor.OrganizationId is null &&
                actor.MonsterKind == MonsterKind.None);
            var neighbor = world.Characters[index] with { OrganizationId = neighboringOrganization, Position = OrganizationPosition.Leader,
                RegionId = player.RegionId, DemoLocationId = player.DemoLocationId, HexPosition = player.HexPosition };
            world.Characters[index] = neighbor;
            world.Organizations.Add(new(neighboringOrganization, "鄰方組織", neighbor.Id, RegionId: player.RegionId));
            var offer = Act("pact-proposal", player.Id, neighbor.Id, ActionKind.InviteNonAggression);
            Check(NonAggressionPacts.ValidateSigners(world, player with { HexPosition = null }, neighbor with { HexPosition = null }) is not null,
                "Missing positions counted as a face-to-face meeting.");
            var engine = new SimulationEngine(world);
            engine.Submit(offer);
            long step = DiscreteTime.SecondsPerStep(world);
            engine.AdvanceTo(step);
            var pending = engine.Snapshot();
            Check(pending.SocialOffers.Single(item => item.Id == offer.Id) is { Status: SocialOfferStatus.Pending, NonAggression.SignedAt: null } &&
                !NonAggressionPacts.Active(pending, player.OrganizationId, neighbor.OrganizationId), "An invitation immediately became a binding pact");

            var response = Act("pact-acceptance", neighbor.Id, player.Id, ActionKind.AcceptSocialOffer, offer.Id);
            var traveling = WorldCodec.Clone(pending);
            traveling.HexMap!.Journeys.Add(new(player.Id, "pact-proposer-traveling", "sect", []));
            Check(ActionValidator.Validate(traveling, response)?.Contains("同地", StringComparison.Ordinal) == true,
                "A moving leader could sign when crossing a matching waypoint.");
            var declining = new SimulationEngine(pending);
            declining.Submit(response with { Id = "pact-declined", Kind = ActionKind.DeclineSocialOffer });
            declining.AdvanceTo(2 * step);
            Check(declining.Snapshot().SocialOffers.Single(item => item.Id == offer.Id).Status == SocialOfferStatus.Declined &&
                !NonAggressionPacts.Active(declining.Snapshot(), player.OrganizationId, neighbor.OrganizationId),
                "A declined proposal restricted combat");
            var unauthorized = WorldCodec.Clone(pending);
            unauthorized.Characters[index] = neighbor with { Position = OrganizationPosition.Member };
            Check(ActionValidator.Validate(unauthorized, response)?.Contains("現任首領", StringComparison.Ordinal) == true,
                "A representative with stale authority could sign for their organization");
            engine.Submit(response);
            engine.AdvanceTo(2 * step);
            var signed = WorldCodec.Deserialize(WorldCodec.Serialize(engine.Snapshot()));
            var terms = signed.SocialOffers.Single(item => item.Id == offer.Id).NonAggression!;
            Check(terms.AcceptanceId == response.Id && terms.EndsAt - terms.SignedAt == NonAggressionPacts.Duration(signed) &&
                NonAggressionPacts.Active(signed, neighbor.OrganizationId, player.OrganizationId), "Both signatures were not recorded across readback");
            var overlapping = WorldCodec.Clone(signed);
            const string duplicate = "pact-overlapping-proposal", duplicateSignature = "pact-overlapping-signature";
            var proposal = overlapping.SocialOffers.Single(item => item.Id == offer.Id);
            overlapping.SocialOffers.Add(proposal with
            {
                Id = duplicate, FromId = neighbor.Id, ToId = player.Id,
                NonAggression = terms with { ProposerOrganizationId = terms.RecipientOrganizationId,
                    RecipientOrganizationId = terms.ProposerOrganizationId, AcceptanceId = duplicateSignature }
            });
            var signature = overlapping.Events.Single(item => item.ActionId == response.Id && item.Kind == "NonAggressionSigned");
            overlapping.Events.Add(signature with { Sequence = overlapping.NextSequence++, ActionId = duplicateSignature, Detail = duplicate });
            var processed = overlapping.ProcessedIntentIds.ToHashSet(StringComparer.Ordinal);
            processed.Add(duplicate);
            processed.Add(duplicateSignature);
            bool rejectedOverlap = false;
            try { NonAggressionPacts.ValidateHistory(overlapping, processed); }
            catch (InvalidDataException error) when (error.Message.Contains("overlap", StringComparison.Ordinal)) { rejectedOverlap = true; }
            Check(rejectedOverlap, "A reverse-direction agreement with an overlapping signed term passed historical validation.");
            var repeated = new SimulationEngine(signed);
            repeated.Submit(response);
            repeated.AdvanceTo(3 * step);
            Check(repeated.Snapshot().Events.Count(item => item.Kind == "NonAggressionSigned" && item.ActionId == response.Id) == 1,
                "A repeated acceptance granted a second agreement");
            signed.Characters[index] = signed.Characters[index] with { Hostile = true };
            var engage = new ActionIntent("pact-battle", neighbor.Id, player.Id, "combat", 1, 0, DecisionSource.Npc, ActionKind.Engage);
            Check(ActionValidator.Validate(signed, engage)?.Contains("互不侵犯", StringComparison.Ordinal) == true,
                "The actual combat command bypassed a valid agreement");
            var resumed = new SimulationEngine(signed);
            var end = terms.EndsAt!.Value;
            resumed.AdvanceTo(end);
            Check(resumed.WorldTimeSeconds == end && !NonAggressionPacts.Active(resumed.Snapshot(), player.OrganizationId, neighbor.OrganizationId) &&
                ActionValidator.Validate(resumed.Snapshot(), engage) is null, "An expired treaty blocked a normal action");
        }),
        ("QT-G04 NPC leaders independently propose and respond to local non-aggression agreements", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "sect-leader");
            var world = PlayableDemoScenario.Create("自主外交驗收", 73419, role, config);
            var player = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
            var candidates = world.Characters.Where(actor => actor.Id != player.Id && !actor.Hostile &&
                actor.OrganizationId is null && actor.MonsterKind == MonsterKind.None).Take(2).ToArray();
            for (int i = 0; i < candidates.Length; i++)
            {
                var candidate = candidates[i] with
                {
                    OrganizationId = $"pact-autonomy-{i}", Position = OrganizationPosition.Leader,
                    RegionId = player.RegionId, DemoLocationId = player.DemoLocationId, HexPosition = player.HexPosition,
                    Health = 100, AutonomousPriorities = null
                };
                world.Characters[world.Characters.FindIndex(actor => actor.Id == candidate.Id)] = candidate;
                world.Organizations.Add(new(candidate.OrganizationId!, $"外交測試方{i}", candidate.Id, RegionId: player.RegionId));
                candidates[i] = candidate;
            }
            var proposer = candidates[0];
            var recipient = candidates[1];
            world.Relationships.Add(new(proposer.Id, recipient.Id, Trust: 25));
            world.Relationships.Add(new(recipient.Id, proposer.Id, Trust: 25));
            var planner = new UtilityPlanner();
            long step = DiscreteTime.SecondsPerStep(world);
            var legacy = WorldCodec.Clone(world);
            legacy.SocialRules = legacy.SocialRules! with { AutonomousNonAggression = false };
            AutonomousDecisions.Queue(legacy, planner, requestedActors: [proposer.Id]);
            Check(!legacy.Pending.Any(item => item.Intent.Kind == ActionKind.InviteNonAggression),
                "An older rule set acquired autonomous pact proposals");
            var policyWorld = WorldCodec.Clone(world);
            var knownLeader = new RelationshipState(player.Id, proposer.Id, Trust: 25);
            policyWorld.Relationships.Add(knownLeader);
            policyWorld.PlayerAutoSchedule = true;
            Check(NonAggressionPacts.Choose(policyWorld, player, DecisionSource.Player, candidates, [],
                _ => knownLeader) is null, "A player leader agreed to negotiate before saving social strategy");
            int playerIndex = policyWorld.Characters.FindIndex(actor => actor.Id == player.Id);
            policyWorld.Characters[playerIndex] = player with
            {
                AutonomousPriorities = AutonomousPriority.Preset([AutonomousActionCategory.Social])
            };
            AutonomousDecisions.Queue(policyWorld, planner, requestedActors: [player.Id]);
            Check(policyWorld.Pending.Any(item => item.Intent is { Kind: ActionKind.InviteNonAggression, Source: DecisionSource.Player } &&
                item.Intent.ActorId == player.Id && item.Intent.TargetId == proposer.Id),
                "Saved social strategy did not use the shared, eligible pact candidate");
            AutonomousDecisions.Queue(world, planner, requestedActors: [proposer.Id]);
            var outgoing = world.Pending.Single(item => item.Intent.ActorId == proposer.Id).Intent;
            Check(outgoing.Kind == ActionKind.InviteNonAggression && outgoing.TargetId == recipient.Id,
                "The NPC did not invite the known local leader");
            var engine = new SimulationEngine(world);
            engine.AdvanceTo(step);
            var pending = engine.Snapshot();
            Check(pending.SocialOffers.Single(item => item.Id == outgoing.Id).Status == SocialOfferStatus.Pending,
                "The proposal was not executed through the actual action queue");
            var duplicate = Act("reciprocal-pact", recipient.Id, proposer.Id, ActionKind.InviteNonAggression);
            Check(ActionValidator.Validate(pending, duplicate)?.Contains("仍待回覆", StringComparison.Ordinal) == true,
                "Two leaders could open simultaneous proposals instead of replying");

            foreach (bool accepts in new[] { false, true })
            {
                var responseWorld = WorldCodec.Clone(pending);
                if (!accepts)
                {
                    responseWorld.Relationships.RemoveAll(item => item.FromId == recipient.Id && item.ToId == proposer.Id);
                    responseWorld.Relationships.Add(new(recipient.Id, proposer.Id, Trust: 25, Grudge: 30));
                }
                AutonomousDecisions.Queue(responseWorld, planner, requestedActors: [recipient.Id]);
                var response = responseWorld.Pending.Single(item => item.Intent.ActorId == recipient.Id).Intent;
                Check(response.SocialOfferId == outgoing.Id && response.Kind ==
                    (accepts ? ActionKind.AcceptSocialOffer : ActionKind.DeclineSocialOffer),
                    "The recipient did not compare its own trust and grudge");
                var resolving = new SimulationEngine(responseWorld);
                resolving.AdvanceTo(2 * step);
                var resolved = WorldCodec.Deserialize(WorldCodec.Serialize(resolving.Snapshot()));
                Check(NonAggressionPacts.Active(resolved, proposer.OrganizationId, recipient.OrganizationId) == accepts,
                    "Consent and persisted binding status disagreed");
            }
        }),
        ("QT-G01 a voluntary apprenticeship records distinct familiarity and awe once", () =>
        {
            var world = SocialScenario.Create();
            var settings = GameConfiguration.Find().Read<DemoRelationshipRules>(DemoRelationshipRules.ConfigurationPath);
            world.SocialRules = world.SocialRules! with { RelationshipDetails = settings };
            var engine = new SimulationEngine(world);
            engine.Submit(Act("demo-mentor-offer", "player", "npc:00", ActionKind.InviteApprentice));
            Check(engine.Step().Single().Accepted && engine.Snapshot().Relationships.Count == 0, "The offer created a relationship without consent");
            var accept = Act("demo-mentor-consent", "npc:00", "player", ActionKind.AcceptSocialOffer, "demo-mentor-offer");
            engine.Submit(accept);
            Check(engine.Step().Single().Accepted, "The student could not accept a qualified mentor");
            var settled = engine.Snapshot();
            var student = settled.Relationships.Single(edge => edge.FromId == "npc:00");
            var mentor = settled.Relationships.Single(edge => edge.FromId == "player");
            Check(student.Affinity == world.SocialRules.AffinityGain && student.Trust == world.SocialRules.TrustGain &&
                student.Familiarity == settings.FamiliarityPerInteraction && student.Awe == settings.RespectForMentor &&
                mentor.Awe == 0 && student.Grudge == 0 && student.LastInteraction is { Kind: RelationshipInteractionKind.Apprenticeship } interaction && interaction.ActionId == accept.Id &&
                settled.Events.Any(item => item.ActionId == accept.Id && item.Tick == interaction.Tick),
                "The interpersonal values were conflated or lost their source");
            var resumed = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(settled)));
            resumed.Submit(accept);
            Check(!resumed.Step().Single().Accepted && resumed.Snapshot().Relationships.SequenceEqual(settled.Relationships),
                "Replaying a resolved acceptance changed the sparse state");
        }),
        ("QT-G01 accepted timed human attack records the defender's own relationship once", () =>
        {
            var world = PlayerControlScenario.Create();
            world.SocialRules = world.SocialRules! with { RelationshipDetails = new(1, 2) };
            var target = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
            int attackerIndex = world.Characters.FindIndex(actor => actor.Id == "npc:00");
            var attacker = world.Characters[attackerIndex] with { Hostile = true, Health = 100, RegionId = target.RegionId,
                DemoLocationId = target.DemoLocationId, HexPosition = target.HexPosition };
            world.Characters[attackerIndex] = attacker;
            var engine = new SimulationEngine(world);
            var attack = new ActionIntent("typed-human-attack", attacker.Id, target.Id, "combat", 1, 0, DecisionSource.Npc, ActionKind.Engage);
            engine.Submit(attack);
            engine.AdvanceTo(0);
            var attacked = WorldCodec.Deserialize(WorldCodec.Serialize(engine.Snapshot()));
            var edge = attacked.Relationships.Single();
            Check(attacked.BoardBattle?.Id == attack.Id && edge.FromId == target.Id && edge.ToId == attacker.Id && edge.Grudge == 20 &&
                edge.LastInteraction is { Kind: RelationshipInteractionKind.Attack } hit && hit.ActionId == attack.Id &&
                attacked.Events.Count(item => item.ActionId == hit.ActionId && item.Tick == hit.Tick && item.Kind == "TimedBattleStarted") == 1,
                "Timed combat missed the directional relation or duplicated the attack record");
            _ = new SimulationEngine(attacked);
        }),
        ("QT-G03 a witnessed hostile human attack records local infamy once without global reputation", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            var world = PlayableDemoScenario.Create("惡名目擊驗收", 73419, role, config);
            var map = world.HexMap!;
            var local = map.Regional!.Regions[0];
            var target = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
            world.Characters[world.Characters.IndexOf(target)] = target with
            {
                HexPosition = local.Town, RegionId = local.Id, DemoLocationId = "town"
            };
            var people = world.Characters.Where(actor => actor.Id != target.Id && actor.MonsterKind == MonsterKind.None &&
                !actor.Hostile && actor.OrganizationId is null).Take(2).ToArray();
            var attacker = people[0] with { Hostile = true, Health = 100, RegionId = local.Id,
                DemoLocationId = "town", HexPosition = local.Town };
            var witness = people[1] with { RegionId = local.Id, DemoLocationId = "town", HexPosition = local.Town };
            world.Characters[world.Characters.IndexOf(people[0])] = attacker;
            world.Characters[world.Characters.IndexOf(people[1])] = witness;
            var attack = new ActionIntent("locally-witnessed-attack", attacker.Id, target.Id, "combat", 1, 0,
                DecisionSource.Npc, ActionKind.Engage);
            var engine = new SimulationEngine(world);
            engine.Submit(attack);
            engine.AdvanceTo(0);
            var result = WorldCodec.Deserialize(WorldCodec.Serialize(engine.Snapshot()));
            WorldIntegrity.Validate(result);
            var history = result.HexMap!.DemoRegionalReputation!;
            var seen = history.WitnessedAttacks!.Single(item => item.ActionId == attack.Id);
            Check(result.BoardBattle?.Id == attack.Id && seen.WitnessId != target.Id && seen.WitnessId != attacker.Id &&
                seen.Position == local.Town && DemoRegionalReputation.Score(result, attacker.Id, local.Id, RegionalReputationKind.Infamy) ==
                    history.Rules.PerWitnessedHostileAttack &&
                DemoRegionalReputation.Score(result, attacker.Id, map.Regional.Regions[1].Id, RegionalReputationKind.Infamy) == 0 &&
                result.Characters.Single(item => item.Id == attacker.Id).Reputation == attacker.Reputation,
                "A witnessed attack did not stay at the real encounter and its region.");
            var invalid = WorldCodec.Clone(result);
            invalid.HexMap!.DemoRegionalReputation!.WitnessedAttacks![0] = seen with { WitnessId = target.Id };
            try { WorldIntegrity.Validate(invalid); throw new Exception("The victim could be inserted as an independent witness."); }
            catch (InvalidDataException) { }
            history.Awards.RemoveAll(item => item.Kind == RegionalReputationKind.Infamy);
            try { WorldIntegrity.Validate(result); throw new Exception("The validated encounter could lose its infamy record."); }
            catch (InvalidDataException) { }
        }),
        ("Trusted lesson quote matches validation payment and save continuation", () =>
        {
            var w = SocialScenario.Create();
            w.Characters = w.Characters.Select(c => c.Id == "npc:00" ? c with { MentorId = "player" } : c).ToList();
            w.Relationships.AddRange(new[] { new RelationshipState("player", "npc:00", Trust: 50), new("npc:00", "player") });
            w.Ledger.RemoveAll(x => x.To == "npc:00" && x.ResourceId == "spirit-stone");
            w.Ledger.Add(new(w.NextSequence++, 0, "lesson-funds", "$genesis", "npc:00", "spirit-stone", 8, "Genesis"));
            var e = new SimulationEngine(w);
            long teacherBefore = Inventory.Balance(w, "player", "spirit-stone");
            var lesson = Act("discount-lesson", "npc:00", "player", ActionKind.StudyWithMentor);
            e.Submit(lesson); Check(e.Step().Single().Accepted, "Discounted funds rejected");
            var after = e.Snapshot();
            Check(Inventory.Balance(after, "npc:00", "spirit-stone") == 0 && Inventory.Balance(after, "player", "spirit-stone") == teacherBefore + 8, "Discount payment disagreed");
            Check(after.Characters.Single(c => c.Id == "npc:00").MethodExperience == 2, "Discount changed teaching result");
            e.Submit(lesson); e.Step();
            Check(Inventory.Balance(e.Snapshot(), "player", "spirit-stone") == teacherBefore + 8, "Duplicate lesson paid twice");
            var resumed = new SimulationEngine(WorldCodec.Deserialize(WorldCodec.Serialize(e.Snapshot())));
            e.Step(true); resumed.Step(true);
            Check(WorldCodec.Digest(e.Snapshot()) == WorldCodec.Digest(resumed.Snapshot()), "Discount continuation diverged");
        }),
        ("Lesson utility uses published quote and pricing remains bounded", () =>
        {
            var contact = new KnownContact("teacher", false, true, false, true, 0, 0, "contact:student", 0, 8);
            var o = new LocalObservation(new("student", "Student"), 0, 8, 0, 0, 0, 0, 0, 0, new(), "market:valley", 0, SocialRules: new(), Contacts: new[] { contact });
            var planner = new UtilityPlanner();
            Check(planner.Evaluate(o).Any(c => c.Intent.Kind == ActionKind.StudyWithMentor), "Discount quote ignored");
            Check(!planner.Evaluate(o with { Contacts = new[] { contact with { LessonQuote = 10 } } }).Any(c => c.Intent.Kind == ActionKind.StudyWithMentor), "Unaffordable quote accepted");
            Check(!planner.Evaluate(o with { Contacts = new[] { contact with { Source = "global" } } }).Any(c => c.Intent.Kind == ActionKind.StudyWithMentor), "Global quote used");
            Check(SocialPricing.Lesson(new(), 49) == 10 && SocialPricing.Lesson(new(), 50) == 8, "Trust threshold incorrect");
            Check(SocialPricing.Lesson(new(LessonPrice: long.MaxValue, LessonTrustDiscountPercent: 100), 100) == 1, "Extreme discount overflowed");
            var w = SocialScenario.Create(); w.SocialRules = w.SocialRules! with { LessonTrustDiscountPercent = 101 };
            bool rejected = false; try { _ = new SimulationEngine(w); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Invalid discount configuration loaded");
        }),
        ("Known relationship changes mission utility without changing reward", () =>
        {
            var actor = new CharacterState("a", "Alchemist") { AlchemyChance = 0.95, SocialWeight = 3 };
            var mission = new MissionObservation("task", "sect", "pill", 20, 120, 100, false, "board:sect:valley", 0);
            var o = new LocalObservation(actor, 0, 1000, 0, 0, 100, 1000, 50, 0, new(HerbPrice: 65, PillPrice: 110, HerbsPerPill: 1), "market:valley", 0, Missions: new[] { mission });
            var planner = new UtilityPlanner();
            double Score(double relation) => planner.Evaluate(o with { Missions = new[] { mission with { RelationshipWeight = relation } } }).First(c => c.Intent.Kind == ActionKind.AcceptMission).Score;
            Check(Score(0.5) > Score(-0.5), "Relationship did not affect mission valuation");
        }),
        ("Cooperation requires consent and aid moves real inventory", () =>
        {
            var w = SocialScenario.Create();
            w.Ledger.Add(new(w.NextSequence++, 0, "aid-seed", "$genesis", "player", "herb", 1, "Genesis"));
            var e = new SimulationEngine(w);
            e.Submit(Act("invite", "player", "npc:00", ActionKind.InviteCooperation)); e.Step();
            Check(e.Snapshot().Relationships.Count == 0, "Invitation forced cooperation");
            e.Submit(Act("spoof", "npc:00", "player", ActionKind.AcceptSocialOffer, "invite") with { Source = DecisionSource.Player });
            Check(!e.Step().Single().Accepted, "Player accepted for NPC");
            e.Submit(Act("accept", "npc:00", "player", ActionKind.AcceptSocialOffer, "invite")); e.Step();
            Check(e.Snapshot().Relationships.Count == 2 && e.Snapshot().Relationships.All(r => r.Cooperating), "Sparse mutual cooperation missing");
            Steps(e, 3); e.Submit(Act("aid", "player", "npc:00", ActionKind.AssistPartner));
            Check(e.Step().Single().Accepted, "Aid failed");
            var after = e.Snapshot();
            Check(Inventory.Balance(after, "player", "herb") == 0 && Inventory.Balance(after, "npc:00", "herb") == 1 && after.Relationships.Single(r => r.FromId == "npc:00").Trust == 10, "Aid or trust was fabricated");
        }),
        ("Recruitment requires leader authority and recipient acceptance", () =>
        {
            var e = new SimulationEngine(SocialScenario.Create());
            e.Submit(Act("forbidden", "npc:00", "npc:04", ActionKind.InviteRecruit));
            Check(!e.Step().Single().Accepted, "Nonleader recruited");
            e.Submit(Act("recruit", "player", "npc:04", ActionKind.InviteRecruit)); e.Step();
            Check(e.Snapshot().Characters.Single(c => c.Id == "npc:04").OrganizationId is null, "Recruitment forced membership");
            e.Submit(Act("join", "npc:04", "player", ActionKind.AcceptSocialOffer, "recruit"));
            Check(e.Step().Single().Accepted && e.Snapshot().Characters.Single(c => c.Id == "npc:04").Position == OrganizationPosition.Member, "Voluntary membership failed");
            e.Submit(Act("join-again", "npc:04", "player", ActionKind.AcceptSocialOffer, "recruit"));
            Check(!e.Step().Single().Accepted, "Offer accepted twice");
        }),
        ("Mentorship is consensual and lessons pay the teacher", () =>
        {
            var w = SocialScenario.Create(); var e = new SimulationEngine(w);
            e.Submit(Act("mentor-offer", "player", "npc:00", ActionKind.InviteApprentice)); e.Step();
            e.Submit(Act("become-student", "npc:00", "player", ActionKind.AcceptSocialOffer, "mentor-offer")); e.Step();
            Check(e.Snapshot().Characters.Single(c => c.Id == "npc:00").MentorId == "player", "Mentor not recorded");
            Steps(e, 5);
            long before = Inventory.Balance(e.Snapshot(), "player", "spirit-stone");
            e.Submit(Act("lesson", "npc:00", "player", ActionKind.StudyWithMentor));
            Check(e.Step().Single().Accepted, "Lesson rejected");
            var after = e.Snapshot(); var student = after.Characters.Single(c => c.Id == "npc:00");
            Check(student.MethodId == w.Advancement!.MethodId && student.MethodExperience == 2 && Inventory.Balance(after, "player", "spirit-stone") == before + w.SocialRules!.LessonPrice, "Knowledge or payment incorrect");
        }),
        ("Social offers expire and declines do not force relationships", () =>
        {
            var w = SocialScenario.Create(); w.SocialRules = w.SocialRules! with { OfferLifetimeTicks = 2 };
            var e = new SimulationEngine(w); e.Submit(Act("offer", "player", "npc:00", ActionKind.InviteCooperation)); e.Step(); Steps(e, 2);
            e.Submit(Act("late", "npc:00", "player", ActionKind.AcceptSocialOffer, "offer"));
            Check(!e.Step().Single().Accepted && e.Snapshot().SocialOffers.Single().Status == SocialOfferStatus.Expired, "Expired offer accepted");
            e = new(SocialScenario.Create()); e.Submit(Act("offer", "player", "npc:00", ActionKind.InviteCooperation)); e.Step();
            e.Submit(Act("decline", "npc:00", "player", ActionKind.DeclineSocialOffer, "offer")); e.Step();
            Check(e.Snapshot().SocialOffers.Single().Status == SocialOfferStatus.Declined && e.Snapshot().Relationships.Count == 0, "Decline forced a relationship");
        }),
        ("Social utility respects preference grudge and private offer source", () =>
        {
            var a = new CharacterState("a", "A") { SocialWeight = 3 };
            var offer = new ReceivedSocialOffer("offer", "b", SocialOfferKind.Cooperation, 30, 0, 0, "invitation:a", 0);
            var o = new LocalObservation(a, 0, 100, 0, 0, 0, 100, 0, 0, new(), "market:valley", 0, SocialRules: new(), SocialOffers: new[] { offer });
            var planner = new UtilityPlanner();
            Check(planner.Evaluate(o).First().Intent.Kind == ActionKind.AcceptSocialOffer, "Friendly actor rejected without reason");
            Check(planner.Evaluate(o with { SocialOffers = new[] { offer with { Grudge = 100 } } }).First().Intent.Kind == ActionKind.DeclineSocialOffer, "Grudge ignored");
            Check(!planner.Evaluate(o with { SocialOffers = new[] { offer with { Source = "global" } } }).Any(c => c.Intent.Kind == ActionKind.AcceptSocialOffer), "Used another actor's offer");
        }),
        ("Pending recruitment file save preserves autonomous consent", () =>
        {
            var e = new SimulationEngine(SocialScenario.Create()); e.Submit(Act("recruit", "player", "npc:04", ActionKind.InviteRecruit)); e.Step();
            string dir = Path.Combine(Path.GetTempPath(), "cultivation-social-" + Guid.NewGuid().ToString("N")); SimulationEngine restored;
            try { var path = Path.Combine(dir, "world.json"); var store = new JsonWorldStore(); store.Save(path, e.Snapshot()); restored = new(store.Load(path)); }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            for (int n = 0; n < 20; n++) { e.Step(true); restored.Step(true); }
            Check(WorldCodec.Digest(e.Snapshot()) == WorldCodec.Digest(restored.Snapshot()) && e.Snapshot().SocialOffers.Single().Status == SocialOfferStatus.Accepted, "Autonomous consent missing or divergent");
        }),
        ("Mentor cycles and duplicate sparse edges are rejected", () =>
        {
            foreach (bool cycle in new[] { true, false })
            {
                var w = SocialScenario.Create();
                if (cycle) { w.Characters[0] = w.Characters[0] with { MentorId = "npc:00" }; w.Characters[1] = w.Characters[1] with { MentorId = "player" }; }
                else w.Relationships.AddRange([new("player", "npc:00"), new("player", "npc:00")]);
                bool rejected = false; try { _ = new SimulationEngine(w); } catch (InvalidDataException) { rejected = true; }
                Check(rejected, "Invalid social save accepted");
            }
        })
    };
}
