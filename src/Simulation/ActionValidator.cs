using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class ActionValidator
{
    internal const string PersonalSavingsError = "自主購買須保留目前設定的錢財。";

    public static string? Validate(WorldState world, ActionIntent intent)
        => ValidateCore(world, intent, true);

    internal static string? ValidateQueued(WorldState world, QueuedIntent queued)
        => ValidateCore(world, queued.Intent, true, autonomous: queued.PlayerAutonomy);

    internal static string? ValidateForTravel(WorldState world, ActionIntent intent)
        => ValidateCore(world, intent, false);

    internal static string? ValidateDecision(WorldState world, ActionIntent intent, IReadOnlyDictionary<string, CharacterState> actors,
        IReadOnlyDictionary<string, ActionPointBudget>? budgets)
        => ValidateCore(world, intent, true, actors: actors, budgets: budgets, autonomous: true);
    // Called only by the resolver for an already-paid, accepted deferred activity.
    internal static string? ValidateAcceptedCompletion(WorldState world,ActionIntent intent)
        =>ValidateCore(world,intent,true,world.Time?.PlayerControl is null);

    private static string? ValidateCore(WorldState world, ActionIntent intent, bool checkLocation, bool checkControl = true,
        IReadOnlyDictionary<string, CharacterState>? actors = null, IReadOnlyDictionary<string, ActionPointBudget>? budgets = null,
        bool autonomous = false)
    {
        if (string.IsNullOrWhiteSpace(intent.Id) || intent.Id.StartsWith("$", StringComparison.Ordinal)) return "Invalid intent ID";
        if(world.Time?.ActionRuntime is not null&&intent.Id.StartsWith("service-work:",StringComparison.Ordinal))return "R2 reserves service-work: IDs for provider AP charges";
        if (!Enum.IsDefined(intent.Source)) return "Invalid decision source";
        if (WorldPeriodEvents.Enabled(world) && intent.Source == DecisionSource.Player && !TimeActions.IsBattleCommand(intent.Kind) &&
            world.Time!.CompletingActionId != intent.Id && world.Time.DiscreteEvents!.Pending.Any(e =>
                e.DueAt == world.Time.DiscreteEvents.WorldTime && e.Version == world.Time.DiscreteEvents.Versions[e.CorrelationId] &&
                e.Kind is not (SimulationEventKind.Signal or SimulationEventKind.DecisionRetry or SimulationEventKind.DecisionDrain)))
            return "同時刻世界事件尚未結算，請先繼續事件佇列";
        if(world.Time?.DiscreteEvents is {} boundary&&boundary.WorldTime/DiscreteTime.SecondsPerStep(world)>world.Clock.Tick&&world.Time.CompletingActionId!=intent.Id)return "同時刻相容事件尚未完成，請先繼續事件佇列";
        if (!WorldPeriodEvents.Enabled(world) && world.Time?.DiscreteEvents is { } precise && precise.WorldTime % DiscreteTime.SecondsPerStep(world) != 0 &&
            !MortalTrainingActions.Handles(intent.Kind) && !TimeActions.IsBattleCommand(intent.Kind)&&
            !(world.Time!.IndependentLifeEvents&&(LifeActions.IsWork(intent.Kind)||intent.Kind==ActionKind.RequestLifeService))&&
            !(world.Time.IndependentScheduledEvents&&intent.Kind is not (ActionKind.Engage or ActionKind.ExploreDungeon)&&(intent.Kind!=ActionKind.Rest||world.Time.IndependentRecoveryEvents)))
            return $"R1相容限制：非整{DiscreteTime.SecondsPerStep(world)}秒邊界暫只接受修練；其他行動須先明確推進至相容邊界，避免縮短工期";
        if (intent.Kind is not (ActionKind.SettlementBuy or ActionKind.SettlementSell or ActionKind.SettlementBarter) &&
            intent.SettlementShopId is not null) return "Unexpected settlement shop selection";
        if (intent.Kind != ActionKind.SettlementBarter && intent.BarterPayment is not null)
            return "Unexpected barter payment";
        if (intent.Kind != ActionKind.BuildSettlement && intent.SettlementBuildPosition is not null) return "Unexpected settlement build position";
        if (intent.EquipmentSwap is not null &&
            (intent.Kind != ActionKind.EquipCraftedItem || intent.Source != DecisionSource.Player || autonomous))
            return "須由本人明確指定更換的裝備格。";
        if (intent.ActorId is null) return "Unknown actor";
        var actor = actors is null ? world.Characters.SingleOrDefault(c => c.Id == intent.ActorId) : actors.GetValueOrDefault(intent.ActorId);
        if (actor is null) return "Unknown actor";
        if (EquipmentProtection.Blocks(actor, intent, autonomous || intent.Source == DecisionSource.Npc))
            return "裝備已鎖定，請手動解鎖後再更換或移轉。";
        var reserves = (autonomous || intent.Source == DecisionSource.Npc) && world.Time?.CompletingActionId != intent.Id &&
            actor.InventoryGoals is { Count: > 0 } ? actor : null;
        if (reserves is not null && WouldSpendPersonalTradeReserve(world, reserves, intent))
            return "自主交易須保留目前的個人庫存目標。";
        if (DemoStoragePouchActions.BlocksOutbound(world, intent)) return "須先取出袋內物品，再移轉最後一個儲物袋。";
        if (DemoNaturalDeath.IsDead(actor)) return "角色已壽終，無法行動。";
        if(EquipmentRepairActions.Busy(world,intent.ActorId))return "Actor awaiting equipment repair";
        if(EquipmentRepairActions.Locked(world,intent.ResourceId))return "Equipment reserved for repair";
        if(checkControl&&intent.Source==DecisionSource.Player&&(PlayerControl.NeedsSelection(world)||!PlayerControl.IsControlled(world,intent.ActorId)))return world.Time?.PlayerControl is null?"Actor is not player controlled":"Actor lacks current player control; select a qualified character";
        if(checkControl&&intent.Source==DecisionSource.Npc&&PlayerControl.IsControlled(world,intent.ActorId))return "Actor is not AI controlled";
        if (actor.Health == 0 && !(world.LifeSystem is not null && actor.SeverelyInjured && (intent.Kind == ActionKind.TreatSevereInjury || intent.Kind == ActionKind.RequestLifeService && intent.ResourceId == "severe-injury"))) return "Actor incapacitated";
        if (intent.Plan is not null && (intent.Plan.ActorId != intent.ActorId || intent.Plan.Steps.Count == 0 ||
            intent.Plan.Steps[0] != intent.Kind || intent.Plan.Steps.Any(s => !Enum.IsDefined(s)) ||
            !DemoTravelMeals.ValidContinuation(world, intent.Plan) || !DemoTravelMeals.MatchesDetour(world, intent)))
            return "Invalid plan";
        if (intent.Kind == ActionKind.UseCombatMedicine) return LifeActions.Validate(world, intent);
        if (intent.Kind is ActionKind.SetBoardAutoCombat or ActionKind.SetBoardAutoRetreat)
            return BoardBattleActions.ValidateAutoSetting(world, intent);
        if (intent.Kind == ActionKind.BoardTurn) return BoardBattleActions.Validate(world, intent);
        if (world.MedicineOnly && (intent.ResourceId == "pill" || intent.Kind is ActionKind.Cultivate or ActionKind.Breakthrough or ActionKind.Heal or ActionKind.CombatHeal or ActionKind.PowerStrike)) return "Pills removed; former pill-consuming actions paused";
        if (world.MortalTrainingWork.Any(t => t.Intent.ActorId == intent.ActorId)) return "Actor busy in mortal training";
        if(world.Time?.MarketOrders?.Commands.Any(c=>c.Intent.ActorId==intent.ActorId)==true)return "Actor busy in market operation";
        if (world.LifeSystem?.Work.Any(t=>t.Intent.ActorId==intent.ActorId)==true) return "Actor busy in life work";
        if (world.LifeSystem?.Work.Any(t => t.Service?.ClientId == intent.ActorId) == true) return "Actor awaiting commissioned service";
        if (intent.Kind != ActionKind.RequestLifeService && (intent.ServiceMaterials is not null || intent.ClinicId is not null)) return "Unexpected service payload";
        if (!world.AlchemyEnabled && (intent.Kind is ActionKind.Brew or ActionKind.SectBrew || intent.Kind == ActionKind.AcceptSectWork && intent.ResourceId == "pill")) return "Alchemy disabled in this test world";
        if (intent.Kind == ActionKind.CraftLifeItem && (autonomous || intent.Source == DecisionSource.Npc) &&
            world.LifeSystem?.Recipes.Any(recipe => recipe.Id == intent.ResourceId && recipe.ManualOnly) == true)
            return "此配方須由本人選擇製作。";
        if (intent.BoardTurn is not null) return "Unexpected board order payload";
        if (BoardBattleActions.Participant(world, intent.ActorId)) return "Actor in board battle";
        var timeError = TimeActions.Validate(world, intent, budgets);
        if (timeError is not null) return timeError;
        var staminaError = StaminaActions.Validate(world, intent);
        if (staminaError is not null) return staminaError;
        if (MortalTrainingActions.Handles(intent.Kind)) return MortalTrainingActions.Validate(world, intent);
        if(intent.Kind==ActionKind.RepairEquipment)return EquipmentRepairActions.Validate(world,intent);
        if (intent.Kind == ActionKind.RequestLifeService) return CombatActions.Active(world, intent.ActorId) is not null
            ? "Client in combat" : PaidLifeServices.Validate(world, intent, reserves);
        if (LifeActions.Handles(intent.Kind)) return LifeActions.Validate(world, intent);
        if (CombatActions.Handles(intent.Kind)) return CombatActions.Validate(world, intent);
        if (CombatActions.Active(world, intent.ActorId) is not null) return "Actor in combat";
        if (world.Scheduled.Any(t => t.Intent.ActorId == intent.ActorId && t.Intent.Kind == ActionKind.Travel)) return "Actor traveling";
        if (intent.Kind == ActionKind.EatFood) return DemoEssenceActions.Validate(world, actor, intent);
        if (ExplorationIntelligence.Handles(intent.Kind)) return ExplorationIntelligence.Validate(world, actor, intent);
        if (intent.Kind == ActionKind.FirstRealmBreakthrough) return DemoBreakthroughActions.Validate(world, intent);
        if (intent.Kind == ActionKind.HuntSmallGame) return DemoWildHuntingActions.Validate(world, intent);
        if (intent.Kind == ActionKind.GatherWildFood) return DemoForageActions.Validate(world, intent);
        if (DemoCropActions.Handles(intent.Kind)) return DemoCropActions.Validate(world, intent, actor);
        if (intent.Kind == ActionKind.ChangeAttachedResidence) return DemoAttachedVillages.ValidateResidence(world, intent, actor);
        if (DemoHomeStorage.Handles(intent.Kind)) return DemoHomeStorage.Validate(world, intent, actor);
        if (DemoStoragePouchActions.Handles(intent.Kind)) return DemoStoragePouchActions.Validate(world, intent, actor);
        if (intent.Kind == ActionKind.OpenPrivateClinic) return DemoClinicActions.ValidateOpening(world, intent, actor);
        if (intent.Kind == ActionKind.Rest) return null;
        if(MarketOrders.Handles(intent.Kind))return MarketOrders.Validate(world,intent,reserves);
        if (intent.Kind == ActionKind.Wait) return world.Time?.ActionDriven is null || intent.TargetId != intent.ActorId || intent.ResourceId != "time" ||
            intent.Quantity != 1 || intent.DurationTicks != 0 || intent.MissionId is not null ? "Invalid wait action" : null;
        if(intent.Kind==ActionKind.InvestSettlementPopulation)return PopulationInvestmentActions.Validate(world,intent);
        if(OrganizationLaborActions.Handles(intent.Kind))return OrganizationLaborActions.Validate(world,intent);
        if (ExternalMarketActions.Handles(intent.Kind)) return ExternalMarketActions.Validate(world,intent,reserves);
        if (SettlementActions.Handles(intent.Kind)) return SettlementActions.Validate(world, intent, reserves);
        if (intent.Kind == ActionKind.Travel) return TravelActions.Validate(world, intent);
        if (HexBuildingActions.Handles(intent.Kind)) return HexBuildingActions.Validate(world, intent,checkLocation);
        if (intent.Kind == ActionKind.Transfer && intent.ResourceId == "contribution") return "Contribution is non-transferable";
        bool mining = HexBuildingActions.CanMine(world, intent) || DemoSpiritDeposits.CanGather(world, actor, intent);
        if (!mining && world.SectFacilities is not null && (intent.Kind is ActionKind.Gather or ActionKind.Brew) && !(intent.Kind==ActionKind.Gather&&world.HexMap?.Regional is {} topology&&actor.RegionId!=topology.Regions[0].Id)) return "Sect facilities require accepted sect work";
        if (checkLocation && world.DemoMapEnabled && TravelActions.RequiredLocation(intent.Kind) is { } location &&
            actor.DemoLocationId != location &&
            !mining && !HexBuildingActions.HasService(world, actor, location)) return "Action requires demo location: " + location;
        if (intent.Kind == ActionKind.ExploreDungeon) return DungeonActions.Validate(world, intent);
        if (PartyActions.Handles(intent.Kind)) return PartyActions.Validate(world, intent);
        if (intent.Kind == ActionKind.AcceptHunt) return HuntActions.Validate(world, intent);
        if (SectFacilityActions.Handles(intent.Kind)) return SectFacilityActions.Validate(world, intent);
        if (GovernanceActions.Handles(intent.Kind)) return GovernanceActions.Validate(world, intent);
        if (SocialActions.Handles(intent.Kind)) return SocialActions.Validate(world, intent);
        if (MissionActions.IsMission(intent.Kind)) return MissionActions.Validate(world, intent);
        if (AdvancementActions.Handles(intent.Kind)) return AdvancementActions.Validate(world, intent);
        if (intent.MissionId is not null)
        {
            var mission = world.Missions.SingleOrDefault(m => m.Id == intent.MissionId);
            if (mission is null || mission.Status != MissionStatus.Active || mission.DeadlineTick <= world.Clock.Tick || !mission.IsAcceptedBy(intent.ActorId)) return "Mission plan unavailable";
            long duration = ProductionActions.Duration(world, intent.Kind);
            if (duration >= mission.DeadlineTick - world.Clock.Tick - 1) return "Mission plan cannot finish before deadline";
        }
        if (intent.Kind != ActionKind.Transfer) return ProductionActions.Validate(world, intent, reserves);
        if (intent.TargetId == intent.ActorId) return "Self transfer is not allowed";
        if (DemoSpiritDeposits.IsDepositAccount(intent.TargetId)) return "地質礦藏無法存入貨物。";
        if (!world.Characters.Any(c => c.Id == intent.TargetId) && !world.Organizations.Any(o => o.Id == intent.TargetId)) return "Unknown recipient";
        if (string.IsNullOrWhiteSpace(intent.ResourceId) || intent.Quantity <= 0) return "Invalid resource or quantity";
        if (intent.DurationTicks < 0 || intent.DurationTicks > long.MaxValue - world.Clock.Tick) return "Invalid duration";
        if (Inventory.Balance(world, intent.ActorId, intent.ResourceId) < intent.Quantity) return "Insufficient resources";
        if (EquipmentSlots.Contains(actor, intent.ResourceId)) return "Unequip item before transferring it";
        if (!InventoryCapacity.CanReceive(world, intent.TargetId, intent.ResourceId, intent.Quantity)) return "Recipient capacity exceeded";
        return null;
    }

    private static bool WouldSpendPersonalTradeReserve(WorldState world, CharacterState actor, ActionIntent intent)
    {
        if (intent.OrganizationId is not null && (intent.Kind is ActionKind.PlaceMarketSell or ActionKind.ExternalMarketSell)) return false;
        var (item, quantity) = intent.Kind switch
        {
            ActionKind.Sell or ActionKind.PlaceMarketSell or ActionKind.SettlementSell or ActionKind.ExternalMarketSell =>
                (intent.ResourceId, intent.Quantity),
            ActionKind.SettlementBarter when intent.BarterPayment is { } payment => (payment.Item, payment.Quantity),
            _ => (null, 0L)
        };
        if (item is null || quantity <= 0) return false;
        long reserve = InventoryGoal.MinimumHeld(actor, item);
        if (reserve <= 0) return false;
        long balance = Inventory.Balance(world, actor.Id, item);
        return balance < reserve || quantity > balance - reserve;
    }

    internal static bool WouldSpendPersonalSavings(CharacterState? actor, long cash, long price) =>
        WouldSpendPersonalStock(actor, "spirit-stone", cash, price);

    internal static bool WouldSpendPersonalStock(CharacterState? actor, string item, long available, long cost)
    {
        if (actor is null) return false;
        long minimum = InventoryGoal.MinimumHeld(actor, item);
        return minimum > 0 && cost > available - minimum;
    }
}




