namespace Cultivation.Domain;

public enum BoardAttackChannel { Physical, Spirit, Spell }

public sealed record DemoCombatChannelRules(int SpiritDefenseScale, int SpellDefenseScale, int SpiritCost, int TrueQiCost,
    int AutomaticReserveCasts = 1)
{
    public const string ConfigurationPath = "combat/playable-demo-channels.json";

    public void Validate()
    {
        if (SpiritDefenseScale is < 1 or > 1000 || SpellDefenseScale is < 1 or > 1000 ||
            SpiritCost is < 1 or > 1000 || TrueQiCost is < 1 or > 1000 || AutomaticReserveCasts is < 0 or > 10)
            throw new InvalidDataException($"{ConfigurationPath}: invalid channel defense scale or casting cost");
    }
}

public sealed record DemoBattleReserve(int SpentSpirit, int SpiritAbsorbed, int QiAbsorbed);
