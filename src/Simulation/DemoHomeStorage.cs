using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoHomeStorage
{
    internal const string DepositReason = "HomeStorageDeposit";
    internal const string WithdrawalReason = "HomeStorageWithdrawal";

    internal static bool Handles(ActionKind kind) => kind is ActionKind.StoreAtHome or ActionKind.TakeFromHome;

    public static long Stored(WorldState world, string actorId, string villageId) =>
        Total(world, PrivateHomeStorage.Account(actorId, villageId));

    public static IEnumerable<(ItemDefinition Item, long Carried, long Stored)> ItemsAt(WorldState world, string actorId, string villageId)
    {
        string account = PrivateHomeStorage.Account(actorId, villageId);
        var balances = Inventory.IndexedAccountBalances(world, actorId, account);
        var carried = balances?[actorId] ?? new Dictionary<string, long>(StringComparer.Ordinal);
        var stored = balances?[account] ?? new Dictionary<string, long>(StringComparer.Ordinal);
        if (balances is null)
            foreach (var entry in world.Ledger)
            {
                if (entry.From == actorId) carried[entry.ResourceId] = carried.GetValueOrDefault(entry.ResourceId) - entry.Quantity;
                if (entry.To == actorId) carried[entry.ResourceId] = carried.GetValueOrDefault(entry.ResourceId) + entry.Quantity;
                if (entry.From == account) stored[entry.ResourceId] = stored.GetValueOrDefault(entry.ResourceId) - entry.Quantity;
                if (entry.To == account) stored[entry.ResourceId] = stored.GetValueOrDefault(entry.ResourceId) + entry.Quantity;
            }
        return world.Items.Where(item => item.Id != "contribution" &&
                (carried.GetValueOrDefault(item.Id) > 0 || stored.GetValueOrDefault(item.Id) > 0))
            .Select(item => (item, carried.GetValueOrDefault(item.Id), stored.GetValueOrDefault(item.Id)));
    }

    public static DemoAttachedVillage? LocalStorage(WorldState world, CharacterState actor)
    {
        if (world.HexMap?.DemoAttachedVillages is not { Rules.PrivateStorageCapacity: > 0 } state) return null;
        return state.Villages.SingleOrDefault(village => village.Position == actor.HexPosition &&
            (actor.Stamina?.HomeLocationId == village.ResidenceId() || Stored(world, actor.Id, village.BuildingId) > 0));
    }

    internal static string? Validate(WorldState world, ActionIntent intent, CharacterState actor)
    {
        if (world.HexMap?.DemoAttachedVillages is not { Rules.PrivateStorageCapacity: > 0 } state ||
            LocalStorage(world, actor) is not { } village || village.BuildingId != intent.TargetId ||
            intent.Quantity <= 0 || intent.DurationTicks != 0 || intent.MissionId is not null || intent.OrganizationId is not null ||
            !world.Items.Any(item => item.Id == intent.ResourceId) || intent.ResourceId == "contribution")
            return "須本人抵達有存取權的住所並選擇可寄存物品。";
        string account = PrivateHomeStorage.Account(actor.Id, village.BuildingId);
        if (intent.Kind == ActionKind.TakeFromHome)
            return Inventory.Balance(world, account, intent.ResourceId) >= intent.Quantity &&
                InventoryCapacity.CanReceive(world, actor.Id, intent.ResourceId, intent.Quantity) ? null : "寄存數量不足或行囊空間不足。";
        if (actor.Stamina?.HomeLocationId != village.ResidenceId()) return "原住處可領回寄存物品。";
        if (EquipmentProtection.IsProtected(actor, intent.ResourceId) || EquipmentSlots.Contains(actor, intent.ResourceId))
            return "須先卸下並解除物品鎖定。";
        return Inventory.Balance(world, actor.Id, intent.ResourceId) >= intent.Quantity &&
            intent.Quantity <= state.Rules.PrivateStorageCapacity - Total(world, account) ? null : "物品數量不足或住處寄存空間不足。";
    }

    internal static void Execute(WorldState world, ActionIntent intent)
    {
        string account = PrivateHomeStorage.Account(intent.ActorId, intent.TargetId);
        bool deposit = intent.Kind == ActionKind.StoreAtHome;
        ActionExecutor.Transfer(world, intent, deposit ? intent.ActorId : account, deposit ? account : intent.ActorId,
            deposit ? DepositReason : WithdrawalReason);
    }

    private static long Total(WorldState world, string account) =>
        Inventory.IndexedAccountBalances(world, account)?[account].Values.Sum() ??
        world.Ledger.Sum(entry => entry.To == account ? entry.Quantity : entry.From == account ? -entry.Quantity : 0);

    internal static long EquipmentHeld(WorldState world, string itemId)
    {
        if (world.HexMap?.DemoAttachedVillages is not { Rules.PrivateStorageCapacity: > 0, Villages.Count: > 0 }) return 0;
        return world.Ledger.Where(entry => entry.ResourceId == itemId).Sum(entry =>
            PrivateHomeStorage.IsAccount(entry.To) ? entry.Quantity : PrivateHomeStorage.IsAccount(entry.From) ? -entry.Quantity : 0);
    }

    internal sealed class PostingAudit(WorldState world, IReadOnlySet<string> processed)
    {
        private readonly Dictionary<string, long> balances = new(StringComparer.Ordinal);
        private readonly HashSet<string> actions = new(StringComparer.Ordinal);
        private ILookup<string, (long Sequence, string? Home)>? homes;

        internal void Validate(LedgerEntry entry)
        {
            bool deposit = entry.Reason == DepositReason;
            string owner = deposit ? entry.From : entry.To;
            string account = deposit ? entry.To : entry.From;
            if (world.HexMap?.DemoAttachedVillages is not { Rules.PrivateStorageCapacity: > 0 } state ||
                entry.Reason is not (DepositReason or WithdrawalReason) || !PrivateHomeStorage.IsAccount(account) ||
                world.Characters.All(actor => actor.Id != owner) || !actions.Add(entry.ActionId) ||
                !processed.Contains(entry.ActionId) || entry.ResourceId == "contribution")
                throw new InvalidDataException("Invalid private home storage transfer.");
            var village = state.Villages.SingleOrDefault(place => PrivateHomeStorage.Account(owner, place.BuildingId) == account);
            if (village is null || entry.Tick < village.CompletedAtTick)
                throw new InvalidDataException("Private home storage does not match its resident or building.");
            if (world.Time?.DiscreteEvents?.IndependentWorldEvents == true && world.Time.ActionRuntime is { } runtime &&
                (!runtime.Actions.TryGetValue(entry.ActionId, out var action) || action.ActorId != owner ||
                 action.Kind != (deposit ? ActionKind.StoreAtHome : ActionKind.TakeFromHome) || action.Phase != ActionPhase.Completed))
                throw new InvalidDataException("Private home storage is not backed by its completed action.");
            if (deposit)
            {
                homes ??= DemoAttachedVillages.ResidenceHistory(world);
                if (homes[owner].LastOrDefault(change => change.Sequence < entry.Sequence).Home != village.ResidenceId())
                    throw new InvalidDataException("Private home deposits require an active residence.");
            }
            long balance = checked(balances.GetValueOrDefault(account) + (deposit ? entry.Quantity : -entry.Quantity));
            if (balance < 0 || balance > state.Rules.PrivateStorageCapacity)
                throw new InvalidDataException("Private home storage exceeded capacity or lacked inventory.");
            balances[account] = balance;
        }
    }
}
