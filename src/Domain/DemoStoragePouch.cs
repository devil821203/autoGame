namespace Cultivation.Domain;

public sealed record DemoStoragePouchSetup(ItemDefinition Item, LifeRecipe Recipe, DemoStoragePouchRules Rules)
{
    public const string ConfigurationPath = "items/playable-demo-storage-pouch.json";
}

public sealed record DemoStoragePouchRules(string ItemId, int Capacity, int EmptyWeight, int ActionPoints, string[] AllowedItems)
{
    private const string Prefix = "$pouch-storage:";

    public static string Account(string actorId) => Prefix + actorId;
    public static bool IsAccount(string id) => id.StartsWith(Prefix, StringComparison.Ordinal);

    public void Validate(IReadOnlyList<ItemDefinition> items)
    {
        if (Capacity is < 1 or > 1000 || EmptyWeight is < 1 or > 100 || ActionPoints is < 1 or > 100 ||
            !items.Any(item => item.Id == ItemId && item.Category == "container") ||
            AllowedItems is not { Length: > 0 } || AllowedItems.Distinct(StringComparer.Ordinal).Count() != AllowedItems.Length ||
            AllowedItems.Any(id => id == ItemId || id == "contribution" || !items.Any(item => item.Id == id && item.Category != "container")))
            throw new InvalidDataException($"{DemoStoragePouchSetup.ConfigurationPath}: invalid pouch, capacity, weight, or allowed items");
    }
}
