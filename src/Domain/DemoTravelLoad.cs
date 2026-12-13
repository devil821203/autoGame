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
        decimal weight = world.BalanceIndex is null ? UnindexedWeight(world, actor.Id, rules.ItemWeight) :
            rules.ItemWeight.Sum(pair => (decimal)Inventory.Balance(world, actor.Id, pair.Key) * pair.Value);
        var burden = weight >= rules.BurdenWeight ? new HexTravelBurden(rules.BurdenTicksPerStep, rules.BurdenStaminaPerStep) : null;
        return new(weight, rules.MaximumWeight, burden);
    }

    private static decimal UnindexedWeight(WorldState world, string actorId, Dictionary<string, int> weights)
    {
        decimal total = 0;
        foreach (var entry in world.Ledger)
        {
            int direction = entry.To == actorId ? 1 : entry.From == actorId ? -1 : 0;
            if (direction != 0 && weights.TryGetValue(entry.ResourceId, out int unitWeight))
                total += (decimal)entry.Quantity * unitWeight * direction;
        }
        return total;
    }
}
