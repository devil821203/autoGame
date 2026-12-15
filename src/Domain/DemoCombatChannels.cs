namespace Cultivation.Domain;

public enum BoardAttackChannel { Physical, Spirit, Spell }

public sealed record DemoCombatChannelRules(int SpiritDefenseScale, int SpellDefenseScale, int SpiritCost, int TrueQiCost,
    int AutomaticReserveCasts = 1,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoHitRules? Hit = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoCriticalRules? Critical = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoPenetrationRules? Penetration = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoControlRules? Control = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    int EfficiencyReference = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool ChannelInitiative = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoBoardRetreatRules? Retreat = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string[]? PhysicalTechniques = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoEarthStepRules? EarthStep = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoReinforcementRules? Reinforcement = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoCombatElementRules? Elements = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoCombatMedicineRules? Medicine = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool WaterGuidance = false)
{
    public const string ConfigurationPath = "combat/playable-demo-channels.json";

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int[]? PhysicalTechniqueSlotsByRealm { get; init; }

    public void Validate()
    {
        if (SpiritDefenseScale is < 1 or > 1000 || SpellDefenseScale is < 1 or > 1000 ||
            SpiritCost is < 1 or > 1000 || TrueQiCost is < 1 or > 1000 || AutomaticReserveCasts is < 0 or > 10)
            throw new InvalidDataException($"{ConfigurationPath}: invalid channel defense scale or casting cost");
        Hit?.Validate();
        Critical?.Validate();
        Penetration?.Validate();
        Control?.Validate();
        Retreat?.Validate();
        EarthStep?.Validate();
        Reinforcement?.Validate();
        Elements?.Validate();
        Medicine?.Validate();
        if (WaterGuidance && Elements is null)
            throw new InvalidDataException($"{ConfigurationPath}: WaterGuidance requires Elements");
        if (PhysicalTechniques is { } techniques && (techniques.Length == 0 || techniques.Any(string.IsNullOrWhiteSpace) ||
            techniques.Distinct(StringComparer.Ordinal).Count() != techniques.Length))
            throw new InvalidDataException($"{ConfigurationPath}: invalid physical technique list");
        if (PhysicalTechniqueSlotsByRealm is { } slots &&
            (PhysicalTechniques is null || slots.Length != 2 || slots.Any(value => value is < 0 or > 100) || slots[0] > slots[1]))
            throw new InvalidDataException($"{ConfigurationPath}: invalid physical technique slots by realm");
        if (EfficiencyReference is < 0 or > 1000)
            throw new InvalidDataException($"{ConfigurationPath}: invalid casting efficiency reference");
    }

    public bool ValidSpiritExpenditure(int spent, int rounds) => spent >= 0 &&
        (EfficiencyReference == 0
            ? spent % SpiritCost == 0 && (long)spent <= (long)rounds * SpiritCost
            : (long)spent <= (long)rounds * SpiritCost * 2);
}

public sealed record DemoEarthStepRules(int TrueQiCost, int Distance, int ConcealedRounds)
{
    internal void Validate()
    {
        if (TrueQiCost is < 1 or > 1000 || Distance is < 1 or > 4 || ConcealedRounds is < 1 or > 3)
            throw new InvalidDataException($"{DemoCombatChannelRules.ConfigurationPath}: invalid earth step rules");
    }
}

public sealed record DemoReinforcementRules(int TrueQiCost, int NeighborDistance, int PhysicalDefenseBonus, int DurationRounds)
{
    internal void Validate()
    {
        if (TrueQiCost is < 1 or > 1000 || NeighborDistance is < 1 or > 4 ||
            PhysicalDefenseBonus is < 1 or > 100 || DurationRounds is < 1 or > 3)
            throw new InvalidDataException($"{DemoCombatChannelRules.ConfigurationPath}: invalid physical reinforcement rules");
    }
}

