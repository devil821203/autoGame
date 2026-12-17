using Cultivation.Domain;

namespace Cultivation.Simulation;

public sealed partial class SimulationEngine
{
    private bool StopForControlSelection()
    {
        if(!PlayerControl.NeedsSelection(state))return false;
        state.PlayerAutoSchedule=false;LastAdvance=new(state.Time!.DiscreteEvents!.WorldTime,0,0,AdvanceStopReason.ControlRequired,"請選擇有資格的角色；若無人可控，可讀檔或開新局");return true;
    }
    public bool RequiresControlSelection {get{lock(gate)return PlayerControl.NeedsSelection(state);}}
    public string? SetPlayerEquipmentProtection(string actorId, string equipmentId, bool protect)
    {
        lock (gate)
        {
            if (!PlayerControl.IsControlled(state, actorId) || PlayerControl.NeedsSelection(state))
                return "目前無法操作該角色的裝備鎖定";
            int index = state.Characters.FindIndex(actor => actor.Id == actorId);
            var actor = state.Characters[index];
            if (!EquipmentProtection.IsOwnedInstance(state, actor, equipmentId))
                return "只能鎖定或解鎖自己持有的裝備";
            var locked = (actor.ProtectedEquipment ?? []).ToHashSet(StringComparer.Ordinal);
            bool changed = protect ? locked.Add(equipmentId) : locked.Remove(equipmentId);
            if (changed)
                state.Characters[index] = actor with
                {
                    ProtectedEquipment = locked.Count == 0 ? null : locked.Order(StringComparer.Ordinal).ToArray()
                };
            return null;
        }
    }

    public string? SetPlayerBoardTechniques(string actorId, IReadOnlyList<string> techniques)
    {
        ArgumentNullException.ThrowIfNull(techniques);
        var settings = techniques.ToArray();
        lock (gate)
        {
            if (!PlayerControl.IsControlled(state, actorId) || PlayerControl.NeedsSelection(state))
                return "目前無法替此角色配置技能";
            if (!BoardTechniques.CanReconfigure(state, actorId))
                return "戰鬥期間無法變更技能配置";
            int index = state.Characters.FindIndex(actor => actor.Id == actorId);
            var actor = state.Characters[index];
            if (!BoardTechniques.ValidLoadout(state, actor, settings))
                return "技能未習得、無法配置或超過技能格容量";
            state.Characters[index] = actor with { ConfiguredBoardTechniques = settings };
            return null;
        }
    }

    public string? SetPlayerMedicineShortcut(string actorId, int slot, string? itemId)
    {
        lock (gate)
        {
            if (!PlayerControl.IsControlled(state, actorId) || PlayerControl.NeedsSelection(state))
                return "目前無法替此角色配置藥物";
            if (!BoardTechniques.CanReconfigure(state, actorId))
                return "戰鬥期間無法變更藥物快捷格";
            if (state.LifeSystem is not { } life || slot < 1 || slot > life.MedicineShortcutSlots)
                return "沒有此藥物快捷格";
            int index = state.Characters.FindIndex(actor => actor.Id == actorId);
            var actor = state.Characters[index];
            if (actor.LifeSkills is null || itemId is not null &&
                (!life.SupportsMedicine(itemId) || Inventory.Balance(state, actorId, itemId) < 1))
                return "只能配置目前持有且可使用的藥物";
            var shortcuts = new SortedDictionary<int, string>(actor.MedicineShortcuts ?? []);
            if (itemId is null) shortcuts.Remove(slot);
            else shortcuts[slot] = itemId;
            state.Characters[index] = actor with { MedicineShortcuts = shortcuts.Count > 0 ? shortcuts : null };
            return null;
        }
    }

    public string? SetPlayerPrimaryTrainingMethod(string actorId, string? methodId)
    {
        lock (gate)
        {
            if (MethodTraining.PrimaryMethodChangeError(state, actorId, methodId) is { } error) return error;
            int index = state.Characters.FindIndex(actor => actor.Id == actorId);
            var actor = state.Characters[index];
            if (actor.PrimaryTrainingMethodId == methodId) return null;
            state.Characters[index] = actor with { PrimaryTrainingMethodId = methodId };
            if (state.PlayerAutoSchedule) EventDecisions.Request(state, actorId, DecisionTrigger.PlayerAutonomy);
            return null;
        }
    }

