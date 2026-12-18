using System.Collections;
using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class WorldIntegrity
{
    public static void ValidateLoadedSnapshot(WorldState world)
    {
        if (world.Ledger is null || world.Ledger.Any(entry =>
            entry is null || entry.From is null || entry.To is null || entry.ResourceId is null))
            throw new InvalidDataException("Invalid ledger entry.");
        Inventory.BeginFrame(world);
        try { Validate(world); }
        finally { Inventory.EndFrame(world); }
    }

    public static void Validate(WorldState world) => Validate(world, reuseAdvanceIndexes: false);

    // Advance clones discard external indexes before the engine appends intents and charges.
    internal static void ValidateAdvance(WorldState world) => Validate(world, reuseAdvanceIndexes: true);

    private static void Validate(WorldState world, bool reuseAdvanceIndexes)
    {
        var characters = world.Characters.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var character in world.Characters)
        {
            if (character.AutonomousPriorities is { } priorities)
                AutonomousPriority.Validate(priorities);
            if (character.InventoryGoals is { } goals)
                InventoryGoal.Validate(goals, world.Items);
            if (character.ProtectedEquipment is { } locked &&
                (locked.Distinct(StringComparer.Ordinal).Count() != locked.Count ||
                    locked.Any(id => !EquipmentProtection.IsOwnedInstance(world, character, id))))
                throw new InvalidDataException("Invalid protected equipment ownership.");
            if (character.DemoRole?.PriorityFocus is { } focus)
                AutonomousPriority.ValidateFocus(focus);
            if (character.ConfiguredBoardTechniques is { } skills && !BoardTechniques.ValidLoadout(world, character, skills))
                throw new InvalidDataException("Invalid configured board techniques");
        }
        var processedIntents = reuseAdvanceIndexes && world.ProcessedIntentIndex is { } intentIndex &&
            intentIndex.Count == world.ProcessedIntentIds.Count ? intentIndex : world.ProcessedIntentIds.ToHashSet(StringComparer.Ordinal);
        if (!reuseAdvanceIndexes) ExplorationIntelligence.ValidateSnapshot(world, characters, processedIntents);
        ILookup<string, LedgerEntry>? ledgerIndex = null;
        ILookup<string, LedgerEntry> GetLedgerByAction() => ledgerIndex ??= world.Ledger.ToLookup(
            entry => entry.ActionId ?? throw new InvalidDataException("Missing ledger action ID."),
            StringComparer.Ordinal);
        Func<ILookup<string, LedgerEntry>> loadLedgerByAction = GetLedgerByAction;
        var foundingActions = DemoOrganizationFounding.ValidateHistory(world, loadLedgerByAction);
        DemoClanLineage.Validate(world);
        world.DemoCreeds?.Validate();
        foreach (var organization in world.Organizations.Where(owner => owner.CreedIds is not null))
            if (world.DemoCreeds is null || organization.Founding is null || organization.CreedIds is not { Count: > 0 } ||
                world.DemoCreeds.SelectionError(organization.Kind, organization.CreedIds) is not null)
                throw new InvalidDataException("Invalid organization creed selection.");
        if (world.OrganizationPolicies.Any(policy => policy.CreedSelection is not null))
            throw new InvalidDataException("A creed change request was stored as active policy.");
        var ledgerInSequence = LedgerInSequenceOrder(world.Ledger);
        DiscreteTime.Validate(world, characters);
        WorldPeriodEvents.Validate(world);
        if (world.Time is { } time)
        {
            var charges = reuseAdvanceIndexes && time.ChargeIndex is { } chargeIndex && chargeIndex.Count == time.Charges.Count
                ? chargeIndex : TimeActions.IndexUniqueCharges(time.Charges);
            ActionRuntimeIntegrity.Validate(world, charges, processedIntents, actionId => GetLedgerByAction()[actionId]);
        }
        EventDecisionIntegrity.Validate(world);
        ContentProfile.Validate(world);
        MarketOrderIntegrity.Validate(world);
        RegionalWorldIntegrity.Validate(world);
        PlayerControl.Validate(world);
        if (world.Organizations.Any(o => !Enum.IsDefined(o.Kind))) throw new InvalidDataException("Invalid or removed organization kind");
        SettlementIntegrity.Validate(world);
        SettlementEconomyIntegrity.Validate(world);
        SettlementRankProgression.Validate(world, loadLedgerByAction);
        DemoFrontierCommerceActions.Validate(world, loadLedgerByAction);
        var settlementTaxActions = SettlementShopTaxes.Validate(world, loadLedgerByAction, processedIntents);
        var cropActions = DemoCropActions.ValidateHistory(world, loadLedgerByAction, processedIntents);
        SettlementOrganizationScenario.Validate(world);
        PopulationInvestmentActions.ValidateWorld(world, loadLedgerByAction, processedIntents);
        OrganizationLaborIntegrity.Validate(world, loadLedgerByAction, processedIntents);
        EquipmentDurabilityActions.Validate(world, loadLedgerByAction, processedIntents);
        EquipmentRepairIntegrity.Validate(world);
        DemoInjuries.Validate(world);
        DemoRegionalReputation.Validate(world);
        DemoClinicActions.ValidatePrivate(world, loadLedgerByAction, processedIntents);
        ScheduledEventIntegrity.Validate(world);
        RecoveryEvents.Validate(world);
        ResourceEvents.Validate(world);
        PayrollEvents.Validate(world);
        MissionExpiryEvents.Validate(world);
        SocialExpiryEvents.Validate(world);
        ExternalMarketActions.ValidateWorld(world, loadLedgerByAction, processedIntents);
        SettlementDailyEconomy.Validate(world, loadLedgerByAction, ledgerInSequence);
        SettlementPopulationIncome.Validate(world);
        SettlementPopulationGrowth.Validate(world);
        MortalCultivationIntegrity.Validate(world, processedIntents);
        world.DemoAttributes?.Validate();
        if (world.Time?.DemoLifeRules is { } lifeRules)
        {
            lifeRules.Validate();
            if (world.DemoAttributes is null || world.Time.DemoVitalityRules is null ||
                world.Time.Costs.GetValueOrDefault(ActionKind.FirstRealmBreakthrough) != lifeRules.AttemptActionPoints)
                throw new InvalidDataException("Demo lifespan requires matching attribute, vitality and action-point rules");
        }
        MethodTraining.ValidateWorld(world);
        SpecialistProfile.Validate(world);
        PaidLifeServiceIntegrity.Validate(world, processedIntents, loadLedgerByAction);
        LifeSkillIntegrity.Validate(world);
        LifeSystemIntegrity.Validate(world);
        TimeActions.ValidateWorld(world, characters, processedIntents);
        BoardBattleIntegrity.Validate(world);
        StaminaActions.ValidateWorld(world);
        CharacterGrowthIntegrity.Validate(world);
        ConfigurationIntegrity.Validate(world);
        PerformanceIntegrity.Validate(world);
        ExpeditionIntegrity.Validate(world);
        TravelActions.ValidateWorld(world, processedIntents);
        TestEconomyIntegrity.Validate(world, loadLedgerByAction);
        SectFacilityIntegrity.Validate(world);
        if (world.Characters.Any(c => !Enum.IsDefined(c.MonsterKind) || !DemoPredatorEncounters.ValidRank(world, c) || c.MonsterKind != MonsterKind.None &&
            (!c.Hostile || (c.DemoLocationId != "dungeon" || world.Dungeon is null) && !DemoPredatorEncounters.IsBoundWolf(world, c))))
            throw new InvalidDataException("Invalid dungeon or local wildlife monster");
        if (world.Dungeon is { } dungeon && (!world.DemoMapEnabled || world.CombatRules is null || new[] { dungeon.EncounterChance, dungeon.WolfChance, dungeon.BanditStoneChance, dungeon.BanditPillChance, dungeon.HerbSuccessChance }.Any(p => !double.IsFinite(p) || p < 0 || p > 1))) throw new InvalidDataException("Invalid dungeon rules");
        if (world.SectPayroll is { } payroll && (payroll.IntervalTicks <= 0 || payroll.StonesPerMember <= 0 || !world.Organizations.Any(o => o.Id == payroll.OrganizationId))) throw new InvalidDataException("Invalid sect payroll rules");
        if (world.HerbRegeneration is { } regeneration && (regeneration.IntervalTicks <= 0 || regeneration.Amount <= 0 || regeneration.Capacity <= 0 || !world.Organizations.Any(o => o.Id == "grove"))) throw new InvalidDataException("Invalid regeneration rules");
        if (world.HexMap is { HerbEnvironmentCell: { } herbCell } herbMap &&
            (world.HerbRegeneration is null || HexNavigation.Resolve(herbMap, "grove") is not { } grove ||
             herbCell != grove && !herbCell.IsAdjacentTo(grove) ||
             !herbMap.Tiles.Any(tile => tile.Coord == herbCell) ||
             RegionGeometry.At(herbMap, herbCell)?.Id != RegionGeometry.At(herbMap, grove)?.Id))
            throw new InvalidDataException("Herb environment must reference a local cultivation plot.");
        if (world.SchemaVersion != WorldState.CurrentSchemaVersion || world.Clock.Tick < 0 || world.Clock.SimulatedSecondsPerTick <= 0 || world.RandomState == 0)
            throw new InvalidDataException("Unsupported schema or invalid clock/random state.");
        var ownerSet = world.Characters.Select(c => c.Id).Concat(world.Organizations.Select(o => o.Id)).ToHashSet(StringComparer.Ordinal);
        HashSet<long>? notifiedSequences = null;
        if (world.Notifications.Count > 0)
        {
            var unique = new HashSet<WorldNotification>();
            notifiedSequences = [];
            foreach (var notification in world.Notifications)
            {
                if (!characters.Contains(notification.RecipientId) || !unique.Add(notification))
                    throw new InvalidDataException("Invalid world notification source or recipient");
                notifiedSequences.Add(notification.EventSequence);
            }
        }
        var rules = world.Rules;
        if (world.Characters.Any(c => !double.IsFinite(c.SectAffinity) || c.SectAffinity is < 0 or > 1)) throw new InvalidDataException("Invalid sect affinity.");
        var appearancePool = world.DemoNpcAppearancePool?.ToHashSet(StringComparer.Ordinal);
        if (appearancePool is not null && (world.DemoAttributes is null || appearancePool.Count == 0 ||
            appearancePool.Count != world.DemoNpcAppearancePool!.Length || appearancePool.Any(id => !DemoNpcAppearance.IsAppearanceId(id))))
            throw new InvalidDataException($"{DemoNpcAppearance.ConfigurationPath}: invalid or duplicate appearance IDs.");
        if (world.Characters.Any(c => c.DemoAppearanceId is { } appearance &&
            (!DemoNpcAppearance.IsAppearanceId(appearance) || c.MonsterKind != MonsterKind.None ||
                c.DemoRole is null && appearancePool?.Contains(appearance) != true)))
            throw new InvalidDataException("Invalid Demo character appearance ID.");
        var appearanceVariants = world.DemoAppearanceVariants is { } outfits ? DemoNpcAppearance.ValidateVariants(outfits) : null;
        if (world.Characters.Any(actor =>
        {
            var variant = actor.DemoAppearanceId is { } id ? appearanceVariants?.GetValueOrDefault(id) : null;
            if (variant is null) return actor.DemoAppearanceParts is not null;
            return actor.DemoAppearanceParts is not { } selection || selection.BaseAppearanceId != variant.BaseAppearanceId ||
                selection.Version != variant.Version || selection.PartIds.IsDefaultOrEmpty || !selection.PartIds.SequenceEqual(variant.PartIds);
        }))
            throw new InvalidDataException("Invalid saved Demo appearance parts.");
        if (rules.HealingPerPill <= 0 || rules.HealingPerPill > 100 || rules.MemoryTicks <= 0 || rules.PlanLifetimeTicks <= 0 || rules.DecisionBudget <= 0 || rules.GatheringExperiencePerSpeedLevel <= 0 ||
            world.Characters.Any(c => c.Reputation < 0 || c.DesiredReputation < 0) ||
            world.Characters.Any(c => c.Health is < 0 or > 100 || !double.IsFinite(c.SocialWeight) || c.SocialWeight < 0 || !double.IsFinite(c.MarketAffinity) || c.MarketAffinity is < 0 or > 1))
            throw new InvalidDataException("Invalid needs or scheduling rules.");
        if (world.Plans.Select(p => p.ActorId).Distinct().Count() != world.Plans.Count || world.Plans.Any(p => !characters.Contains(p.ActorId) ||
            p.Steps.Count == 0 || p.Steps.Any(s => !Enum.IsDefined(s)) || !DemoTravelMeals.ValidContinuation(world, p)) ||
            world.Memories.Any(m => !characters.Contains(m.ActorId) || m.Tick < 0 || m.Tick > world.Clock.Tick || !Enum.IsDefined(m.Kind)))
            throw new InvalidDataException("Invalid plan or memory.");
        if (rules.ExperiencePerAction <= 0 || !double.IsFinite(rules.SkillChancePerExperience) || rules.SkillChancePerExperience < 0 ||
            !double.IsFinite(rules.MaximumSkillBonus) || rules.MaximumSkillBonus < 0 || rules.MaximumSkillBonus > 1 ||
            world.Characters.Any(c => !Enum.IsDefined(c.Aspiration) || !double.IsFinite(c.AlchemyTalent) || c.AlchemyTalent <= 0 || c.AlchemyTalent > 10 ||
                c.AlchemyExperience < 0 || c.GatheringExperience < 0 || c.DesiredStones < 0 || c.DesiredCultivation < 0 || c.WealthWeight < 0 || c.GrowthWeight < 0 || c.Caution < 0))
            throw new InvalidDataException("Invalid development state.");
        if (rules.HerbPrice <= 0 || rules.PillPrice <= 0 || rules.HerbsPerPill <= 0 || rules.GatherTicks <= 0 || rules.BrewTicks <= 0 || rules.CultivateTicks <= 0 || rules.GrowthPerPill <= 0 ||
            world.Characters.Any(c => !double.IsFinite(c.AlchemyChance) || c.AlchemyChance < 0 || c.AlchemyChance > 1 || c.Cultivation < 0 || !double.IsFinite(c.WealthWeight) || !double.IsFinite(c.GrowthWeight) || !double.IsFinite(c.Caution)))
            throw new InvalidDataException("Invalid character or economy rules.");
        if (ownerSet.Any(id => string.IsNullOrWhiteSpace(id) || id.StartsWith("$", StringComparison.Ordinal)) ||
            ownerSet.Count != world.Characters.Count + world.Organizations.Count || !characters.Contains(world.ControlledCharacterId))
            throw new InvalidDataException("Invalid owners or player assignment.");
        ValidateSequences(world, notifiedSequences);
        if (processedIntents.Count != world.ProcessedIntentIds.Count)
            throw new InvalidDataException("Duplicate processed IDs.");
        var balances = new Dictionary<(string, string), long>();
        var ledgerByAction = GetLedgerByAction();
        ILookup<string, WorldEvent>? dungeonGatheringEvents = null;
        var settlementDays = world.SettlementDays.ToLookup(d=>d.Id,StringComparer.Ordinal);
        var consumption = world.SettlementConsumption.ToLookup(d=>d.Id,StringComparer.Ordinal);
        var workByAction = world.SectWorkReceipts.ToLookup(r => r.Id, StringComparer.Ordinal);
        var huntsByAction = world.HuntReceipts.ToLookup(r => r.Id, StringComparer.Ordinal);
        var procurementByAction = world.ProcurementReceipts.ToLookup(r => r.Id, StringComparer.Ordinal);
        var dungeonIssuance = world.Ledger.Where(e => e.From == "$dungeon").ToLookup(e => (e.To, e.ResourceId));
        var regenerationIssuance = world.Ledger.Where(e => e.From == "$regeneration").ToLookup(e => e.Tick);
        var orderAndMissionAccounts = world.Missions.Select(mission => MissionActions.Account(mission.Id)).ToHashSet(StringComparer.Ordinal);
        if (world.Time?.MarketOrders is { } market)
            foreach (var order in market.Orders.Values) orderAndMissionAccounts.Add(MarketOrders.Account(order.Id));
        bool villageRecruitment = world.DemoVillageRecruitment is not null;
        var villageRecruitmentIds = villageRecruitment && world.MemberRecruitments.Count > 0
            ? world.MemberRecruitments.Select(receipt => receipt.Id).ToHashSet(StringComparer.Ordinal) : null;
        bool demographicLabor = world.OrganizationLaborRules?.RecruitFromDemographics == true;
        Dictionary<string, LaborRecruitmentReceipt>? laborHires = null;
        HashSet<string>? laborWages = null;
        bool KnownAccount(string owner) => ownerSet.Contains(owner) || owner.StartsWith("$escrow:", StringComparison.Ordinal) ||
            orderAndMissionAccounts.Contains(owner) || PrivateHomeStorage.IsAccount(owner) || DemoStoragePouchRules.IsAccount(owner);
        HashSet<(string, string, bool)>? frontierPostings = null;
        DemoHomeStorage.PostingAudit? homeStorage = null;
        DemoStoragePouchActions.PostingAudit? pouchStorage = null;
        string? pouchItem = world.HexMap?.DemoStoragePouch?.ItemId;
        foreach (var entry in ledgerInSequence)
        {
            bool exactResourceBoundary = world.Time?.IndependentResourceEvents == true && entry.From == "$regeneration" &&
                entry.Tick == world.Time.DiscreteEvents!.WorldTime / DiscreteTime.SecondsPerStep(world);
            if (entry.Quantity <= 0 || string.IsNullOrWhiteSpace(entry.ResourceId) || entry.Tick < 0 || entry.Tick > world.Clock.Tick && !exactResourceBoundary || entry.From == entry.To)
                throw new InvalidDataException("Invalid ledger entry.");
            if (entry.Reason is SettlementActions.BarterPaymentReason or SettlementActions.BarterGoodsReason)
                SettlementActions.ValidateBarterReceipt(world, ledgerByAction[entry.ActionId]);
            if (entry.Reason == SettlementShopTaxes.PaymentReason && !settlementTaxActions.Contains(entry.ActionId))
                throw new InvalidDataException("Unbacked settlement purchase tax.");
            if (entry.Reason == DemoOrganizationFounding.Fee && !foundingActions.Contains(entry.ActionId))
                throw new InvalidDataException("An organization payment lacks its founding receipt.");
            if (entry.Reason == DemoClinicActions.OperatingReason &&
                world.LifeSystem?.Work.Any(work => work.Intent.Id == entry.ActionId && work.Service?.ClinicId is not null) != true &&
                !world.PaidServiceReceipts.Any(receipt => receipt.ActionId == entry.ActionId && receipt.Contract.ClinicId is not null))
                throw new InvalidDataException("Unbacked clinic operating supplies.");
            if (entry.Reason == DemoClinicActions.PrivateBuildReason &&
                world.HexMap?.PrivateClinics?.Any(clinic => clinic.Id == entry.ActionId) != true)
                throw new InvalidDataException("Unbacked private clinic construction.");
            if ((entry.From == DemoCropActions.HarvestSource || entry.Reason is DemoCropActions.PlantReason or DemoCropActions.HarvestReason) &&
                !cropActions.Contains(entry.ActionId))
                throw new InvalidDataException("Unbacked crop planting or harvest.");
            DemoFrontierCaravans.ValidateReservationEntries(world, entry);
            if (PrivateHomeStorage.IsAccount(entry.From) || PrivateHomeStorage.IsAccount(entry.To) ||
                entry.Reason is DemoHomeStorage.DepositReason or DemoHomeStorage.WithdrawalReason)
                (homeStorage ??= new(world, processedIntents)).Validate(entry);
            if (DemoStoragePouchActions.IsPosting(entry))
                (pouchStorage ??= new(world, processedIntents)).Validate(entry, balances);
            if (entry.ResourceId == pouchItem && pouchStorage?.LoadedBy(entry.From) == true &&
                balances.GetValueOrDefault((entry.From, entry.ResourceId)) <= entry.Quantity)
                throw new InvalidDataException("A loaded pouch holder cannot lose the last pouch.");
            if (!KnownAccount(entry.To) || (!KnownAccount(entry.From) && entry.From != "$genesis" && entry.From != "$alchemy" && entry.From != "$regeneration" && entry.From != "$dungeon" && entry.From != "$test-procurement" && entry.From != "$dungeon-herb" && entry.From != "$contribution" && entry.From != "$life-production" && entry.From != "$settlement-production" && entry.From != SettlementPopulationIncome.Source && entry.From != "$settlement-residents" && entry.From != "$external-market" && entry.From != "$recruitment" && entry.From != "$equipment-instance" && entry.From != DemoWildHuntingActions.Source && entry.From != DemoForageActions.Source && entry.From != DemoSpiritGenerators.Source && entry.From != DemoFrontierCommerceActions.ProductionSource && entry.From != DemoCropActions.HarvestSource))
                throw new InvalidDataException("Unknown ledger account.");
            if (entry.From == DemoFrontierCommerceActions.ProductionSource ||
                entry.Reason is DemoFrontierCommerceActions.ProductionReason or DemoFrontierCommerceActions.ConsumptionReason)
            {
                string account = entry.From == DemoFrontierCommerceActions.ProductionSource ? entry.To : entry.From;
                DemoFrontierCommerceActions.ValidatePosting(world, entry, balances.GetValueOrDefault((account, entry.ResourceId)),
                    frontierPostings ??= []);
            }
            if (entry.Reason == DemoForageActions.Reward && entry.From != DemoForageActions.Source)
                throw new InvalidDataException("Invalid wild food source");
            if (entry.Reason == DemoSpiritGenerators.Reason && entry.From != DemoSpiritGenerators.Source)
                throw new InvalidDataException("Invalid spirit generation source");
            if ((entry.Reason == "RecruitHouseholdStock" || villageRecruitment && entry.Reason == "MemberRecruitmentFee") &&
                villageRecruitmentIds?.Contains(entry.ActionId) != true)
                throw new InvalidDataException("Unbacked village recruitment money or household assets");
            if (demographicLabor && entry.Reason is "LaborRecruitmentFee" or OrganizationLaborActions.HouseholdTransfer)
            {
                laborHires ??= world.LaborRecruitments.ToDictionary(receipt => receipt.Id, StringComparer.Ordinal);
                if (!laborHires.TryGetValue(entry.ActionId, out var hire) || hire.Source is not { } source)
                    throw new InvalidDataException("Missing demographic labor recruitment.");
                var settlement = world.Settlements.Single(town => town.Id == hire.SettlementId);
                long held = balances.GetValueOrDefault((settlement.ResidentsAccountId, "spirit-stone"));
                long atHiring = entry.Reason == OrganizationLaborActions.HouseholdTransfer ? held : checked(held + source.HouseholdMoney);
                if (source.HouseholdMoney != atHiring / source.PopulationBefore)
                    throw new InvalidDataException("Invalid hired household money.");
            }
            if (demographicLabor && entry.Reason == "OrganizationLaborWages")
            {
                laborWages ??= world.LaborPayroll.Select(receipt => receipt.Id).ToHashSet(StringComparer.Ordinal);
                if (!laborWages.Contains(entry.ActionId)) throw new InvalidDataException("Unbacked organization wages.");
            }
            if (entry.Reason == "TravelRationConsumed" && (world.Time?.TravelRations is null || !characters.Contains(entry.From) ||
                entry.To != "consumed" || entry.ResourceId != "food" || entry.Quantity != 1))
                throw new InvalidDataException("Invalid travel ration consumption");
            if (entry.From == "$equipment-instance")
            {
                if(world.EquipmentDurability is null)throw new InvalidDataException("Equipment instance without durability rules");
            }
            else if (entry.From == DemoWildHuntingActions.Source)
            {
                if (world.HexMap?.DemoWildHunting?.Hunts.Count is null or 0)
                    throw new InvalidDataException("Wild hunting reward without history");
                // The exact issue and matching receipt are verified together by ValidateHistory.
            }
            else if (entry.From == DemoForageActions.Source)
            {
                if (world.HexMap?.DemoForage?.Harvests.Count is null or 0 || entry.Reason != DemoForageActions.Reward)
                    throw new InvalidDataException("Wild food reward without matching history");
            }
            else if (entry.From == "$recruitment")
            {
                if(world.MemberRecruitmentRules is null || villageRecruitment)
                    throw new InvalidDataException("Recruitment issuance without eligible rules");
            }
            else if (entry.From == "$external-market")
            {
                if(world.ExternalMarket is null)throw new InvalidDataException("External market issuance without market snapshot");
            }
            else if (entry.From == "$genesis")
            {
                if (entry.Tick != 0 || entry.Reason != "Genesis") throw new InvalidDataException("Invalid issuance.");
                if (entry.To.StartsWith("frontier-trade:", StringComparison.Ordinal) &&
                    entry.ActionId != entry.To + ":opening")
                    throw new InvalidDataException("Unbacked frontier trade opening assets.");
            }
            else if (entry.From is SettlementPopulationIncome.Source or DemoFrontierCommerceActions.ProductionSource or DemoCropActions.HarvestSource)
            {
                // Period, recipient and amount are validated against each source's own rules.
            }
            else if (entry.From == DemoSpiritGenerators.Source)
            {
                if (world.HexMap?.DemoSpiritGenerator?.Receipts.Count is null or 0)
                    throw new InvalidDataException("Spirit generation without a receipt");
            }
            else if (entry.From == "$settlement-residents")
            {
                var receipt = consumption[entry.ActionId].SingleOrDefault();
                if (world.SettlementDailyEconomy is null || receipt is null || entry.Reason != "SettlementConsumptionIncome" ||
                    entry.Tick != receipt.Tick || entry.ResourceId != "spirit-stone" || entry.Quantity != receipt.Income ||
                    !world.Settlements.Any(s => s.Id == receipt.SettlementId && s.OrganizationId == entry.To))
                    throw new InvalidDataException("Invalid settlement resident consumption income");
            }
            else if (entry.From == "$settlement-production")
            {
                if(world.SettlementOperationRules is not null ||
                    demographicLabor && settlementDays[entry.ActionId].Any(receipt => receipt.OwnerId is not null))
                {
                    var receipt=settlementDays[entry.ActionId].SingleOrDefault();
                    var settlement=world.Settlements.SingleOrDefault(s=>s.Id==receipt?.SettlementId);
                    if(receipt is null||settlement is null||entry.Tick!=receipt.Tick||entry.ResourceId!=receipt.Output||
                        !(entry.Reason=="SettlementProduced"&&entry.To==receipt.OwnerId&&entry.Quantity==receipt.Quantity||
                          entry.Reason=="SettlementProductionTax"&&entry.To==settlement.OrganizationId&&entry.Quantity==receipt.TaxQuantity))
                        throw new InvalidDataException("Invalid owned settlement production issuance");
                }
                else
                {
                if (world.SettlementRules is null || entry.Reason != "SettlementProduced" ||
                    settlementDays[entry.ActionId].Count(d => d.Tick == entry.Tick && d.Output == entry.ResourceId &&
                        d.Quantity == entry.Quantity && world.Settlements.Any(s => s.Id == d.SettlementId && s.OrganizationId == entry.To)) != 1 ||
                    ledgerByAction[entry.ActionId].Count(e => e.From == "$settlement-production") != 1)
                    throw new InvalidDataException("Invalid settlement production issuance");
                }
            }
            else if (entry.From == "$contribution")
            {
                var facilities = world.SectFacilities;
                bool earned = entry.Reason == "ContributionHuntReward" && huntsByAction[entry.ActionId].Any(r => r.Tick == entry.Tick && r.ActorId == entry.To && r.Contribution == entry.Quantity) || entry.Reason == "ContributionWorkReward" && workByAction[entry.ActionId].Any(r => r.Tick == entry.Tick && r.ActorId == entry.To && r.Success && r.Contribution == entry.Quantity);
                bool bought = entry.Reason == "ContributionPurchased" && facilities is not null && ledgerByAction[entry.ActionId].Count(e => e.Tick == entry.Tick && e.From == entry.To && e.To == facilities.OrganizationId && e.ResourceId == "spirit-stone" && e.Quantity == entry.Quantity && e.Reason == "ContributionPurchasePayment") == 1;
                if (facilities is null || entry.ResourceId != "contribution" || !earned && !bought || ledgerByAction[entry.ActionId].Count(e => e.From == "$contribution") != 1) throw new InvalidDataException("Invalid contribution issuance");
            }
            else if (entry.From == "$dungeon-herb")
            {
                var gatheringEvents = dungeonGatheringEvents ??= world.Events.Where(e => e.Kind == "DungeonGathered")
                    .ToLookup(e => e.ActionId, StringComparer.Ordinal);
                if (world.Dungeon is null || entry.ResourceId != "herb" || entry.Quantity != 1 || entry.Reason != "DungeonForaged" || !characters.Contains(entry.To) ||
                    !gatheringEvents[entry.ActionId].Any(e => e.Tick == entry.Tick && e.Detail == entry.To) ||
                    ledgerByAction[entry.ActionId].Count(e => e.From == "$dungeon-herb") != 1) throw new InvalidDataException("Invalid dungeon gathering issuance");
            }
            else if (entry.From == "$test-procurement")
            {
                if (world.TestProcurement is not { } procurement || entry.To != procurement.BuyerId || entry.ResourceId != "spirit-stone" || entry.Reason != "TestProcurementFunding" ||
                    !procurementByAction[entry.ActionId].Any(r => r.Tick == entry.Tick && r.Payment == entry.Quantity)) throw new InvalidDataException("Invalid test funding issuance");
            }
            else if (entry.From == "$dungeon")
            {
                var monster = world.Characters.SingleOrDefault(c => c.Id == entry.To);
                if (world.Dungeon is null || entry.Reason != "DungeonSpawnLoot" || monster is null ||
                    DungeonLoot.Definition(world, monster.MonsterKind, entry.ResourceId) is not { } drop ||
                    entry.Quantity < drop.MinimumQuantity || entry.Quantity > drop.MaximumQuantity ||
                    dungeonIssuance[(entry.To, entry.ResourceId)].Count() != 1)
                    throw new InvalidDataException("Invalid dungeon loot issuance");
            }
            else if (entry.From == "$regeneration")
            {
                var r = world.HerbRegeneration;
                if (r is null || entry.Tick <= 0 || entry.Tick % r.IntervalTicks != 0 || entry.ActionId != "regeneration:" + entry.Tick ||
                    entry.Reason != "Regenerated" || entry.To != "grove" || entry.ResourceId != "herb" || entry.Quantity > r.Amount ||
                    regenerationIssuance[entry.Tick].Count() != 1 ||
                    balances.GetValueOrDefault(("grove", "herb")) > r.Capacity - entry.Quantity) throw new InvalidDataException("Invalid regeneration issuance");
            }
            else if (entry.From == "$life-production")
            {
                var receipt=world.LifeSystem?.Receipts.SingleOrDefault(r=>r.ActionId==entry.ActionId);
                var recipe=world.LifeSystem?.Recipes.SingleOrDefault(r=>r.Id==receipt?.RecipeId);
                if(receipt is null || recipe is null || entry.Quantity!=1 || entry.Reason!="LifeProduced" || entry.ResourceId!=receipt.Output || entry.To!=receipt.ActorId || entry.Tick!=receipt.Tick ||
                    ledgerByAction[entry.ActionId].Count(e=>e.From=="$life-production")!=1 || recipe.Inputs.Any(p=>!ledgerByAction[entry.ActionId].Any(e=>e.To=="consumed"&&e.ResourceId==p.Key&&e.Quantity==p.Value&&e.Reason=="LifeConsumed"&&e.Sequence<entry.Sequence)))
                    throw new InvalidDataException("Invalid life production issuance");
            }            else if (entry.From == "$alchemy")
            {
                if (entry.Reason != "Brewed" || entry.ResourceId != "pill" || entry.Quantity != 1 ||
                    ledgerByAction[entry.ActionId].Count(e => e.From == "$alchemy") != 1 ||
                    !ledgerByAction[entry.ActionId].Any(e => e.To == "consumed" && e.ResourceId == "herb" && e.Quantity == rules.HerbsPerPill && e.Sequence < entry.Sequence))
                    throw new InvalidDataException("Invalid production issuance.");
            }
            else
            {
                var key = (entry.From, entry.ResourceId);
                balances[key] = checked(balances.GetValueOrDefault(key) - entry.Quantity);
                if (balances[key] < 0) throw new InvalidDataException("Negative inventory.");
            }
            var recipient = (entry.To, entry.ResourceId);
            balances[recipient] = checked(balances.GetValueOrDefault(recipient) + entry.Quantity);
        }
        var tasks = world.Scheduled;
        if (tasks.Select(t => t.Intent.Id).Distinct().Count() != tasks.Count)
            throw new InvalidDataException("Duplicate scheduled action.");
        foreach (var task in tasks)
        {
            if (task.Intent.Kind == ActionKind.Travel)
            {
                if ((task.DueAtSeconds is {} due?due<world.Time!.DiscreteEvents!.WorldTime:task.DueTick<=world.Clock.Tick) || !processedIntents.Contains(task.Intent.Id)) throw new InvalidDataException("Invalid travel timing");
                continue;
            }
            if ((task.DueAtSeconds is {} deadline?deadline<world.Time!.DiscreteEvents!.WorldTime:task.DueTick<=world.Clock.Tick) || !processedIntents.Contains(task.Intent.Id) ||
                task.Intent.Kind != ActionKind.ConstructBuilding && !ownerSet.Contains(task.Intent.TargetId) &&
                HexBuildingActions.CompletedMine(world, task.Intent) is null || task.Intent.Quantity <= 0 ||
                Inventory.Balance(world, ActionExecutor.Escrow(task.Intent.Id), task.Intent.ResourceId) !=
                    (decimal)task.Intent.Quantity+(task.Intent.Kind==ActionKind.ConstructBuilding ?
                        world.Time?.ActionRuntime?.Reservations.GetValueOrDefault(task.Intent.Id+":construction-wage")?.Remaining ?? 0 : 0))
                throw new InvalidDataException("Invalid scheduled reservation.");
        }
        foreach (var pair in balances.Where(p => p.Key.Item1.StartsWith("$escrow:", StringComparison.Ordinal) && p.Value != 0))
            if (!tasks.Any(t => ActionExecutor.Escrow(t.Intent.Id) == pair.Key.Item1 && t.Intent.ResourceId == pair.Key.Item2 && t.Intent.Quantity == pair.Value) &&
                world.LifeSystem?.Work.Any(t => ActionExecutor.Escrow(t.Intent.Id) == pair.Key.Item1 && t.Inputs.GetValueOrDefault(pair.Key.Item2) == pair.Value ||
                    t.Service is { } c && PaidLifeServices.Account(t.Intent.Id) == pair.Key.Item1 && pair.Key.Item2 == "spirit-stone" && pair.Value == c.Fee) != true &&
                world.Time?.ActionRuntime?.Reservations.Values.Where(r=>r.Account==pair.Key.Item1&&r.ResourceId==pair.Key.Item2).Sum(r=>r.Remaining)!=pair.Value &&
                !DemoFrontierCaravans.OwnsReservation(world, pair.Key.Item1, pair.Key.Item2, pair.Value))
                throw new InvalidDataException("Orphaned reservation.");
        try { EconomyIntegrity.Validate(world, ledgerByAction); }
        catch (OverflowException error) { throw new InvalidDataException("Economy arithmetic overflow.", error); }
        AdvancementIntegrity.Validate(world);
        CombatIntegrity.Validate(world);
        SocialIntegrity.Validate(world);
        OrganizationMemberTreatmentActions.Validate(world, loadLedgerByAction);
        NonAggressionPacts.ValidateHistory(world, processedIntents);
    }

    private static void ValidateSequences(WorldState world, HashSet<long>? notifiedSequences)
    {
        long end = world.NextSequence;
        long total = (long)world.Ledger.Count + world.Events.Count + world.Pending.Count + world.Scheduled.Count;
        // The bitmap costs at most one byte per checked entry. Sparse histories keep the hash set.
        var dense = end is > 0 and <= int.MaxValue && end <= 8 * total ? new BitArray((int)end) : null;
        var sparse = dense is null ? new HashSet<long>((int)Math.Min(total, int.MaxValue)) : null;
        foreach (var entry in world.Ledger) Check(entry.Sequence);
        foreach (var entry in world.Events)
        {
            Check(entry.Sequence);
            if (notifiedSequences is { Count: > 0 } && entry.Kind == "ResourceRegenerated") notifiedSequences.Remove(entry.Sequence);
        }
        if (notifiedSequences is { Count: > 0 }) throw new InvalidDataException("Invalid world notification source or recipient");
        foreach (var entry in world.Pending) Check(entry.Sequence);
        foreach (var entry in world.Scheduled) Check(entry.Sequence);

        void Check(long sequence)
        {
            if (sequence <= 0 || sequence >= end)
                throw new InvalidDataException("Invalid sequence state.");
            if (dense is not null)
            {
                int index = (int)sequence;
                if (dense[index]) throw new InvalidDataException("Invalid sequence state.");
                dense[index] = true;
            }
            else if (!sparse!.Add(sequence))
                throw new InvalidDataException("Invalid sequence state.");
        }
    }

    private static IEnumerable<LedgerEntry> LedgerInSequenceOrder(List<LedgerEntry> ledger)
    {
        for (int i = 1; i < ledger.Count; i++)
        {
            if (ledger[i].Sequence < ledger[i - 1].Sequence)
                return ledger.OrderBy(entry => entry.Sequence).ToArray();
        }
        return ledger;
    }
}