public sealed record DemoCombatMedicineRules(int SpiritEfficiencyReference, int BonusPercentPerPoint, int MaximumBonusPercent)
{
    internal void Validate()
    {
        if (SpiritEfficiencyReference is < 0 or > 1000 || BonusPercentPerPoint is < 1 or > 100 || MaximumBonusPercent is < 1 or > 100)
            throw new InvalidDataException($"{DemoCombatChannelRules.ConfigurationPath}: invalid medicine amplification rules");
    }
}

public sealed record DemoBoardRetreatRules(int BasePercent, int PercentPerSpeedPoint, int PercentPerExtraHex,
    int ForestCoverBonus, int MinimumPercent, int MaximumPercent,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? AutomaticHealthThreshold = null)
{
    internal void Validate()
    {
        if (BasePercent is < 0 or > 100 || PercentPerSpeedPoint is < 0 or > 20 ||
            PercentPerExtraHex is < 0 or > 20 || ForestCoverBonus is < 0 or > 50 ||
            MinimumPercent < 0 || MaximumPercent > 100 || MinimumPercent > MaximumPercent ||
            AutomaticHealthThreshold is < 1 or > 99)
            throw new InvalidDataException($"{DemoCombatChannelRules.ConfigurationPath}: invalid board retreat chance");
    }

    public int Chance(int speed, int opponentSpeed, int distance, bool forest) =>
        (int)Math.Clamp(BasePercent + (long)(speed - opponentSpeed) * PercentPerSpeedPoint +
            (long)Math.Max(0, distance - 1) * PercentPerExtraHex + (forest ? ForestCoverBonus : 0),
            MinimumPercent, MaximumPercent);
}

public sealed record DemoHitRules(int BasePercent, int MinimumPercent, int PercentPerPoint)
{
    internal void Validate()
    {
        if (BasePercent is < 1 or > 100 || MinimumPercent < 0 || MinimumPercent > BasePercent ||
            PercentPerPoint is < 1 or > 20)
            throw new InvalidDataException($"{DemoCombatChannelRules.ConfigurationPath}: invalid hit chance values");
    }

    public int Chance(int precision, int perception) =>
        (int)Math.Clamp(BasePercent + ((long)precision - perception) * PercentPerPoint, MinimumPercent, 100);
}

public sealed record DemoCriticalRules(int ChancePercent, int DamagePercent)
{
    internal void Validate()
    {
        if (ChancePercent is < 0 or > 100 || DamagePercent is < 101 or > 300)
            throw new InvalidDataException($"{DemoCombatChannelRules.ConfigurationPath}: invalid critical chance or damage percent");
    }
}

public sealed record DemoPenetrationRules(int PhysicalPercent, int SpiritPercent, int SpellPercent)
{
    internal void Validate()
    {
        if (PhysicalPercent is < 0 or > 100 || SpiritPercent is < 0 or > 100 || SpellPercent is < 0 or > 100)
            throw new InvalidDataException($"{DemoCombatChannelRules.ConfigurationPath}: invalid defense penetration percent");
    }

    public int Percent(BoardAttackChannel channel) => channel switch
    {
        BoardAttackChannel.Physical => PhysicalPercent,
        BoardAttackChannel.Spirit => SpiritPercent,
        BoardAttackChannel.Spell => SpellPercent,
        _ => throw new ArgumentOutOfRangeException(nameof(channel))
    };
}

public sealed record DemoControlRules(int MinimumAdvantage, int RecoveryRounds)
{
    internal void Validate()
    {
        if (MinimumAdvantage is < 1 or > 100 || RecoveryRounds is < 1 or > 10)
            throw new InvalidDataException($"{DemoCombatChannelRules.ConfigurationPath}: invalid control or recovery values");
    }
}

public sealed record DemoBattleReserve(int SpentSpirit, int SpiritAbsorbed, int QiAbsorbed,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    int SkipTurnRound = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    int ConcealedThroughRound = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    int ReinforcedThroughRound = 0);
