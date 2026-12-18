using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class ActionRuntimeIntegrity
{
    internal static void Validate(WorldState w, IReadOnlyDictionary<(string ActionId, string ActorId), int> charges,
        IReadOnlySet<string> processedIntents, Func<string, IEnumerable<LedgerEntry>> receiptsFor)
    {
        if(w.Time?.ActionRuntime is not {} runtime)return;
        if(w.Time.DiscreteEvents is not {} events||runtime.FormatVersion!=1||runtime.Actions is null||runtime.Reservations is null||runtime.Capacities is null)
            throw new InvalidDataException("Invalid R2 runtime/version; seconds mode required");
        if(runtime.Actions.Values.Any(a=>a is null)||runtime.Reservations.Values.Any(r=>r is null)||runtime.Capacities.Values.Any(p=>p is null))
            throw new InvalidDataException("Null entry in R2 action/reservation/capacity snapshot");
        var actors=new Dictionary<string,CharacterState>(StringComparer.Ordinal);
        foreach (var actor in w.Characters)
            if (actor is null || string.IsNullOrWhiteSpace(actor.Id) || !actors.TryAdd(actor.Id,actor))
                throw new InvalidDataException("Invalid or duplicate R2 character ID");
        var owners=actors.Keys.Concat(w.Organizations.Select(o=>o.Id)).ToHashSet(StringComparer.Ordinal);
        // The command receipts below use outcome events. Each action's transition history is checked separately.
        var receiptActions = runtime.Actions
            .Where(pair => (pair.Value.Phase is ActionPhase.Completed or ActionPhase.Failed) &&
                ChecksEventReceipt(pair.Value.Kind))
            .Select(pair => pair.Key)
            .ToHashSet(StringComparer.Ordinal);
        var receiptEvents = receiptActions.Count == 0 ? Enumerable.Empty<WorldEvent>() :
            w.Events.Where(e => e.Kind != "ActionPhaseChanged" &&
                e.ActionId is not null && receiptActions.Contains(e.ActionId));
        var actionEvents = receiptEvents.ToLookup(e => e.ActionId, StringComparer.Ordinal);
        var activeWorkIds = (w.Time.EquipmentRepair?.Work.Select(task => task.Intent.Id) ?? [])
            .Concat(w.Time.MarketOrders?.Commands.Select(task => task.Intent.Id) ?? [])
            .Concat(w.MortalTrainingWork.Select(task => task.Intent.Id))
            .Concat(w.LifeSystem?.Work.Select(task => task.Intent.Id) ?? [])
            .Concat(w.Scheduled.Where(item => item.Intent.Kind == ActionKind.Travel).Select(item => item.Intent.Id))
            .ToHashSet(StringComparer.Ordinal);
        var scheduledWork = w.Scheduled
            .Where(item => item.Intent.Kind is ActionKind.Transfer or ActionKind.LearnMethod or ActionKind.Gather or
                ActionKind.SectGather or ActionKind.ConstructBuilding)
            .Select(item => (item.Intent.Id, item.Intent.Kind))
            .ToHashSet();
        var deferredWork = w.Time.Deferred
            .Where(item => UsesDeferredWork(item.Intent.Kind))
            .Select(item => (item.Intent.Id, item.Intent.Kind))
            .ToHashSet();
        var scheduledByAction = w.Scheduled.ToLookup(work => work.Intent.Id, StringComparer.Ordinal);
        var deferredByAction = w.Time.Deferred.ToLookup(work => work.Intent.Id, StringComparer.Ordinal);
        var deliveries = w.Deliveries.ToLookup(delivery => delivery.ActionId, StringComparer.Ordinal);
        var trades = w.Trades.ToLookup(trade => trade.ActionId, StringComparer.Ordinal);
        var organizations = w.Organizations.Select(organization => organization.Id).ToHashSet(StringComparer.Ordinal);
        var itemIds = w.Items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        bool Owner(string id)=>owners.Contains(id);
        foreach(var pair in runtime.Actions)
        {
            var action = pair.Value;
            bool hasCharge = charges.TryGetValue((action.Id, action.ActorId), out int charged);
            bool freeAction = action.Kind == ActionKind.Wait && w.Time.ActionDriven?.WaitActionPoints == 0 ||
                action.Kind == ActionKind.Rest && w.Time.ActionDriven?.RestActionPointsPerStep is > 0;
            if(pair.Key!=action.Id||string.IsNullOrWhiteSpace(action.Id)||string.IsNullOrWhiteSpace(action.ResourceId)||!Owner(action.ActorId)||!actors.ContainsKey(action.WorkerId)||
                !ActionLifecycle.Supports(action.Kind)||!processedIntents.Contains(action.Id)||!Enum.IsDefined(action.Phase)||
                action.Phase is ActionPhase.Proposed or ActionPhase.Validated or ActionPhase.Reserved||action.StartedAt<0||action.StartedAt>events.WorldTime||action.DueAt<action.StartedAt||
                action.TotalSegments<=0||action.CompletedSegments<0||action.CompletedSegments>action.TotalSegments||action.StaminaConsumed<0||action.StaminaAtStart<0||
                action.ApPolicy!=ConsumptionPolicy.PaidUpfrontNoRefund||action.StaminaPolicy!=(MortalTrainingActions.Handles(action.Kind)?ConsumptionPolicy.PerCompletedSegment:ConsumptionPolicy.PaidUpfrontNoRefund)||
                (hasCharge ? charged <= 0 : !freeAction) ||
                action.ActionPointsPaid!=ActionLifecycle.PaidActionPoints(w,action,charges,charged)||
                !events.Versions.TryGetValue(action.Id,out long version)||version!=action.Version||
                !ValidTransitionHistory(action, events.WorldTime)||
                action.Phase==ActionPhase.Completed&&action.CompletedSegments!=action.TotalSegments)
                throw new InvalidDataException("Invalid R2 action state/progress/AP/version/history: "+pair.Key);
            // Only capture the action in branches that look up work or receipts. Most historical actions need no lookup.
            if (action.Kind == ActionKind.Gather)
            {
                var a = action;
                var workItem = scheduledByAction[a.Id].SingleOrDefault();
                if (!runtime.Reservations.TryGetValue(a.Id + ":gather-resource", out var gather) ||
                    gather.ActionId != a.Id || gather.ResourceId != a.ResourceId || gather.Account != ActionExecutor.Escrow(a.Id) ||
                    a.Phase == ActionPhase.Running && (workItem is null || workItem.Intent.ActorId != a.ActorId || gather.Remaining != gather.Amount) ||
                    a.Phase == ActionPhase.Completed && gather.Consumed != gather.Amount)
                    throw new InvalidDataException("R2 gather reservation mismatch: " + a.Id);
            }
            if (action.Kind == ActionKind.SectGather)
            {
                var a = action;
                var task = scheduledByAction[a.Id].SingleOrDefault();
                if (!runtime.Reservations.TryGetValue(a.Id + ":sect-gather-resource", out var herbs) ||
                    herbs.ActionId != a.Id || herbs.OwnerId != "grove" || herbs.ResourceId != a.ResourceId ||
                    herbs.Account != ActionExecutor.Escrow(a.Id) ||
                    a.Phase == ActionPhase.Running && (task is null || task.Intent.ActorId != a.ActorId || herbs.Remaining != herbs.Amount) ||
                    a.Phase == ActionPhase.Completed && herbs.Consumed != herbs.Amount)
                    throw new InvalidDataException("R2 sect gather reservation mismatch: " + a.Id);
            }
            if (action.Kind == ActionKind.ConstructBuilding)
            {
                if (!runtime.Reservations.TryGetValue(action.Id + ":building-funds", out var funds) ||
                    funds.ActionId != action.Id || funds.ResourceId != action.ResourceId || funds.Account != ActionExecutor.Escrow(action.Id) ||
                    action.Phase == ActionPhase.Running && funds.Remaining != funds.Amount ||
                    action.Phase == ActionPhase.Completed && funds.Consumed != funds.Amount ||
                    action.Phase == ActionPhase.Cancelled && funds.Released != funds.Amount)
                    throw new InvalidDataException("R2 construction reservation mismatch: " + action.Id);
            }
            if (action.Kind == ActionKind.LearnMethod)
            {
                var a = action;
                var task = scheduledByAction[a.Id].SingleOrDefault();
                if (!runtime.Reservations.TryGetValue(a.Id + ":advancement-resource", out var funds) || funds.ActionId != a.Id || funds.OwnerId != a.ActorId || funds.ResourceId != a.ResourceId || funds.Account != ActionExecutor.Escrow(a.Id) ||
                    a.Phase == ActionPhase.Running && (task is null || task.Intent.ActorId != a.ActorId || task.Intent.Kind != a.Kind || task.Intent.Quantity != funds.Amount || task.DueAtSeconds != a.DueAt || funds.Remaining != funds.Amount) ||
                    a.Phase == ActionPhase.Completed && funds.Consumed != funds.Amount)
                    throw new InvalidDataException("R2 learning reservation mismatch: " + a.Id);
            }
            if (ActionLifecycle.EquipmentChange(action.Kind))
            {
                var a = action;
                var deferred=deferredByAction[a.Id].SingleOrDefault();
                string eventKind=a.Kind is ActionKind.EquipCraftedItem or ActionKind.UnequipCraftedItem?"LifeEquipmentChanged":"Completed";
                if(a.Phase is not (ActionPhase.Running or ActionPhase.Completed or ActionPhase.Failed) ||
                    a.Phase==ActionPhase.Running && (deferred is null || deferred.Intent.Kind!=a.Kind || deferred.Intent.ActorId!=a.ActorId || deferred.Intent.TargetId!=a.ActorId || deferred.Intent.ResourceId!=a.ResourceId || deferred.DueAtSeconds!=a.DueAt) ||
                    a.Phase==ActionPhase.Completed && actionEvents[a.Id].Count(e=>e.Kind==eventKind)!=1 ||
                    a.Phase==ActionPhase.Failed && actionEvents[a.Id].Any(e=>e.Kind==eventKind))
                    throw new InvalidDataException("R2 equipment change mismatch: "+a.Id);
            }
            if (action.Kind is ActionKind.PublishMission or ActionKind.AcceptMission or ActionKind.CancelMission)
            {
                var a = action;
                var deferred=deferredByAction[a.Id].SingleOrDefault();
                string eventKind=a.Kind switch {ActionKind.PublishMission=>"MissionPublished",ActionKind.AcceptMission=>"MissionAccepted",_=>"MissionCancelled"};
                if(a.TargetId is null || !organizations.Contains(a.TargetId) || a.Phase is not (ActionPhase.Running or ActionPhase.Completed or ActionPhase.Failed) ||
                    a.Phase==ActionPhase.Running && (deferred is null || deferred.Intent.Kind!=a.Kind || deferred.Intent.ActorId!=a.ActorId || deferred.Intent.TargetId!=a.TargetId || deferred.Intent.ResourceId!=a.ResourceId || deferred.DueAtSeconds!=a.DueAt) ||
                    a.Phase==ActionPhase.Completed && actionEvents[a.Id].Count(e=>e.Kind==eventKind)!=1 ||
                    a.Phase==ActionPhase.Failed && actionEvents[a.Id].Any(e=>e.Kind==eventKind))
                    throw new InvalidDataException("R2 mission command mismatch: "+a.Id);
            }
            if (action.Kind == ActionKind.DeliverMission)
            {
                var a = action;
                var deferred=deferredByAction[a.Id].SingleOrDefault();
                if(a.TargetId is null || !organizations.Contains(a.TargetId) || a.Phase is not (ActionPhase.Running or ActionPhase.Completed or ActionPhase.Failed) ||
                    a.Phase==ActionPhase.Running && (deferred is null || deferred.Intent.Kind!=a.Kind || deferred.Intent.ActorId!=a.ActorId || deferred.Intent.TargetId!=a.TargetId || deferred.Intent.ResourceId!=a.ResourceId || deferred.DueAtSeconds!=a.DueAt) ||
                    a.Phase==ActionPhase.Completed && (deliveries[a.Id].Count()!=1 || receiptsFor(a.Id).Count(e=>e.From==a.ActorId&&e.To==a.TargetId&&e.ResourceId==a.ResourceId&&e.Reason=="MissionDelivery")!=1 || receiptsFor(a.Id).Count(e=>e.To==a.ActorId&&e.Reason=="MissionPayment")!=1) ||
                    a.Phase==ActionPhase.Failed && (deliveries.Contains(a.Id) || receiptsFor(a.Id).Any(e=>e.Reason is "MissionDelivery" or "MissionPayment")))
                    throw new InvalidDataException("R2 mission delivery mismatch: "+a.Id);
            }
            if (action.Kind == ActionKind.Rest)
            {
                if (!actors.TryGetValue(action.ActorId,out var actor))
                    throw new InvalidDataException("Rest requires a character: "+action.Id);
                bool resting=actor.Stamina?.Resting==true||w.Time.ApRestingActors.Contains(action.ActorId);
                if(action.Phase is not (ActionPhase.Running or ActionPhase.Completed or ActionPhase.Interrupted) ||
                    action.Phase==ActionPhase.Running && (!resting || actor.Health<=0 || !w.Time.RestDueSeconds.TryGetValue(action.ActorId,out long due) || due!=action.DueAt) ||
                    action.Phase==ActionPhase.Completed && actionEvents[action.Id].Count(e=>e.Kind=="RestStarted")!=1)
                    throw new InvalidDataException("R2 rest action mismatch: "+action.Id);
            }
            if (ActionLifecycle.AdditionalDeferred(action.Kind))
            {
                var a = action;
                var deferred=deferredByAction[a.Id].SingleOrDefault();
                if(a.TargetId is null || a.Phase is not (ActionPhase.Running or ActionPhase.Completed or ActionPhase.Failed) ||
                    a.Phase==ActionPhase.Running && (deferred is null || deferred.Intent.Kind!=a.Kind || deferred.Intent.ActorId!=a.ActorId || deferred.Intent.TargetId!=a.TargetId || deferred.Intent.ResourceId!=a.ResourceId || deferred.DueAtSeconds!=a.DueAt) ||
                    a.Phase==ActionPhase.Completed && (actionEvents[a.Id].Count(e=>e.Kind=="DeferredWorkResolved")!=1 || actionEvents[a.Id].Any(e=>e.Kind=="TimedCompletionRejected")) ||
                    a.Phase==ActionPhase.Failed && (actionEvents[a.Id].Count(e=>e.Kind=="DeferredWorkResolved")!=1 || actionEvents[a.Id].Count(e=>e.Kind=="TimedCompletionRejected")!=1))
                    throw new InvalidDataException("R2 deferred command mismatch: "+a.Id);
            }
            if (ActionLifecycle.PartyHuntCommand(action.Kind))
            {
                var a = action;
                var deferred=deferredByAction[a.Id].SingleOrDefault();
                string eventKind=a.Kind==ActionKind.AcceptHunt?"HuntAccepted":a.Kind==ActionKind.WaitParty?"PartyWaiting":"Party"+a.Kind;
                if(string.IsNullOrWhiteSpace(a.TargetId) || a.Phase is not (ActionPhase.Running or ActionPhase.Completed or ActionPhase.Failed) ||
                    a.Phase==ActionPhase.Running && (deferred is null || deferred.Intent.Kind!=a.Kind || deferred.Intent.ActorId!=a.ActorId || deferred.Intent.TargetId!=a.TargetId || deferred.Intent.ResourceId!=a.ResourceId || deferred.DueAtSeconds!=a.DueAt) ||
                    a.Phase==ActionPhase.Completed && actionEvents[a.Id].Count(e=>e.Kind==eventKind)!=1 ||
                    a.Phase==ActionPhase.Failed && actionEvents[a.Id].Any(e=>e.Kind==eventKind))
                    throw new InvalidDataException("R2 party/hunt command mismatch: "+a.Id);
            }
            if (ActionLifecycle.SectCommand(action.Kind))
            {
                var a = action;
                var deferred=deferredByAction[a.Id].SingleOrDefault();
                string eventKind=a.Kind switch {ActionKind.AcceptSectWork=>"SectWorkAccepted",ActionKind.SetSectStockReservation=>"SectStockReservationChanged",_=>"ContributionExchange"};
                if(a.TargetId is null || !organizations.Contains(a.TargetId) || a.Phase is not (ActionPhase.Running or ActionPhase.Completed or ActionPhase.Failed) ||
                    a.Phase==ActionPhase.Running && (deferred is null || deferred.Intent.Kind!=a.Kind || deferred.Intent.ActorId!=a.ActorId || deferred.Intent.TargetId!=a.TargetId || deferred.Intent.ResourceId!=a.ResourceId || deferred.DueAtSeconds!=a.DueAt) ||
                    a.Phase==ActionPhase.Completed && actionEvents[a.Id].Count(e=>e.Kind==eventKind)!=1 ||
                    a.Phase==ActionPhase.Failed && actionEvents[a.Id].Any(e=>e.Kind==eventKind) ||
                    a.Phase==ActionPhase.Completed && a.Kind==ActionKind.BuyContribution && (receiptsFor(a.Id).Count(e=>e.Reason=="ContributionPurchasePayment")!=1||receiptsFor(a.Id).Count(e=>e.Reason=="ContributionPurchased")!=1) ||
                    a.Phase==ActionPhase.Completed && a.Kind==ActionKind.RedeemContribution && (receiptsFor(a.Id).Count(e=>e.Reason=="ContributionSpent")!=1||receiptsFor(a.Id).Count(e=>e.Reason=="ContributionRedemption")!=1))
                    throw new InvalidDataException("R2 sect command mismatch: "+a.Id);
            }
            if (action.Kind == ActionKind.UseMedicine)
            {
                var a = action;
                var deferred=deferredByAction[a.Id].SingleOrDefault();
                if(a.Phase is not (ActionPhase.Running or ActionPhase.Completed or ActionPhase.Failed) ||
                    a.Phase==ActionPhase.Running && (deferred is null || deferred.Intent.Kind!=a.Kind || deferred.Intent.ActorId!=a.ActorId || deferred.Intent.TargetId!=a.ActorId || deferred.Intent.ResourceId!=a.ResourceId || deferred.DueAtSeconds!=a.DueAt) ||
                    a.Phase==ActionPhase.Completed && receiptsFor(a.Id).Count(e=>e.From==a.ActorId&&e.To=="consumed"&&e.ResourceId==a.ResourceId&&e.Quantity==1&&e.Reason=="MedicineConsumed")!=1 ||
                    a.Phase==ActionPhase.Failed && receiptsFor(a.Id).Any(e=>e.Reason=="MedicineConsumed"))
                    throw new InvalidDataException("R2 deferred medicine mismatch: "+a.Id);
            }
            if (action.Kind is ActionKind.Buy or ActionKind.Sell)
            {
                var a = action;
                var deferred=deferredByAction[a.Id].SingleOrDefault();
                if(a.TargetId!="market" || a.Phase is not (ActionPhase.Running or ActionPhase.Completed or ActionPhase.Failed) ||
                    a.Phase==ActionPhase.Running && (deferred is null || deferred.Intent.Kind!=a.Kind || deferred.Intent.ActorId!=a.ActorId || deferred.Intent.TargetId!=a.TargetId || deferred.Intent.ResourceId!=a.ResourceId || deferred.DueAtSeconds!=a.DueAt) ||
                    a.Phase==ActionPhase.Completed && trades[a.Id].Count(t=>t.ActorId==a.ActorId&&t.MarketId==a.TargetId&&t.Kind==a.Kind&&t.ResourceId==a.ResourceId)!=1 ||
                    a.Phase==ActionPhase.Failed && trades.Contains(a.Id))
                    throw new InvalidDataException("R2 deferred trade mismatch: "+a.Id);
            }
            if (action.Kind == ActionKind.Transfer)
            {
                var a = action;
                var scheduled = scheduledByAction[a.Id].FirstOrDefault();
                var deferred = deferredByAction[a.Id].SingleOrDefault();
                bool isDeferred = !runtime.Reservations.ContainsKey(a.Id + ":transfer-resource");
                if (isDeferred)
                {
                    if (a.TargetId is null || !Owner(a.TargetId) || a.TargetId == a.ActorId || a.Phase is not (ActionPhase.Running or ActionPhase.Completed or ActionPhase.Failed) ||
                        a.Phase == ActionPhase.Running && (deferred is null || deferred.Intent.Kind != ActionKind.Transfer || deferred.Intent.DurationTicks != 0 || deferred.Intent.ActorId != a.ActorId || deferred.Intent.TargetId != a.TargetId || deferred.Intent.ResourceId != a.ResourceId || deferred.DueAtSeconds != a.DueAt) ||
                        a.Phase == ActionPhase.Completed && receiptsFor(a.Id).Count(e => e.From == a.ActorId && e.To == a.TargetId && e.ResourceId == a.ResourceId && e.Reason == "Transfer") != 1 ||
                        a.Phase == ActionPhase.Failed && receiptsFor(a.Id).Any(e => e.Reason == "Transfer"))
                        throw new InvalidDataException("R2 deferred transfer mismatch: " + a.Id);
                }
                else
                {
                if (a.TargetId is null || !Owner(a.TargetId) || a.TargetId == a.ActorId ||
                    a.Phase is not (ActionPhase.Running or ActionPhase.Completed) ||
                    !runtime.Reservations.TryGetValue(a.Id + ":transfer-resource", out var transfer) ||
                    transfer.ActionId != a.Id || transfer.OwnerId != a.ActorId || transfer.ResourceId != a.ResourceId ||
                    transfer.Account != ActionExecutor.Escrow(a.Id) ||
                    receiptsFor(a.Id).Count(e => e.From == a.ActorId && e.To == transfer.Account &&
                        e.ResourceId == transfer.ResourceId && e.Quantity == transfer.Amount && e.Reason == "Reserved") != 1 ||
                    a.Phase == ActionPhase.Running && (transfer.Remaining != transfer.Amount || scheduled is null ||
                        w.Scheduled.Count(t => t.Intent.Id == a.Id) != 1 || scheduled.Intent.ActorId != a.ActorId ||
                        scheduled.Intent.TargetId != a.TargetId || scheduled.Intent.ResourceId != a.ResourceId ||
                        scheduled.Intent.Quantity != transfer.Amount || scheduled.Intent.DurationTicks <= 0 || scheduled.DueAtSeconds != a.DueAt) ||
                    a.Phase == ActionPhase.Completed && (transfer.Consumed != transfer.Amount ||
                        receiptsFor(a.Id).Count(e => e.From == transfer.Account && e.To == a.TargetId &&
                            e.ResourceId == transfer.ResourceId && e.Quantity == transfer.Amount && e.Reason == "Completed") != 1))
                    throw new InvalidDataException("R2 scheduled transfer reservation does not match ledger/action: " + a.Id);
                }
            }
            bool terminal = ActionLifecycle.Terminal(action.Phase);
            bool restingWork = action.Kind == ActionKind.Rest && !terminal &&
                (actors[action.ActorId].Stamina?.Resting == true || w.Time.ApRestingActors.Contains(action.ActorId));
            bool work = restingWork || activeWorkIds.Contains(action.Id) ||
                scheduledWork.Contains((action.Id, action.Kind)) || deferredWork.Contains((action.Id, action.Kind));
            if (work == terminal) throw new InvalidDataException("R2 action/work terminal mismatch: " + action.Id);
        }
        foreach(var id in w.MortalTrainingWork.Select(t=>t.Intent.Id).Concat(w.LifeSystem?.Work.Select(t=>t.Intent.Id)??[]).Concat(w.Scheduled.Where(t=>t.Intent.Kind==ActionKind.Travel).Select(t=>t.Intent.Id)))
            if(!runtime.Actions.ContainsKey(id))throw new InvalidDataException("Live work missing R2 action instance");
        // Independent-world jobs must retain their matching live action; checking only
        // actions -> jobs lets a corrupted snapshot omit the action entirely.
        if (events.IndependentWorldEvents)
        {
            foreach (var task in w.Time.Deferred.Where(t=>t.Intent.Kind==ActionKind.Transfer&&t.Intent.DurationTicks==0))
                if (!runtime.Actions.TryGetValue(task.Intent.Id,out var action)||action.Kind!=ActionKind.Transfer||action.Phase!=ActionPhase.Running)
                    throw new InvalidDataException("Deferred transfer missing matching running R2 action: "+task.Intent.Id);
            foreach (var task in w.Time.Deferred.Where(t=>t.Intent.Kind is ActionKind.Buy or ActionKind.Sell))
                if (!runtime.Actions.TryGetValue(task.Intent.Id,out var action)||action.Kind!=task.Intent.Kind||action.Phase!=ActionPhase.Running)
                    throw new InvalidDataException("Deferred trade missing matching running R2 action: "+task.Intent.Id);
            foreach (var task in w.Time.Deferred.Where(t=>t.Intent.Kind==ActionKind.UseMedicine))
                if (!runtime.Actions.TryGetValue(task.Intent.Id,out var action)||action.Kind!=task.Intent.Kind||action.Phase!=ActionPhase.Running)
                    throw new InvalidDataException("Deferred medicine missing matching running R2 action: "+task.Intent.Id);
            foreach (var task in w.Time.Deferred.Where(t=>MissionActions.IsMission(t.Intent.Kind)))
                if (!runtime.Actions.TryGetValue(task.Intent.Id,out var action)||action.Kind!=task.Intent.Kind||action.Phase!=ActionPhase.Running)
                    throw new InvalidDataException("Deferred mission delivery missing matching running R2 action: "+task.Intent.Id);
            foreach (var task in w.Time.Deferred.Where(t=>ActionLifecycle.AdditionalDeferred(t.Intent.Kind)))
                if (!runtime.Actions.TryGetValue(task.Intent.Id,out var action)||action.Kind!=task.Intent.Kind||action.Phase!=ActionPhase.Running)
                    throw new InvalidDataException("Deferred command missing matching running R2 action: "+task.Intent.Id);
            foreach (var task in w.Time.Deferred.Where(t=>ActionLifecycle.PartyHuntCommand(t.Intent.Kind)))
                if (!runtime.Actions.TryGetValue(task.Intent.Id,out var action)||action.Kind!=task.Intent.Kind||action.Phase!=ActionPhase.Running)
                    throw new InvalidDataException("Deferred party/hunt command missing matching running R2 action: "+task.Intent.Id);
            foreach (var task in w.Time.Deferred.Where(t=>ActionLifecycle.SectCommand(t.Intent.Kind)))
                if (!runtime.Actions.TryGetValue(task.Intent.Id,out var action)||action.Kind!=task.Intent.Kind||action.Phase!=ActionPhase.Running)
                    throw new InvalidDataException("Deferred sect command missing matching running R2 action: "+task.Intent.Id);
            foreach (var task in w.Time.Deferred.Where(t=>ActionLifecycle.EquipmentChange(t.Intent.Kind)))
                if (!runtime.Actions.TryGetValue(task.Intent.Id,out var action)||action.Kind!=task.Intent.Kind||action.Phase!=ActionPhase.Running)
                    throw new InvalidDataException("Deferred equipment change missing matching running R2 action: "+task.Intent.Id);
            foreach (var task in w.Scheduled.Where(t => t.Intent.Kind is ActionKind.Gather or ActionKind.SectGather or ActionKind.ConstructBuilding or ActionKind.LearnMethod ||
                t.Intent.Kind == ActionKind.Transfer && t.Intent.DurationTicks > 0))
            {
                if (!runtime.Actions.TryGetValue(task.Intent.Id, out var action) || action.Kind != task.Intent.Kind || action.Phase != ActionPhase.Running)
                    throw new InvalidDataException("Scheduled work missing matching running R2 action: " + task.Intent.Id);
            }
        }
        foreach(var task in w.MortalTrainingWork)
        {
            var a=runtime.Actions[task.Intent.Id];
            if(a.Kind!=task.Intent.Kind||a.ResourceId!=task.Intent.ResourceId||a.WorkerId!=task.Intent.ActorId||a.TotalSegments!=task.Intent.Quantity||a.CompletedSegments!=a.TotalSegments-task.RemainingIterations)
                throw new InvalidDataException("R2 checkpoint disagrees with live training work");
        }
        foreach(var task in w.LifeSystem?.Work??[])
        {
            var a=runtime.Actions[task.Intent.Id];
            if(a.WorkerId!=task.Intent.ActorId||a.ActorId!=(task.Service?.ClientId??task.Intent.ActorId)||
                a.Kind!=(task.Service is null?task.Intent.Kind:ActionKind.RequestLifeService)||a.ResourceId!=(task.Service?.ServiceId??task.Intent.ResourceId))
                throw new InvalidDataException("R2 owner/worker disagrees with live service work");
        }
        foreach(var receipt in w.PaidServiceReceipts)
            if(runtime.Actions.TryGetValue(receipt.ActionId,out var a)&&
                (a.ActorId!=receipt.Contract.ClientId||a.WorkerId!=receipt.Contract.ProviderId||a.ResourceId!=receipt.Contract.ServiceId||
                 (a.Phase==ActionPhase.Completed)!=receipt.Success))throw new InvalidDataException("R2 action disagrees with service settlement receipt");
        foreach(var pair in runtime.Reservations)
        {
            var r=pair.Value;
            if(pair.Key!=r.Id||string.IsNullOrWhiteSpace(r.Id)||!runtime.Actions.TryGetValue(r.ActionId,out var action)||!Owner(r.OwnerId)||
                !r.Account.StartsWith("$escrow:",StringComparison.Ordinal)||!itemIds.Contains(r.ResourceId)||
                r.Amount<=0||r.Consumed<0||r.Released<0||r.Consumed>r.Amount||r.Released>r.Amount-r.Consumed||r.Policy!=ConsumptionPolicy.EscrowRefundUnused)
                throw new InvalidDataException("Invalid R2 reservation: "+pair.Key);
            if (ActionLifecycle.Terminal(action.Phase) && r.Remaining != 0)
                throw new InvalidDataException("Terminal action retains an open resource reservation: " + r.ActionId);
        }
        foreach(var group in runtime.Reservations.Values.GroupBy(r=>(r.Account,r.ResourceId)))
            if(Inventory.Balance(w,group.Key.Account,group.Key.ResourceId)!=group.Sum(r=>r.Remaining))throw new InvalidDataException("R2 reservation disagrees with authoritative ledger");
        foreach(var pair in runtime.Capacities)
            if(string.IsNullOrWhiteSpace(pair.Key)||pair.Value.Capacity<=0||pair.Value.Leases is null||pair.Value.Leases.Values.Sum(v=>(long)v)>pair.Value.Capacity||
                pair.Value.Leases.Any(l=>l.Value<=0||!runtime.Actions.TryGetValue(l.Key,out var a)||ActionLifecycle.Terminal(a.Phase)))
                throw new InvalidDataException("Invalid R2 capacity lease");
    }

    private static bool ValidTransitionHistory(ActionInstance action, long worldTime)
    {
        ReadOnlySpan<ActionPhase> phases = [ActionPhase.Proposed, ActionPhase.Validated, ActionPhase.Reserved, ActionPhase.Running];
        if (action.Transitions is not { } transitions ||
            transitions.Count != phases.Length + (ActionLifecycle.Terminal(action.Phase) ? 1 : 0))
            return false;

        long earliest = action.StartedAt;
        for (int index = 0; index < transitions.Count; index++)
        {
            var transition = transitions[index];
            var expected = index < phases.Length ? phases[index] : action.Phase;
            if (transition is null || transition.Phase != expected || transition.AtSeconds < earliest ||
                transition.AtSeconds > worldTime || string.IsNullOrWhiteSpace(transition.Reason))
                return false;
            earliest = transition.AtSeconds;
        }
        return transitions[^1].Phase == action.Phase;
    }

    private static bool ChecksEventReceipt(ActionKind kind) =>
        kind is ActionKind.PublishMission or ActionKind.AcceptMission or ActionKind.CancelMission or ActionKind.Rest ||
        ActionLifecycle.EquipmentChange(kind) || ActionLifecycle.AdditionalDeferred(kind) ||
        ActionLifecycle.PartyHuntCommand(kind) || ActionLifecycle.SectCommand(kind);

    private static bool UsesDeferredWork(ActionKind kind) =>
        ActionLifecycle.AdditionalDeferred(kind) || ActionLifecycle.PartyHuntCommand(kind) ||
        ActionLifecycle.SectCommand(kind) || ActionLifecycle.EquipmentChange(kind) || MissionActions.IsMission(kind) ||
        kind is ActionKind.Transfer or ActionKind.Buy or ActionKind.Sell or ActionKind.UseMedicine;
}
