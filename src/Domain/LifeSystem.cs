namespace Cultivation.Domain;

public enum EquipmentQuality { Ordinary, Fine, Superior }
public enum MedicineQuality { Crude = 1, Ordinary, Fine, Superior, Exceptional }
public sealed record SpecialMedicine(string ItemId, MedicineQuality Quality, int HealthRestored, int MinimumPharmacyLevel);
public sealed record SpecialMedicineSetup(ItemDefinition Item, LifeRecipe Recipe, int HealthRestored, int MinimumPharmacyLevel);
public sealed record ResourceMedicine(string ItemId, decimal Amount, int MinimumPharmacyLevel);
public sealed record ResourceMedicineSetup(ItemDefinition Item, LifeRecipe Recipe, decimal Amount, int MinimumPharmacyLevel)
{
    public const string TrueQiPath = "life/playable-demo-qi-tonic.json";
    public const string SpiritEnergyPath = "life/playable-demo-spirit-tonic.json";
}
public sealed record GradedMedicineSetup(ItemDefinition Item, LifeRecipe Recipe, MedicineQuality Quality,
    decimal HealingMultiplier, int MinimumPharmacyLevel)
{
    public const string ConfigurationPath = "life/playable-demo-graded-ointment.json";
}
public sealed record DemoEquipmentSetup(ItemDefinition Item, LifeRecipe Recipe)
{
    public const string HeavySwordPath = "life/playable-demo-heavy-sword.json";
}
public sealed record EquipmentUseRequirements(int MinimumPhysique, CultivationStage MinimumStage,
    string? LearnedSkillId, bool RequiresWithinCarryLimit);
public sealed record LifeRecipe(string Id, LifeSkillKind Skill, Dictionary<string,long> Inputs, string Output,
    int Ticks, string? Slot = null, int Attack = 0, int Defense = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    long? DesiredStock = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? RequiredLocation = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EquipmentUseRequirements? EquipmentRequirements { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LifeRecipeOutcome? Outcome { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ManualOnly { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CookingGrade[]? CookingGrades { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CookForShop { get; init; }
}
public sealed record CookingGrade(int MinimumLevel, string ItemId);
public sealed record LifeRecipeOutcome(int SuccessPercent, int SuccessPercentPerSkillLevel, int FailureMaterialLossPercent);
public sealed record LifeOptions(int TreatmentTicks = 2, int SevereTreatmentTicks = 5, int SevereHerbs = 3,
    int SevereOintment = 1, int SevereHealing = 20, int ExperiencePerCompletion = 10,
    double FineChance = .25, double SuperiorChance = .05, double QualityChancePerLevel = .03,
    double FineMultiplier = 1.25, double SuperiorMultiplier = 1.5);
public sealed record LifeWork(ActionIntent Intent, long DueTick, Dictionary<string,long> Inputs, PaidServiceContract? Service = null,long? DueAtSeconds=null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoInjury? InjuryTreatment { get; init; }
}
public sealed record LifeProductionReceipt(string ActionId, string ActorId, long Tick, string RecipeId, string Output);
public sealed record CraftedEquipment(string Id, string DefinitionId, EquipmentQuality Quality, string Slot, int Attack, int Defense, string ActionId);
public sealed record MedicineEffect(string Id, string ActorId, int Remaining, int Healing, string? BattleId, int NextRound,
    long NextTick, long? NextAtSeconds = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    int BonusHealing = 0)
{
    public int NextHealing(LifeSkillRules rules)
    {
        long total = (long)rules.BleedingPowderHealing + BonusHealing;
        int rounds = rules.BleedingPowderRounds;
        return (int)Math.Min(int.MaxValue, total / rounds + (Remaining == 1 ? total % rounds : 0));
    }
}
public sealed record CombatMedicineUse(string BattleId, string ActorId, int Round);
public sealed class LifeSystemState
{
    public const string MedicineShortcutConfiguration = "life/playable-demo-medicine-shortcuts.json";
    public const int MaximumMedicineShortcutSlots = 8;

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int MedicineShortcutSlots { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool EnableEquipmentSwap { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SpecialMedicine? ExceptionalOintment { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SpecialMedicine[]? GradedOintments { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ResourceMedicine? TrueQiTonic { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ResourceMedicine? SpiritTonic { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoInjuryRules? InjuryRules { get; set; }
    public List<string> FinishedBattles { get; set; } = [];
    public LifeOptions Options { get; set; } = new();
    public List<LifeRecipe> Recipes { get; set; } = [];
    public List<LifeWork> Work { get; set; } = [];
    public List<LifeProductionReceipt> Receipts { get; set; } = [];
    public List<CraftedEquipment> Equipment { get; set; } = [];
    public List<MedicineEffect> Effects { get; set; } = [];
    public List<CombatMedicineUse> CombatUses { get; set; } = [];

    public bool SupportsMedicine(string itemId) =>
        itemId is "ointment" or "bleeding-powder" || AlternateOintment(itemId) is not null || Restorative(itemId) is not null;

    public (ResourceMedicine Medicine, DemoAttribute Resource)? Restorative(string itemId)
    {
        if (TrueQiTonic is { } qi && qi.ItemId == itemId) return (qi, DemoAttribute.TrueQi);
        if (SpiritTonic is { } spirit && spirit.ItemId == itemId) return (spirit, DemoAttribute.SpiritEnergy);
        return null;
    }

    public IEnumerable<SpecialMedicine> AlternateOintments()
    {
        if (GradedOintments is { } grades)
            foreach (var grade in grades) yield return grade;
        if (ExceptionalOintment is { } exceptional) yield return exceptional;
    }

    public SpecialMedicine? AlternateOintment(string itemId)
    {
        if (ExceptionalOintment is { } exceptional && exceptional.ItemId == itemId) return exceptional;
        if (GradedOintments is { } grades)
            foreach (var item in grades)
                if (item.ItemId == itemId) return item;
        return null;
    }
}
