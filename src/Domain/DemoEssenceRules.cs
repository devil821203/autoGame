namespace Cultivation.Domain;

public enum DemoFoodPreference { Economy, HighEssence, TrainingMeal }

public sealed record DemoEssenceRules(int Maximum, int Initial, int TrainingCost, decimal ConversionRate,
    Dictionary<string, int> Food)
{
    public const string ConfigurationPath = "cultivation/playable-demo-essence.json";

    public int Current(CharacterState actor) => actor.DemoEssence ?? Initial;
    public int InitialSettlementFood { get; init; }
    public int CooksPerTown { get; init; }
    public int CookWorkingCapital { get; init; }
    public Dictionary<string, DemoMealEffect> Effects { get; init; } = [];

    public void Validate(WorldState world)
    {
        if (Maximum is < 1 or > 10000 || Initial < 0 || Initial > Maximum || InitialSettlementFood is < 0 or > 10000 ||
            CooksPerTown is < 0 or > 10 || CookWorkingCapital is < 0 or > 1000 ||
            TrainingCost < 1 || TrainingCost > Maximum || ConversionRate is <= 0 or > 10 ||
            Food is null || Food.Count == 0 || Food.Any(item => item.Value < 1 ||
                item.Value > Maximum || !world.Items.Any(definition => definition.Id == item.Key)) ||
            Effects is null || Effects.Any(pair => !Food.ContainsKey(pair.Key) || !pair.Value.Valid) ||
            world.Characters.Any(actor => actor.DemoEssence is { } value && (value < 0 || value > Maximum) ||
                !Enum.IsDefined(actor.FoodPreference) ||
                actor.DemoEnjoyment is < 0 or > 100 || actor.DemoMeal is { } meal &&
                (meal.Until < 0 || !Effects.TryGetValue(meal.FoodId, out var effect) || meal.Effect != effect)))
            throw new InvalidDataException($"{ConfigurationPath}: 精元上限、修練成本或食物資料不合法。");
    }
}

public sealed record DemoMealEffect(int Enjoyment, long Seconds, decimal TrainingSpeed, decimal ConversionEfficiency)
{
    internal bool Valid => Enjoyment is >= 0 and <= 100 && Seconds is > 0 and <= 86400 &&
        TrainingSpeed is >= 1 and <= 5 && ConversionEfficiency is >= 1 and <= 5;
}
public sealed record DemoActiveMeal(string FoodId, long Until, DemoMealEffect Effect)
{
    public static DemoActiveMeal? At(WorldState world, CharacterState actor) =>
        actor.DemoMeal is { } meal && meal.Until > (world.Time?.DiscreteEvents?.WorldTime ?? 0) ? meal : null;
}
public sealed record DemoCookingSetup(ItemDefinition Item, LifeRecipe Recipe, SettlementShopPrice Price)
{
    public const string ConfigurationPath = "life/playable-demo-herb-soup.json";
    public DemoCookingProduct[] Products { get; init; } = [];
    public LifeRecipe? ShopRecipe { get; init; }
}
public sealed record DemoCookingProduct(ItemDefinition Item, SettlementShopPrice Price);
