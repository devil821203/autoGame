namespace Cultivation.Domain;

public enum DemoAttribute
{
    SpiritShield, SpiritEnergy, SpiritAttack, SpiritDefense, SpiritResistance, SoulFoundation,
    SpiritEfficiency, SpiritRecovery, SpiritShieldRecovery, SpiritPrecision, DivineSense, SpiritSpeed, SpiritControl,
    Health, Stamina, PhysicalAttack, PhysicalDefense, PhysicalResistance, Physique,
    PhysicalEfficiency, StaminaRecovery, HealthRecovery, Dexterity, Senses, Agility, PhysicalControl,
    QiShield, TrueQi, SpellAttack, SpellDefense, QiResistance, Meridians,
    QiEfficiency, QiRecovery, QiShieldRecovery, QiPrecision, QiSense, QiSpeed, QiControl
}

public sealed record DemoAttributeRule(DemoAttribute Id, string Name, CultivationAspect PrimaryAspect,
    decimal BaseValue, decimal SpiritPerLevel, decimal BodyPerLevel, decimal QiPerLevel, MortalAttribute? LegacyAttribute = null);

public sealed record DemoAttributeAdjustment(string Source, decimal Flat, decimal Percent, bool Persistent = false);

public sealed record DemoAttributeValue(decimal StartingValue, decimal FoundationBonus, decimal BaseValue,
    decimal EffectiveValue, IReadOnlyList<DemoAttributeAdjustment> Sources);

public sealed record DemoAttributeRules(DemoAttributeRule[] Attributes,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool InnateComprehension = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? RestRecoveryReference = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    decimal? TrueQiRestMultiplier = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? PhysicalEffortReference = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    decimal? SpiritRestMultiplier = null)
{
    public const string ConfigurationPath = "characters/playable-demo-attributes.json";

    public void Validate()
    {
        const int count = (int)DemoAttribute.QiControl + 1;
        if (Attributes is null || Attributes.Length != count)
            throw new InvalidDataException($"{ConfigurationPath}: Attributes must contain each of the 39 IDs once");
        if (RestRecoveryReference is < 1 or > 100)
            throw new InvalidDataException($"{ConfigurationPath}: RestRecoveryReference must be between 1 and 100");
        if (TrueQiRestMultiplier is < 0.01m or > 1)
            throw new InvalidDataException($"{ConfigurationPath}: TrueQiRestMultiplier must be between 0.01 and 1");
        if (SpiritRestMultiplier is < 0.01m or > 1)
            throw new InvalidDataException($"{ConfigurationPath}: SpiritRestMultiplier must be between 0.01 and 1");
        if (PhysicalEffortReference is < 1 or > 100)
            throw new InvalidDataException($"{ConfigurationPath}: PhysicalEffortReference must be between 1 and 100");
        ulong seen = 0;
        foreach (var rule in Attributes)
        {
            if (rule is null || (uint)rule.Id >= count || (seen & (1UL << (int)rule.Id)) != 0)
                throw new InvalidDataException($"{ConfigurationPath}: missing, invalid or duplicate attribute ID");
            seen |= 1UL << (int)rule.Id;
            // Each range has the same thirteen roles, and IDs are stable in saves/settings.
            var primary = (CultivationAspect)((int)rule.Id / 13);
            if (rule.PrimaryAspect != primary || string.IsNullOrWhiteSpace(rule.Name) || rule.BaseValue < 0 ||
                rule.SpiritPerLevel < 0 || rule.BodyPerLevel < 0 || rule.QiPerLevel < 0 ||
                rule.LegacyAttribute is { } legacy && !Enum.IsDefined(legacy))
                throw new InvalidDataException($"{ConfigurationPath}: invalid base, name, aspect or coefficient for {rule.Id}");
        }
    }
}

public static class DemoAttributeCalculator
{
    public static DemoAttributeValue Value(WorldState world, CharacterState actor, DemoAttributeRule rule)
    {
        var injury = InjuryAdjustment(world, actor, rule.Id);
        if (rule.Id is not (DemoAttribute.PhysicalAttack or DemoAttribute.PhysicalDefense) || world.Advancement is null)
            return injury is null ? Value(actor, rule) : Value(actor, rule, [injury]);

        bool attack = rule.Id == DemoAttribute.PhysicalAttack;
        var weapon = CharacterProgression.LegacyWeaponBonuses(actor, world.Advancement);
        int legacy = attack ? weapon.Attack : weapon.Defense;
        int crafted = attack ? actor.EquipmentAttackBonus : actor.EquipmentDefenseBonus;
        var equipment = new List<DemoAttributeAdjustment>();
        if (injury is not null) equipment.Add(injury);
        if (legacy != 0)
        {
            string source = world.Items.FirstOrDefault(item => item.Id == actor.EquippedWeaponId)?.Name ?? "武器";
            equipment.Add(new(source, legacy, 0));
        }
        if (crafted != 0) equipment.Add(new("鍛造裝備", crafted, 0));
        return Value(actor, rule, equipment);
    }

    private static DemoAttributeAdjustment? InjuryAdjustment(WorldState world, CharacterState actor, DemoAttribute attribute)
    {
        if (actor.DemoInjuries is not { Count: > 0 } injuries || world.LifeSystem?.InjuryRules is not { } rules) return null;
        DemoInjuryKind? kind = attribute switch
        {
            DemoAttribute.Agility or DemoAttribute.PhysicalControl => DemoInjuryKind.Body,
            DemoAttribute.QiControl or DemoAttribute.QiSpeed => DemoInjuryKind.Meridians,
            DemoAttribute.SpiritControl or DemoAttribute.SpiritSpeed => DemoInjuryKind.Mind,
            _ => null
        };
        if (kind is null || injuries.FirstOrDefault(item => item.Kind == kind) is not { } wound) return null;
        var grade = rules.Grades.Single(item => item.Severity == wound.Severity);
        return new(grade.Name, 0, -grade.PenaltyPercent);
    }

    public static DemoAttributeValue Value(CharacterState actor, DemoAttributeRule rule,
        IEnumerable<DemoAttributeAdjustment>? adjustments = null)
    {
        var cultivation = actor.MortalCultivation;
        decimal starting = rule.BaseValue;
        decimal foundation = 0;
        var sources = new List<DemoAttributeAdjustment>();
        if (cultivation is not null)
        {
            foundation = cultivation.SpiritLevel * rule.SpiritPerLevel +
                cultivation.BodyLevel * rule.BodyPerLevel + cultivation.QiLevel * rule.QiPerLevel;
            if (rule.LegacyAttribute is { } legacy)
            {
                starting = cultivation.BaseAttributes.TryGetValue(legacy, out int original) ? original : starting;
                foundation += cultivation.AttributeGrowth.GetValueOrDefault(legacy);
                foreach (var (source, modifiers) in actor.CurrentAttributeModifiers)
                    if (modifiers.TryGetValue(legacy, out long value) && value != 0)
                        sources.Add(new(source, value, 0));
            }
        }
        if (adjustments is not null) sources.AddRange(adjustments);
        decimal core = starting + foundation;
        // Apply fixed contributions before the combined percentage. Round when a consumer needs whole units.
        decimal fixedValue = Math.Max(0, core + sources.Sum(source => source.Flat));
        decimal factor = Math.Max(0, 1 + sources.Sum(source => source.Percent) / 100);
        bool locked = rule.Id is DemoAttribute.TrueQi or DemoAttribute.QiShield &&
            (cultivation is null || cultivation.Stage == CultivationStage.Mortal);
        return new(starting, foundation, core, locked ? 0 : fixedValue * factor, sources.AsReadOnly());
    }
}
