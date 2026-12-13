namespace Cultivation.Domain;

public enum BoardAttackChannel { Physical, Spirit, Spell }

public sealed record DemoCombatChannelRules(int SpiritDefenseScale, int SpellDefenseScale, int SpiritCost, int TrueQiCost,
    int AutomaticReserveCasts = 1,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoHitRules? Hit = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoCriticalRules? Critical = null)
{
    public const string ConfigurationPath = "combat/playable-demo-channels.json";

    public void Validate()
    {
        if (SpiritDefenseScale is < 1 or > 1000 || SpellDefenseScale is < 1 or > 1000 ||
            SpiritCost is < 1 or > 1000 || TrueQiCost is < 1 or > 1000 || AutomaticReserveCasts is < 0 or > 10)
            throw new InvalidDataException($"{ConfigurationPath}: invalid channel defense scale or casting cost");
        Hit?.Validate();
        Critical?.Validate();
    }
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

public sealed record DemoBattleReserve(int SpentSpirit, int SpiritAbsorbed, int QiAbsorbed);
