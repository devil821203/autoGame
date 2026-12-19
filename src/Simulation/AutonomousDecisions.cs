using Cultivation.AI;
using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class AutonomousDecisions
{
    internal static bool RequiresManualPlayerCare(WorldState world, CharacterState actor) =>
        world.DemoAttributes is not null && actor.SeverelyInjured && !DemoNaturalDeath.IsDead(actor) &&
        PlayerControl.IsControlled(world, actor.Id);

    internal static void Queue(WorldState w, IActionPlanner planner, bool playerOnly = false, IReadOnlyList<string>? requestedActors = null,
        IReadOnlyDictionary<string, CharacterState>? charactersById = null, IReadOnlyDictionary<string, ActionPointBudget>? budgets = null,
        Action<long>? recordPathTicks = null)
    {
        var spatial = new WorldSpatialIndex(w, charactersById);
        IEnumerable<CharacterState> sourceActors=requestedActors is null?w.Characters:requestedActors.Select(id=>spatial.ById[id]);
        bool regionalDecisions=w.Performance is not null || w.HexMap?.Regional?.Frontier is not null;
        var actors = sourceActors.Where(c => (PlayerControl.IsControlled(w,c.Id) ? w.PlayerAutoSchedule || RequiresManualPlayerCare(w, c) : !playerOnly) && !(w.BoardBattle is { Phase: BoardBattlePhase.Active } activeBoard && activeBoard.Fighters.Any(f => f.ActorId == c.Id)) && (c.RegionId == "valley" || regionalDecisions) && c.MonsterKind == MonsterKind.None).ToArray();
        // R3 owns FIFO ordering; the legacy cursor must not reorder accepted requests.
        var ordered = requestedActors is not null
            ? actors
            : actors.Where(c => string.CompareOrdinal(c.Id, w.DecisionCursor) > 0).OrderBy(c => c.Id, StringComparer.Ordinal)
                .Concat(actors.Where(c => string.CompareOrdinal(c.Id, w.DecisionCursor) <= 0).OrderBy(c => c.Id, StringComparer.Ordinal)).ToArray();
        int evaluated = 0;
        var byId = spatial.ById;
        var controlled = byId[w.ControlledCharacterId];
        var latestNotifications = requestedActors is null ? WorldSpatialIndex.LatestNotifications(w) : null;
        var stamps = requestedActors is null ? w.AiUpdates.ToDictionary(s => s.ActorId, StringComparer.Ordinal) : null;
        var relations = w.Relationships.ToLookup(r => r.FromId, StringComparer.Ordinal);
        RelationshipState EffectiveRelationship(RelationshipState row)
        {
            var observer = byId[row.FromId];
            var current = SocialRelationshipValues.Current(w, row, observer.MentorId == row.ToId || byId[row.ToId].MentorId == row.FromId);
            return w.DemoCreeds?.EffectiveAffinity(w, current, observer.OrganizationId) ?? current;
        }
        RelationshipState? RelationshipTo(string from, string? to) =>
            relations[from].FirstOrDefault(row => row.ToId == to) is { } row ? EffectiveRelationship(row) : null;
        var invitations = w.SocialOffers.Where(o => o.Status == SocialOfferStatus.Pending).ToLookup(o => o.ToId, StringComparer.Ordinal);
        var memberCounts = w.Characters.Where(c => c.OrganizationId is not null).ToLookup(c => c.OrganizationId!);
        var membershipRewards = w.Missions.Where(m => m.MembersOnly && m.ResourceId == "pill" && m.Status == MissionStatus.Active &&
            m.Delivered < m.Required && m.DeadlineTick > w.Clock.Tick + 4).ToLookup(m => m.OrganizationId, StringComparer.Ordinal);
        var admissionNotices = w.OrganizationPolicies.Join(w.Organizations, p => p.OrganizationId, o => o.Id, (policy, organization) => (policy, organization)).ToArray();
        var recentRecruitments = w.SocialOffers.Where(o => o.Kind == SocialOfferKind.Recruitment &&
            (o.Status == SocialOfferStatus.Pending || o.ExpiresTick > w.Clock.Tick)).ToLookup(o => o.FromId, StringComparer.Ordinal);
        var recentSuccessions = w.SocialOffers.Where(o => o.Kind == SocialOfferKind.Succession &&
            (o.Status == SocialOfferStatus.Pending || o.ExpiresTick > w.Clock.Tick)).ToLookup(o => o.FromId, StringComparer.Ordinal);
        // Planning only queues intents. Map edits and movement occur after this batch.
        Dictionary<(string Region, string Place, HexCoord? Cell, string Destination, int WeightPenalty),long>? travelTimes = null;
        HexNavigation.DurationEstimator? travelEstimator = null;
        foreach (var actor in ordered)
        {
            if (evaluated >= w.Rules.DecisionBudget) break;
            var localActors = spatial.ByLocation[(actor.RegionId, actor.DemoLocationId)];
            var source = PlayerControl.IsControlled(w,actor.Id) ? DecisionSource.Player : DecisionSource.Npc;
            w.DecisionCursor = actor.Id;
            if (requestedActors is null&&!NpcDecisionTiming.Ready(w, actor, latestNotifications!.GetValueOrDefault(actor.Id, -1))) continue;
            w.Time?.IdleDecisions.Remove(actor.Id);
            if (w.MortalTrainingWork.Any(t => t.Intent.ActorId == actor.Id) || spatial.ScheduledActors.Contains(actor.Id) || w.Pending.Any(t => t.Intent.ActorId == actor.Id) ||
                w.Time is not null && TimeActions.Budget(w, actor.Id, budgets).BusyThroughTick > w.Clock.Tick ||
                requestedActors is null && !AiLodScheduling.Due(w, actor, controlled, stamps!, latestNotifications!)) continue;
            if (actor.Stamina is { Resting: true } || w.Time?.ApRestingActors.Contains(actor.Id) == true || w.LifeSystem?.Work.Any(t => t.Intent.ActorId == actor.Id || t.Service?.ClientId == actor.Id) == true) continue;
            EventDecisions.RecordEvaluation(w, actor.Id);
            if (source == DecisionSource.Player && !w.PlayerAutoSchedule)
            {
                evaluated++;
                foreach (var care in PaidLifeServices.Evaluate(w, actor, source, localActors))
                    if (care.Intent.ResourceId == "severe-injury" && QueuePriority(care.Intent, care.Reason, care.Score))
                        break;
                continue;
            }
            if (TimeActions.NeedsApRest(w, actor.Id, budgets) && TimeActions.Budget(w, actor.Id, budgets).Remaining == 0) {
                var rest = new ActionIntent("ap-rest:" + actor.Id + ":" + w.Clock.Tick, actor.Id, actor.Id, "stamina", 1, 0, source, ActionKind.Rest, "AP不足，休息回復行動能力");
                if (QueuePriority(rest, "Recover action points")) { evaluated++; continue; }
            }
            bool gradedTreatment = DemoInjuries.NextTreatment(actor) is not null;
            if (gradedTreatment && PaidLifeServices.Evaluate(w, actor, source, localActors)
                .Any(c => c.Intent.ResourceId == "severe-injury" && QueuePriority(c.Intent, c.Reason, c.Score)))
            {
                evaluated++;
                continue;
            }
            bool canRequestHealing = actor.Health is > 0 and < 100 && !actor.SeverelyInjured && !gradedTreatment &&
                PaidLifeServices.Evaluate(w, actor, source, localActors).Any(c => c.Intent.ResourceId == "medical" && ValidateCandidate(c.Intent) is null);
            if (w.HexMap?.Regional?.Frontier is not null && !canRequestHealing && !actor.SeverelyInjured &&
                actor.Health is > 0 and < 70 && (Inventory.Balance(w, actor.Id, "ointment") > 0 ||
                    w.LifeSystem?.AlternateOintments().Any(item => Inventory.Balance(w, actor.Id, item.ItemId) > 0) == true))
            {
                var selfCare=LifeDecisions.Evaluate(w,actor,source).FirstOrDefault(choice=>choice.Intent.Kind==ActionKind.UseMedicine);
                if(selfCare is not null && QueuePriority(selfCare.Intent,selfCare.Reason,selfCare.Score))
                {
                    evaluated++;
                    continue;
                }
            }
            if (!canRequestHealing && MarketOrderDecisions.LocalPatientPurchase(w, actor, source) is { } homeRemedy &&
                QueuePriority(homeRemedy, homeRemedy.DecisionDetail!))
            {
                evaluated++;
                continue;
            }
            if (w.StaminaRules is { } stamina && !actor.SeverelyInjured &&
                (actor.Stamina!.Current < StaminaCalculator.Cost(w, actor, ActionKind.Travel, stamina) ||
                    stamina.HealthRecoveryPerTick > 0 && actor.Health is > 0 and < 100 && !canRequestHealing ||
                    StaminaActions.NeedsCultivationRest(w, actor) || DemoInjuries.NeedsRest(actor)) && CombatActions.Active(w, actor.Id) is null)
            {
                var rest = new ActionIntent("rest:" + actor.Id + ":" + w.Clock.Tick, actor.Id, actor.Id, "stamina", 1, 0, source, ActionKind.Rest, "體力不足或受傷，先休息回復" );
                QueuePriority(rest, "Recover stamina or health");
                evaluated++; continue;
            }
            evaluated++;
            AiLodScheduling.Mark(w, actor, controlled);
            if (DemoEssenceActions.CookForShop(w, actor, source) is { } kitchen && QueuePriority(kitchen, kitchen.DecisionDetail!))
                continue;
            if (ExplorationIntelligence.Candidates(w, actor, source).Any(intent => QueuePriority(intent, intent.DecisionDetail!)))
                continue;
            if (w.ExplorationIntelligence is not null && actor.DemoRole?.Id == "disciple" &&
                actor.AutonomousPriorities?.Any(priority => priority.Category == AutonomousActionCategory.Work && !priority.Enabled) != true &&
                SectDuties.MemberDeliveries(w, actor, source).Select(candidate => RouteCandidate(actor, candidate))
                    .Any(candidate => QueuePriority(candidate.Intent, candidate.Reason, candidate.Score)))
                continue;
            if (DemoEssenceActions.Replenish(w, actor, source).Any(intent => QueuePriority(intent, intent.DecisionDetail!)))
                continue;
            if (MarketOrderDecisions.LocalWeaponSupply(w, actor, source) is { } equipmentPurchase &&
                QueuePriority(equipmentPurchase, equipmentPurchase.DecisionDetail!))
                continue;
            if (actor.AutonomousPriorities?.Any(priority => priority.Category == AutonomousActionCategory.Trade && !priority.Enabled) != true &&
                DemoEssenceActions.SellSurplus(w, actor, source) is { } mealSale && QueuePriority(mealSale, mealSale.DecisionDetail!))
                continue;
            var priorities = actor.AutonomousPriorities?.ToDictionary(priority => priority.Category);
            string? inventoryTarget = actor.InventoryGoals?.OrderBy(goal => goal.Horizon)
                .FirstOrDefault(goal => Inventory.Balance(w, actor.Id, goal.ResourceId) < goal.Quantity)?.ResourceId;
            List<ScoredAction>? additionalCandidates = priorities is null ? null : [];
            bool Offer(ScoredAction candidate)
            {
                if (additionalCandidates is null)
                    return QueuePriority(candidate.Intent, candidate.Reason, candidate.Score);
                additionalCandidates.Add(candidate);
                return false;
            }
            if (w.Plans.SingleOrDefault(plan => plan.ActorId == actor.Id && plan.ResumeTravelTarget is not null) is { } provision)
            {
                var resume = DemoTravelMeals.Resume(w, actor, source, provision, TravelEstimator());
                if (resume is not null && QueuePriority(resume, resume.DecisionDetail!)) continue;
                w.Plans.Remove(provision);
                ActionExecutor.Emit(w, actor.Id, "PlanInvalidated", "補給行動後的路線需重新規劃。");
            }
            if(EquipmentRepairActions.Decide(w,actor,source) is {} repair){
                Offer(new(repair, 0, "Repair damaged equipment"));
                if (priorities is null) continue;
            }
            if (actor.Position == OrganizationPosition.Leader &&
                NonAggressionPacts.Choose(w, actor, source, localActors, invitations[actor.Id], id => RelationshipTo(actor.Id, id)) is { } diplomacy &&
                Offer(new(diplomacy, 0, diplomacy.DecisionDetail!)))
                continue;
            var development = priorities is null
                ? LocalConstruction.ChooseScheduledWork(w, actor) ?? ExternalMarketDecisions.Choose(w, actor) ??
                    OrganizationMemberTreatmentActions.ChooseVoluntaryExit(w, actor, source) ??
                    OrganizationLaborDecisions.Choose(w, actor) ?? OrganizationDevelopmentDecisions.Choose(w, actor)
                : null;
            if (development is not null)
            {
                if (priorities is null) w.Plans.RemoveAll(p => p.ActorId == actor.Id);
                Offer(new(development, 0, development.DecisionDetail ?? "Manage the actor's organization"));
                if (priorities is null) continue;
            }
            if (w.Time?.MarketOrders?.Settings.Rules.DemoMarketSurveyBatches is not null &&
                SectDuties.ConstructionDeliveries(w, actor, source)
                    .Where(candidate => candidate.Intent.Kind is ActionKind.AcceptMission or ActionKind.DeliverMission)
                    .Select(candidate => RouteCandidate(actor, candidate))
                    .Any(Offer))
                continue;
            if (DemoMarketTransport.MerchantTrade(w, actor, source) is { } merchantTrade &&
                Offer(new ScoredAction(merchantTrade, 0, merchantTrade.DecisionDetail!)
                {
                    RoutePurpose = AutonomousActionCategory.Trade
                }))
                continue;
            if (priorities is not null)
            {
                ActionIntent?[] options =
                [
                    LocalConstruction.ChooseScheduledWork(w, actor), ExternalMarketDecisions.Choose(w, actor),
                    OrganizationMemberTreatmentActions.ChooseVoluntaryExit(w, actor, source),
                    OrganizationLaborDecisions.Choose(w, actor), OrganizationDevelopmentDecisions.Choose(w, actor),
                    MarketOrderDecisions.SectHerbOrder(w, actor, source), DemoMarketTransport.SectHerbReplenishment(w, actor, source),
                    MarketOrderDecisions.LocalMaterialOrder(w, actor, source),
                    MarketOrderDecisions.RestockHerbs(w, actor, source),
                    DemoMarketTransport.Choose(w, actor, source), DemoMarketTransport.Survey(w, actor, source)
                ];
                foreach (var option in options.OfType<ActionIntent>())
                    Offer(new(option, 0, option.DecisionDetail ?? "Autonomous work"));
                if (ExplorationIntelligence.SpecialistProcurement(w, actor, source, spatial) is { } supplies)
                {
                    var purpose = supplies.Kind is ActionKind.Travel or ActionKind.SurveyIntelligence
                        ? actor.TestProfession == TestProfession.Pharmacist ? AutonomousActionCategory.Gathering : AutonomousActionCategory.Work
                        : AutonomousActionCategories.For(supplies.Kind);
                    Offer(new ScoredAction(supplies, 0, supplies.DecisionDetail!) { RoutePurpose = purpose });
                }
                if (DemoSmallGameDecisions.Choose(w, actor, source) is { } hunt)
                    Offer(new(hunt, 0, hunt.DecisionDetail ?? "Autonomous work"));
            }
            else if ((MarketOrderDecisions.SectHerbOrder(w, actor, source) ?? DemoMarketTransport.SectHerbReplenishment(w, actor, source) ??
                MarketOrderDecisions.LocalMaterialOrder(w, actor, source) ??
                MarketOrderDecisions.RestockHerbs(w, actor, source) ?? DemoMarketTransport.Choose(w, actor, source) ??
                DemoMarketTransport.Survey(w, actor, source) ?? ExplorationIntelligence.SpecialistProcurement(w, actor, source, spatial) ??
                DemoSmallGameDecisions.Choose(w, actor, source)) is { } materialOrder &&
                Offer(new(materialOrder, 0, materialOrder.DecisionDetail!)))
            {
                continue;
            }
            if (actor.RegionId != "valley")
            {
                if (w.ExplorationIntelligence is not null && DemoSettlementExploration.Evaluate(w, actor, source).Any(Offer))
                    continue;
                if (w.HexMap?.Regional?.Frontier is not null)
                {
                    IEnumerable<ScoredAction> choices = actor.TestProfession == TestProfession.None
                        ? [] : LifeDecisions.Evaluate(w, actor, source);
                    var services=Inventory.Balance(w,actor.Id,"spirit-stone")>0
                        ? PaidLifeServices.Evaluate(w,actor,source,localActors).ToArray() : [];
                    if (actor.Aspiration==Aspiration.Cultivation)
                    {
                        bool needsMedicine=actor.Health<100 || (Inventory.Balance(w,actor.Id,"ointment")==0 &&
                            Inventory.Balance(w,actor.Id,"bleeding-powder")==0);
                        bool canBuyMedicine=needsMedicine && services.Any(c=>
                            c.Intent.ResourceId is "medical" or "severe-injury" or "ointment" or "bleeding-powder" &&
                            ValidateCandidate(c.Intent) is null);
                        if (!canBuyMedicine) choices=choices.Concat(MortalTrainingActions.Evaluate(w,actor,source));
                    }
                    choices=choices.Concat(services);
                    var work = choices.OrderByDescending(candidate => candidate.Score).ThenBy(candidate => candidate.Intent.Kind);
                    if (work.Any(candidate => Offer(candidate with { Intent = candidate.Intent with { DecisionDetail = candidate.Reason } }))) continue;
                }
                var remote = AiLodScheduling.RemoteChoice(w, actor);
                if (remote is not null)
                    Offer(remote with { Intent = remote.Intent with { Source = source, DecisionDetail = remote.Reason } });
                if (additionalCandidates is not null)
                {
                    var selected = Ranked(additionalCandidates).FirstOrDefault(candidate => ValidateCandidate(candidate.Intent) is null);
                    if (selected is not null) QueuePriority(selected.Intent, selected.Reason, selected.Score);
                }
                continue;
            }
            bool eventMode=w.Time?.EventDecisions is not null;
            var knownHerb=eventMode?ActorKnowledge.ReadMarket(w,actor.Id,"herb"):null;
            var knownPill=eventMode?ActorKnowledge.ReadMarket(w,actor.Id,"pill"):null;
            var herbQuote = eventMode?(knownHerb?.Quote??new("market","herb",w.Rules.HerbPrice,w.Rules.HerbPrice,0,w.Clock.Tick,"reference:config")):MarketPricing.Quote(w, "herb");
            var pillQuote = eventMode?(knownPill?.Quote??new("market","pill",w.Rules.PillPrice,w.Rules.PillPrice,0,w.Clock.Tick,"reference:config")):MarketPricing.Quote(w, "pill");
            OpponentObservation Observe(CharacterState target)
            {
                var stats = CharacterProgression.Stats(target, w.Advancement);
                return new(target.Id, target.Health, stats.Attack, stats.Defense, "sight:" + actor.RegionId, w.Clock.Tick);
            }
            var battle = CombatActions.Active(w, actor.Id);
            var battleObservation = battle is null ? null : new BattleObservation(battle.Id,
                Observe(byId[battle.DefenderId == actor.Id ? battle.InitiatorId : battle.DefenderId]), battle.PreparedAllies?.Contains(actor.Id) == true || (battle.InitiatorId == actor.Id ? battle.InitiatorBoost : battle.DefenderBoost));
            double MissionRelationship(MissionState mission)
            {
                string? leader = w.Organizations.Single(o => o.Id == mission.OrganizationId).LeaderId;
                var relation = RelationshipTo(actor.Id, leader);
                return relation is null ? 0 : (relation.Trust + relation.Affinity - relation.Grudge * 2) / 400.0;
            }
            long Own(string item) => Inventory.Balance(w, actor.Id, item);
            var observation = new LocalObservation(actor, w.Clock.Tick, Own("spirit-stone"), Own("herb"), Own("pill"),
                eventMode ? ActorKnowledge.Gatherable(w, actor) : Inventory.Balance(w, "grove", "herb"),
                eventMode?Math.Max(knownHerb?.Quote.SellPrice??0,knownPill?.Quote.SellPrice??0):Inventory.Balance(w, "market", "spirit-stone"),
                eventMode?herbQuote.Stock:Inventory.Balance(w, "market", "herb"), eventMode?pillQuote.Stock:Inventory.Balance(w, "market", "pill"), w.Rules with { HerbPrice = herbQuote.BuyPrice, PillPrice = pillQuote.BuyPrice }, "market:valley", w.Clock.Tick,
                w.Memories.Count(m => m.ActorId == actor.Id && m.Kind == ActionKind.Brew && !m.Success),
                w.Memories.Where(m => m.ActorId == actor.Id).ToArray(),
                w.Missions.Where(m => ActorKnowledge.CanSeeMission(actor, m) && m.Status == MissionStatus.Active && m.DeadlineTick > w.Clock.Tick + 1)
                    .Select(m => new MissionObservation(m.Id, m.OrganizationId, m.ResourceId, m.Required - m.Delivered, m.UnitPrice, m.DeadlineTick, m.IsAcceptedBy(actor.Id), $"board:{m.OrganizationId}:{m.RegionId}", w.Clock.Tick, MissionRelationship(m))).ToArray(),
                herbQuote.SellPrice, pillQuote.SellPrice, w.MarketListings.Count > 0,
                w.Advancement, w.Advancement is null ? 0 : EquipmentDurabilityActions.LegacyStock(w,actor.Id,w.Advancement.WeaponId), w.CombatRules,
                (w.DemoMapEnabled ? localActors : spatial.ByRegion[actor.RegionId]).Where(c => c.Id != actor.Id && c.Hostile && c.Health >= (w.CombatRules?.MinimumEngageHealth ?? 30)).Take(3).Select(Observe).ToArray(), battleObservation,
                w.SocialRules,
                invitations[actor.Id].Where(i => byId[i.FromId].RegionId == actor.RegionId &&
                    (i.Kind != SocialOfferKind.NonAggression || source == DecisionSource.Player || w.SocialRules?.AutonomousNonAggression != true)).Select(i =>
                {
                    var relation = RelationshipTo(actor.Id, i.FromId);
                    return new ReceivedSocialOffer(i.Id, i.FromId, i.Kind, i.ExpiresTick, relation?.Trust ?? 0, relation?.Grudge ?? 0, "invitation:" + actor.Id, w.Clock.Tick);
                }).ToArray(),
                relations[actor.Id].Where(r => byId[r.ToId].RegionId == actor.RegionId && (r.Cooperating || actor.MentorId == r.ToId)).Take(4)
                    .Select(EffectiveRelationship).Select(r =>
                {
                    var other = byId[r.ToId];
                    return new KnownContact(other.Id, r.Cooperating, actor.MentorId == other.Id,
                        !eventMode && r.Cooperating && other.AlchemyChance > 0 && Inventory.Balance(w, other.Id, "herb") < w.Rules.HerbsPerPill,
                        other.MethodId is not null && (actor.MethodId is null || actor.MethodExperience < other.MethodExperience),
                        r.Trust, r.Grudge, "contact:" + actor.Id, w.Clock.Tick,
                        eventMode || w.SocialRules is null ? null : SocialPricing.Lesson(w.SocialRules, RelationshipTo(other.Id, actor.Id)?.Trust ?? 0));
                }).ToArray(),
                admissionNotices.Where(n => n.organization.RegionId == actor.RegionId).Select(n =>
                {
                    var relation = RelationshipTo(actor.Id, n.organization.LeaderId);
                    var opportunity = membershipRewards[n.organization.Id].Where(m => m.RegionId == actor.RegionId && (!eventMode || ActorKnowledge.CanSeeMission(actor, m)))
                        .OrderByDescending(m => m.UnitPrice).ThenByDescending(m => m.DeadlineTick).ThenBy(m => m.Id, StringComparer.Ordinal).FirstOrDefault();
                    return new OrganizationObservation(n.policy, n.organization.RegionId, memberCounts[n.organization.Id].Count(),
                        relation?.Trust ?? 0, relation?.Grudge ?? 0, $"admission:{n.organization.Id}:{actor.RegionId}", w.Clock.Tick,
                        n.organization.LeaderId == actor.Id,
                        opportunity?.UnitPrice ?? 0, opportunity?.DeadlineTick ?? long.MaxValue);
                }).ToArray(),
                relations[actor.Id].Where(r =>
                {
                    var target = byId[r.ToId];
                    return target.Id != actor.Id && target.RegionId == actor.RegionId && target.OrganizationId is null &&
                        !target.Hostile && target.Health > 0 && !recentRecruitments[actor.Id].Any(i => i.ToId == target.Id);
                }).OrderBy(r => r.ToId, StringComparer.Ordinal).Take(4).Select(EffectiveRelationship).Select(r =>
                    new RecruitmentContact(r.ToId, byId[r.ToId].Reputation, r.Trust, r.Grudge,
                        $"recruitment-contact:{actor.Id}:{actor.RegionId}", w.Clock.Tick)).ToArray(),
                relations[actor.Id].Select(EffectiveRelationship).Where(r =>
                {
                    var target = byId[r.ToId];
                    return actor.OrganizationId is not null && target.OrganizationId == actor.OrganizationId &&
                        target.Position is OrganizationPosition.Member or OrganizationPosition.Elder &&
                        target.RegionId == actor.RegionId && target.Health > 0 && !target.Hostile && r.Trust > 0 &&
                        !recentSuccessions[actor.Id].Any(i => i.ToId == target.Id);
                }).OrderBy(r => r.ToId, StringComparer.Ordinal).Take(4).Select(r =>
                    new RecruitmentContact(r.ToId, byId[r.ToId].Reputation, r.Trust, r.Grudge,
                        $"successor-contact:{actor.Id}:{actor.RegionId}", w.Clock.Tick)).ToArray(), w.Dungeon, Own("beast-hide"),
                w.MemberDuties.FirstOrDefault(d => d.ActorId == actor.Id) is { } duty ?
                    (duty.Misses + 1) * (double)(w.SectPayroll?.StonesPerMember ?? 30) : 0,
                w.SectFacilities is { } facilities && actor.OrganizationId == facilities.OrganizationId ? new SectWorkObservation(facilities,
                    w.SectWorkAssignments.Any(t => t.ActorId == actor.Id && t.ProductId == "herb"),
                    w.SectWorkAssignments.Any(t => t.ActorId == actor.Id && t.ProductId == "pill"),
                    eventMode ? (Inventory.Balance(w, facilities.OrganizationId, "herb") - facilities.ReservedHerbs >= w.Rules.HerbsPerPill ? w.Rules.HerbsPerPill : 0)
                        : Math.Max(0, Inventory.Balance(w, facilities.OrganizationId, "herb") - facilities.ReservedHerbs),
                    eventMode ? Math.Min(1, Inventory.Balance(w, facilities.OrganizationId, "pill")) : Inventory.Balance(w, facilities.OrganizationId, "pill"), Own("contribution"),
                    $"sect-work:{facilities.OrganizationId}:{actor.RegionId}", w.Clock.Tick) : null, w.Aspirations, ExpeditionObservations.Observe(w, actor), CharacterGrowthCalculator.Modifiers(w, actor).CombinedMultiplier);
            var candidates = (w.Methods?.TrainingFocusActors?.Contains(actor.Id) == true ? MethodTraining.Evaluate(w, actor, source).Concat(LifeDecisions.Evaluate(w, actor, source)) : actor.TestProfession != TestProfession.None && w.SpecialistRules is not null ? SpecialistDecisions.Evaluate(w, actor, source) : planner.Evaluate(observation).Where(c => w.AlchemyEnabled || !(c.Intent.Kind is ActionKind.Brew or ActionKind.SectBrew || c.Intent.Kind == ActionKind.AcceptSectWork && c.Intent.ResourceId == "pill" || c.Intent.Kind == ActionKind.Buy && c.Intent.ResourceId == "herb" && !(c.Intent.MissionId is { } herbContract && observation.Missions!.Any(m => m.Id == herbContract && m.ResourceId == "herb")))).Concat(LifeDecisions.Evaluate(w, actor, source)).Concat(MortalTrainingActions.Evaluate(w, actor, source))).Concat(SectDuties.ConstructionDeliveries(w,actor,source)).Concat(PaidLifeServices.Evaluate(w, actor, source, localActors)).OrderByDescending(c => c.Score).ThenBy(c => c.Intent.Kind).Select(c => c with { Intent = c.Intent with {
                Source = source, Id = source == DecisionSource.Player ? $"player-auto:{actor.Id}:{w.Clock.Tick}" : c.Intent.Id } }).ToArray();
            if(w.Time?.MarketOrders is not null)candidates=candidates.Select(c=>MarketOrderDecisions.Map(w,actor,c)).OfType<ScoredAction>().ToArray();
            if (w.DemoMapEnabled)
                candidates = candidates.Select(candidate => RouteCandidate(actor, candidate))
                    .OrderByDescending(candidate => candidate.Score).ThenBy(candidate => candidate.Intent.Kind).ToArray();
            if (additionalCandidates is not null)
                candidates = [.. additionalCandidates.Concat(candidates)];
            var roleActions = DemoSettlementExploration.Evaluate(w, actor, source)
                .Concat(SectDuties.MemberDeliveries(w, actor, source).Select(candidate => RouteCandidate(actor, candidate))).ToArray();
            if (roleActions.Length > 0)
                candidates = [.. candidates.Concat(roleActions).OrderByDescending(candidate => candidate.Score)];
            var checkedCandidates = candidates.Select(c => (Candidate: c, Rejection:
                priorities is not null && !Eligible(c) ? "Autonomous category disabled" : ValidateCandidate(c.Intent))).ToArray();
            var feasible = checkedCandidates.Where(c => c.Rejection is null).Select(c => c.Candidate);
            if (priorities is not null) feasible = Ranked(feasible);
            var preferred = priorities is null ? null : feasible.FirstOrDefault();
            var oldPlan = w.Plans.SingleOrDefault(p => p.ActorId == actor.Id);
            bool quotesChanged = w.MarketListings.Count > 0 && oldPlan is not null && (oldPlan.ObservedHerbPrice != herbQuote.BuyPrice || oldPlan.ObservedPillPrice != pillQuote.BuyPrice);
            var choice = oldPlan is not null && !quotesChanged && oldPlan.ExpiresTick > w.Clock.Tick && oldPlan.Steps.Count > 0 && actor.Health >= 50
                ? feasible.FirstOrDefault(c => c.Intent.Kind == oldPlan.Steps[0] &&
                    (priorities is null || preferred is not null && Category(c) == Category(preferred)) &&
                    (preferred is null || !AdvancesGoal(preferred) || AdvancesGoal(c)) &&
                    c.Intent.MissionId == oldPlan.MissionId &&
                    (oldPlan.Goal != "Produce and sell" || c.Intent.Kind is not (ActionKind.Buy or ActionKind.Sell) || c.Intent.ResourceId == (c.Intent.Kind == ActionKind.Buy ? "herb" : "pill"))) : null;
            if (choice is null)
            {
                if (oldPlan is not null) ActionExecutor.Emit(w, actor.Id, "PlanInvalidated", "Expired, unsafe or next step infeasible");
                w.Plans.RemoveAll(p => p.ActorId == actor.Id);
                choice = feasible.FirstOrDefault();
                oldPlan = null;
            }
            if (eventMode)
                EventDecisions.RecordCandidates(w, actor.Id, checkedCandidates, choice?.Intent,
                    [.. new[] { knownHerb, knownPill }.OfType<KnownMarketFact>()], ActorKnowledge.Describe(w, observation));
            if (choice is null) {
                if (TimeActions.NeedsApRest(w, actor.Id, budgets)) {
                    var rest = new ActionIntent("ap-recover:" + actor.Id + ":" + w.Clock.Tick, actor.Id, actor.Id, "stamina", 1, 0, source, ActionKind.Rest,
                        "目前無可行活動且AP未滿，先休息恢復");
                    if (QueuePriority(rest, "Recover action points when no other action is feasible")) continue;
                }
                if (w.Time?.ActionDriven is { } driven) w.Time.IdleDecisions[actor.Id] =
                    new(w.Clock.Tick, checked(w.Clock.Tick + driven.IdleRetryTicks), actor.Health, actor.DemoLocationId);
                continue;
            }
            if (QueueLocalProvision(choice.Intent)) continue;
            var plan = ExplorationIntelligence.Handles(choice.Intent.Kind) ? null : oldPlan ?? BuildPlan(observation, choice.Intent);
            bool summarize = w.Time?.SummarizeDecisionDetails == true || w.Performance is { LogCandidateDetails: false };
            string details = summarize ? choice.Reason : string.Join("; ", checkedCandidates.Select(c => $"{c.Candidate.Intent.Kind}={c.Candidate.Score.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}:{c.Candidate.Reason}:{c.Rejection ?? "feasible"}"));
            w.Pending.Add(new(w.NextSequence++, choice.Intent with { Plan = plan, DecisionDetail = source == DecisionSource.Player ? "玩家自動排程；" + details : details })
            { PlayerAutonomy = source == DecisionSource.Player });

            IEnumerable<ScoredAction> Ranked(IEnumerable<ScoredAction> options) => options
                .Where(Eligible)
                .OrderByDescending(ForcedCare)
                .ThenByDescending(candidate => priorities![Category(candidate)].Level)
                .ThenBy(candidate => priorities![Category(candidate)].Order)
                .ThenByDescending(AdvancesGoal)
                .ThenByDescending(candidate => candidate.Score)
                .ThenBy(candidate => candidate.Intent.Id, StringComparer.Ordinal);
            bool ForcedCare(ScoredAction candidate) =>
                actor.SeverelyInjured && Category(candidate) == AutonomousActionCategory.Treatment;
            bool Eligible(ScoredAction candidate) => ForcedCare(candidate) || priorities![Category(candidate)].Enabled;
            bool AdvancesGoal(ScoredAction candidate) => inventoryTarget is not null &&
                (candidate.RouteYield ?? InventoryYield(candidate.Intent)) == inventoryTarget;
        }
        ActionExecutor.Emit(w, "autonomy", "DecisionBudget", evaluated.ToString(System.Globalization.CultureInfo.InvariantCulture));

        ScoredAction RouteCandidate(CharacterState actor, ScoredAction candidate)
        {
            var intent = candidate.Intent;
            var destination = TravelActions.RequiredLocation(intent.Kind);
            if (destination is null || destination == actor.DemoLocationId || HexBuildingActions.HasService(w, actor, destination))
                return candidate;
            ActionIntent? knownTrip = null;
            if (w.ExplorationIntelligence is not null && w.HexMap is { } worldMap)
            {
                if (RegionGeometry.Resolve(worldMap, actor, destination) is not { } cell ||
                    ExplorationIntelligence.Known(w, actor.Id, cell, IntelligenceField.Geography) is not { Geography.TerrainOnly: false })
                    return candidate;
                if (intent.Kind == ActionKind.Gather && intent.ResourceId == "herb" &&
                    (ExplorationIntelligence.Known(w, actor.Id, cell, IntelligenceField.Herbs) is not { Amount: > 0 } herbs ||
                        ExplorationIntelligence.IsStale(w, herbs)))
                    return candidate;
                knownTrip = ExplorationIntelligence.TravelToward(w, actor, intent.Source, cell,
                    $"按本人所知前往可執行 {intent.Kind} 的地點。");
                if (knownTrip is null) return candidate;
            }
            if (ActionValidator.ValidateForTravel(w, intent) is not null) return candidate;
            string tripTarget = knownTrip?.TargetId ?? destination;
            travelTimes ??= new();
            int penalty = DemoTravelLoad.For(w, actor)?.Burden?.StepTicks ?? 0;
            var trip = (actor.RegionId, actor.DemoLocationId, actor.HexPosition, tripTarget, penalty);
            if (!travelTimes.TryGetValue(trip, out long ticks))
            {
                ticks = w.HexMap is { } map
                    ? (travelEstimator ??= new(map, recordPathTicks)).Estimate(actor, tripTarget, penalty)
                    : HexNavigation.Duration(w, actor, tripTarget);
                travelTimes.Add(trip, ticks);
            }
            if (ticks == long.MaxValue) return candidate;
            if (intent.MissionId is { } missionId)
            {
                long remaining = w.Missions.Single(mission => mission.Id == missionId).DeadlineTick - w.Clock.Tick;
                if (remaining <= 2 || ticks >= remaining - 2) return candidate;
            }
            return new ScoredAction(knownTrip ?? new(intent.Id, actor.Id, destination, "travel", 1, 0, intent.Source, ActionKind.Travel),
                candidate.Score / (1 + ticks / (double)w.Rules.PlanLifetimeTicks),
                knownTrip?.DecisionDetail ??
                $"為{intent.Kind}前往{destination}，旅行{ticks} Tick；依計畫期限折算旅行成本，抵達後重評。{candidate.Reason}")
                { RoutePurpose = Category(candidate), RouteYield = InventoryYield(intent) };
        }

        string? InventoryYield(ActionIntent intent) => intent.Kind switch
        {
            ActionKind.Buy or ActionKind.PlaceMarketBuy or ActionKind.ExternalMarketBuy or ActionKind.SettlementBuy or
                ActionKind.Gather or ActionKind.GatherWildFood or ActionKind.HuntSmallGame => intent.ResourceId,
            ActionKind.CraftLifeItem => w.LifeSystem?.Recipes.FirstOrDefault(recipe => recipe.Id == intent.ResourceId && recipe.Slot is null)?.Output,
            _ => null
        };

        static AutonomousActionCategory Category(ScoredAction candidate)
        {
            if (candidate.RoutePurpose is { } routePurpose) return routePurpose;
            var intent = candidate.Intent;
            if (intent.Kind == ActionKind.RequestLifeService && intent.ResourceId is not ("medical" or "severe-injury"))
                return AutonomousActionCategory.Crafting;
            return AutonomousActionCategories.For(intent.Kind);
        }

        string? ValidateCandidate(ActionIntent intent) => ActionValidator.ValidateDecision(w, intent, byId, budgets);

        bool QueuePriority(ActionIntent intent, string reason, double score = 0)
        {
            string? rejection = ValidateCandidate(intent);
            EventDecisions.RecordPriorityCandidate(w, intent, reason, rejection, score);
            if (rejection is not null) return false;
            if (QueueLocalProvision(intent)) return true;
            w.Pending.Add(new(w.NextSequence++, intent) { PlayerAutonomy = intent.Source == DecisionSource.Player });
            return true;
        }

        bool QueueLocalProvision(ActionIntent intent)
        {
            if (intent.Kind != ActionKind.Travel || intent.Plan?.ResumeTravelTarget is not null || w.Time?.TravelRations is null ||
                DemoTravelMeals.LocalProvision(w, byId[intent.ActorId], intent, estimator: TravelEstimator()) is not { } purchase)
                return false;
            string? rejection = ValidateCandidate(purchase);
            EventDecisions.RecordPriorityCandidate(w, purchase, purchase.DecisionDetail!, rejection);
            if (rejection is not null) return false;
            w.Pending.Add(new(w.NextSequence++, purchase) { PlayerAutonomy = purchase.Source == DecisionSource.Player });
            return true;
        }

        HexNavigation.DurationEstimator? TravelEstimator() =>
            w.HexMap is { } map ? travelEstimator ??= new(map, recordPathTicks) : null;
    }

    private static NpcPlan BuildPlan(LocalObservation o, ActionIntent intent)
    {
        var steps = new List<ActionKind> { intent.Kind };
        string goal = intent.Kind.ToString();
        if (intent.MissionId is not null)
        {
            var mission = o.Missions!.Single(m => m.Id == intent.MissionId);
            if (mission.ResourceId == "herb" && intent.Kind is ActionKind.Buy or ActionKind.Gather)
                steps.Add(ActionKind.DeliverMission);
            else if (intent.Kind == ActionKind.Buy && intent.ResourceId == "herb")
            {
                for (long n = o.Herbs + 1; n < o.Rules.HerbsPerPill && steps.Count < 32; n++) steps.Add(ActionKind.Buy);
                steps.Add(ActionKind.Brew); steps.Add(ActionKind.DeliverMission);
            }
            else if (intent.Kind == ActionKind.Buy || intent.Kind == ActionKind.Brew) steps.Add(ActionKind.DeliverMission);
            else if (intent.Kind == ActionKind.Gather) { steps.Add(ActionKind.Brew); steps.Add(ActionKind.DeliverMission); }

            return new(o.Actor.Id, "Mission:" + mission.Id, steps, Math.Min(mission.DeadlineTick, checked(o.Tick + o.Rules.PlanLifetimeTicks)), mission.Id, o.Rules.HerbPrice, o.Rules.PillPrice);
        }
        if (intent.Kind == ActionKind.Buy && intent.ResourceId == "pill")
        {
            bool breakthrough = o.Advancement is { } advancement && o.Actor.MethodId is not null && o.Actor.Health >= 50 && o.Actor.Realm < advancement.MaximumRealm && o.Actor.Cultivation >= CharacterProgression.Threshold(o.Actor, advancement);
            if (breakthrough)
            {
                for (long n = o.Pills + 1; n < o.Advancement!.BreakthroughPills && steps.Count < 32; n++) steps.Add(ActionKind.Buy);
                steps.Add(ActionKind.Breakthrough); goal = "Breakthrough";
            }
            else
            {
                steps.Add(o.Actor.Health < 100 ? ActionKind.Heal : ActionKind.Cultivate);
                goal = o.Actor.Health < 100 ? "Healing" : "Cultivation";
            }
        }
        if (intent.Kind == ActionKind.Buy && intent.ResourceId == "herb")
        {
            for (long n = o.Herbs + 1; n < o.Rules.HerbsPerPill && steps.Count < 32; n++) steps.Add(ActionKind.Buy);
            steps.Add(ActionKind.Brew); steps.Add(ActionKind.Sell);
            goal = "Produce and sell";
        }
        return new(o.Actor.Id, goal, steps, checked(o.Tick + o.Rules.PlanLifetimeTicks), ObservedHerbPrice: o.Rules.HerbPrice, ObservedPillPrice: o.Rules.PillPrice);
    }
}






