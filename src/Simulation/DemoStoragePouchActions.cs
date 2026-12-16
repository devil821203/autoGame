using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoStoragePouchActions
{
    private const string DepositReason = "PouchStorageDeposit";
    private const string WithdrawalReason = "PouchStorageWithdrawal";

    internal static bool Handles(ActionKind kind) => kind is ActionKind.StoreInPouch or ActionKind.TakeFromPouch;

    internal static void EnableFresh(WorldState world, GameConfiguration config)
    {
        var setup = config.Read<DemoStoragePouchSetup>(DemoStoragePouchSetup.ConfigurationPath);
        if (setup.Rules.ItemId != setup.Item.Id || setup.Recipe.Output != setup.Item.Id ||
            !setup.Recipe.ManualOnly || setup.Recipe.Inputs.Count == 0 || setup.Recipe.Slot is not null)
            throw new InvalidDataException($"{DemoStoragePouchSetup.ConfigurationPath}: pouch requires a material-funded crafting recipe");
        world.Items.Add(setup.Item);
        setup.Rules.Validate(world.Items);
        world.LifeSystem!.Recipes.Add(setup.Recipe);
        world.HexMap!.DemoStoragePouch = setup.Rules;
        world.Time!.Costs[ActionKind.StoreInPouch] = setup.Rules.ActionPoints;
        world.Time.Costs[ActionKind.TakeFromPouch] = setup.Rules.ActionPoints;
    }

    public static long Stored(WorldState world, string actorId)
    {
        if (world.HexMap?.DemoStoragePouch is not { } rules) return 0;
        var account = DemoStoragePouchRules.Account(actorId);
        return rules.AllowedItems.Sum(item => Inventory.Balance(world, account, item));
    }

    internal static bool BlocksOutbound(WorldState world, ActionIntent intent)
    {
        if (world.HexMap?.DemoStoragePouch is not { } rules ||
            intent.ResourceId != rules.ItemId && intent.BarterPayment?.Item != rules.ItemId) return false;
        if (intent.Kind is ActionKind.Buy or ActionKind.SettlementBuy or ActionKind.ExternalMarketBuy or ActionKind.PlaceMarketBuy or ActionKind.TakeFromHome)
            return false;
        long quantity = intent.BarterPayment is { } payment && payment.Item == rules.ItemId ? payment.Quantity : intent.Quantity;
        return Stored(world, intent.ActorId) > 0 && Inventory.Balance(world, intent.ActorId, rules.ItemId) <= quantity;
    }

    internal static string? Validate(WorldState world, ActionIntent intent, CharacterState actor)
    {
        if (world.HexMap?.DemoStoragePouch is not { } rules || intent.TargetId != actor.Id ||
            Inventory.Balance(world, actor.Id, rules.ItemId) <= 0 || !rules.AllowedItems.Contains(intent.ResourceId) ||
            intent.Quantity <= 0 || intent.DurationTicks != 0 || intent.MissionId is not null || intent.OrganizationId is not null)
            return "須持有行旅儲物袋並選擇可收納的物品。";
        var account = DemoStoragePouchRules.Account(actor.Id);
        if (intent.Kind == ActionKind.TakeFromPouch)
            return Inventory.Balance(world, account, intent.ResourceId) >= intent.Quantity &&
                InventoryCapacity.CanReceive(world, actor.Id, intent.ResourceId, intent.Quantity)
                ? null : "袋內數量不足，或行囊無法收取。";
        return Inventory.Balance(world, actor.Id, intent.ResourceId) >= intent.Quantity &&
            intent.Quantity <= rules.Capacity - Stored(world, actor.Id) ? null : "持有物品或儲物袋空間不足。";
    }

    internal static void Execute(WorldState world, ActionIntent intent)
    {
        var account = DemoStoragePouchRules.Account(intent.ActorId);
        bool deposit = intent.Kind == ActionKind.StoreInPouch;
        ActionExecutor.Transfer(world, intent, deposit ? intent.ActorId : account, deposit ? account : intent.ActorId,
            deposit ? DepositReason : WithdrawalReason);
    }

    internal static bool IsPosting(LedgerEntry entry) =>
        DemoStoragePouchRules.IsAccount(entry.From) || DemoStoragePouchRules.IsAccount(entry.To) ||
        entry.Reason is DepositReason or WithdrawalReason;

    internal sealed class PostingAudit(WorldState world, IReadOnlySet<string> processed)
    {
        private readonly Dictionary<string, long> totals = new(StringComparer.Ordinal);
        private readonly HashSet<string> actions = new(StringComparer.Ordinal);
        private readonly HashSet<string> owners = world.Characters.Select(actor => actor.Id).ToHashSet(StringComparer.Ordinal);

        internal void Validate(LedgerEntry entry, Dictionary<(string, string), long> balances)
        {
            var rules = world.HexMap?.DemoStoragePouch ??
                throw new InvalidDataException("Pouch storage without rules.");
            bool deposit = entry.Reason == DepositReason;
            string owner = deposit ? entry.From : entry.To;
            string account = deposit ? entry.To : entry.From;
            if (entry.Reason is not (DepositReason or WithdrawalReason) || !owners.Contains(owner) ||
                account != DemoStoragePouchRules.Account(owner) || !rules.AllowedItems.Contains(entry.ResourceId) ||
                balances.GetValueOrDefault((owner, rules.ItemId)) < 1 ||
                !actions.Add(entry.ActionId) || !processed.Contains(entry.ActionId))
                throw new InvalidDataException("Invalid pouch storage posting.");
            if (world.Time?.DiscreteEvents?.IndependentWorldEvents == true && world.Time.ActionRuntime is { } runtime &&
                (!runtime.Actions.TryGetValue(entry.ActionId, out var action) || action.ActorId != owner ||
                 action.Kind != (deposit ? ActionKind.StoreInPouch : ActionKind.TakeFromPouch) || action.Phase != ActionPhase.Completed))
                throw new InvalidDataException("Pouch posting lacks a completed action.");
            long total = checked(totals.GetValueOrDefault(owner) + (deposit ? entry.Quantity : -entry.Quantity));
            if (total < 0 || total > rules.Capacity)
                throw new InvalidDataException("Pouch capacity exceeded or contents missing.");
            totals[owner] = total;
        }

        internal bool LoadedBy(string owner) => totals.GetValueOrDefault(owner) > 0;
    }
}
