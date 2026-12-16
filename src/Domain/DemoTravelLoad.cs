namespace Cultivation.Domain;

public sealed record DemoTravelLoadRules(int MaximumWeight, int BurdenWeight, int BurdenTicksPerStep,
    int BurdenStaminaPerStep, Dictionary<string, int> ItemWeight)
{
    public const string ConfigurationPath = "world/playable-demo-travel-load.json";

    public void Validate(IReadOnlyList<ItemDefinition> items)
    {
        if (MaximumWeight is < 1 or > 10_000 || BurdenWeight < 1 || BurdenWeight >= MaximumWeight ||
            BurdenTicksPerStep is < 1 or > 10 || BurdenStaminaPerStep is < 1 or > 20 ||
            ItemWeight is not { Count: > 0 } || ItemWeight.Any(pair => pair.Value is < 1 or > 100 || items.All(item => item.Id != pair.Key)))
            throw new InvalidDataException($"{ConfigurationPath}: invalid weight, movement cost, or item definition");
    }
}

public sealed record HexTravelBurden(int StepTicks, int StepStamina);

public readonly record struct DemoTravelLoad(decimal Weight, int Limit, HexTravelBurden? Burden)
{
    public bool Overloaded => Weight > Limit;

    public static DemoTravelLoad? For(WorldState world, CharacterState actor)
    {
        if (world.HexMap?.TravelLoadRules is not { } rules) return null;
        var pouch = world.HexMap.DemoStoragePouch;
        long pouchCount = pouch is null || world.BalanceIndex is null ? 0 : Inventory.Balance(world, actor.Id, pouch.ItemId);
        string? pouchAccount = pouch is null || world.BalanceIndex is not null && pouchCount == 0
            ? null : DemoStoragePouchRules.Account(actor.Id);
        decimal weight = world.BalanceIndex is null
            ? UnindexedWeight(world, actor.Id, pouchAccount, rules.ItemWeight, pouch)
            : IndexedWeight(world, actor.Id, rules.ItemWeight);
        if (pouchCount > 0)
            weight += (decimal)pouchCount * pouch!.EmptyWeight + IndexedWeight(world, pouchAccount!, rules.ItemWeight);
        var burden = weight >= rules.BurdenWeight ? new HexTravelBurden(rules.BurdenTicksPerStep, rules.BurdenStaminaPerStep) : null;
        return new(weight, rules.MaximumWeight, burden);
    }

    private static decimal IndexedWeight(WorldState world, string account, Dictionary<string, int> weights) =>
        weights.Sum(pair => (decimal)Inventory.Balance(world, account, pair.Key) * pair.Value);

    private static decimal UnindexedWeight(WorldState world, string actorId, string? pouchAccount, Dictionary<string, int> weights,
        DemoStoragePouchRules? pouch)
    {
        decimal total = 0;
        foreach (var entry in world.Ledger)
        {
            int direction = (entry.To == actorId || entry.To == pouchAccount ? 1 : 0) -
                (entry.From == actorId || entry.From == pouchAccount ? 1 : 0);
            if (direction == 0) continue;
            int unitWeight = entry.ResourceId == pouch?.ItemId ? pouch.EmptyWeight : weights.GetValueOrDefault(entry.ResourceId);
            total += (decimal)entry.Quantity * unitWeight * direction;
        }
        return total;
    }
}