    public static string? TrainingCancellationError(WorldState world, string actorId)
    {
        if (!PlayerControl.IsControlled(world, actorId) || PlayerControl.NeedsSelection(world))
            return "只能停止目前操控角色的修練。";
        if (!BoardTechniques.CanReconfigure(world, actorId))
            return "戰鬥中無法停止並重設主修。";
        if (world.Time?.DiscreteEvents is { } time && world.MortalTrainingWork.Any(work => work.Intent.ActorId == actorId &&
            work.DueAtSeconds is long due && due <= time.WorldTime))
            return "目前修練段落已到結算時間，請先處理同一時刻的事件。";
        return world.MortalTrainingWork.Any(work => work.Intent.ActorId == actorId) ||
            world.Pending.Any(item => item.Intent.ActorId == actorId && MortalTrainingActions.Handles(item.Intent.Kind))
            ? null : "目前沒有修練可停止。";
    }

    public string? CancelPlayerTraining(string actorId)
    {
        lock (gate)
        {
            if (TrainingCancellationError(state, actorId) is { } error) return error;
            var updated = WorldCodec.Clone(state);
            MortalTrainingActions.CancelPlayerWork(updated, actorId);
            WorldIntegrity.Validate(updated);
            state = updated;
            return null;
        }
    }

    public void SetPlayerAutonomousPriorities(string actorId, IReadOnlyList<AutonomousPriority> priorities)
        => SavePlayerStrategy(actorId, priorities, goals: null);

    public void SavePlayerStrategy(string actorId, IReadOnlyList<AutonomousPriority> priorities, IReadOnlyList<InventoryGoal>? goals)
        => SavePlayerStrategy(actorId, priorities, goals, foodPreference: null);

    public void SavePlayerStrategy(string actorId, IReadOnlyList<AutonomousPriority> priorities,
        IReadOnlyList<InventoryGoal>? goals, DemoFoodPreference? foodPreference)
    {
        ArgumentNullException.ThrowIfNull(priorities);
        var settings = priorities.ToArray();
        AutonomousPriority.Validate(settings);
        var targets = goals?.OrderBy(goal => goal?.Horizon).ToArray();
        if (foodPreference is { } choice && !Enum.IsDefined(choice)) throw new ArgumentOutOfRangeException(nameof(foodPreference));
        lock (gate)
        {
            if (!PlayerControl.IsControlled(state, actorId) || PlayerControl.NeedsSelection(state))
                throw new InvalidOperationException("Only the current available player character can change these settings.");
            if (targets is not null) InventoryGoal.Validate(targets, state.Items);
            int index = state.Characters.FindIndex(actor => actor.Id == actorId);
            var actor = state.Characters[index];
            state.Characters[index] = actor with { AutonomousPriorities = settings, InventoryGoals = targets ?? actor.InventoryGoals,
                FoodPreference = foodPreference ?? actor.FoodPreference };
            if (state.PlayerAutoSchedule)
                EventDecisions.Request(state, actorId, DecisionTrigger.PlayerAutonomy);
        }
    }
    public ActionResult SwitchControlledCharacter(string target,bool paused)
    {
        lock(gate){var before=state;state=WorldCodec.Clone(state);try{string? error=PlayerControl.Switch(state,target,paused);if(error is not null){state=before;return new("control-switch",false,error);}WorldIntegrity.Validate(state);return new("control-switch",true,"已切換角色；世界仍暫停，自主排程已關閉");}catch{state=before;throw;}}
    }
    // Trusted simulation/test integration, not a player action or an arbitrary-NPC grant button.
    public bool RevokeControlGrant(string actorId,string reason)
    {
        lock(gate){var before=state;state=WorldCodec.Clone(state);try{bool changed=PlayerControl.Revoke(state,actorId,reason);WorldIntegrity.Validate(state);return changed;}catch{state=before;throw;}}
    }
}
