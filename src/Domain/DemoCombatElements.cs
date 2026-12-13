namespace Cultivation.Domain;

public enum DemoCombatElement { Metal = 1, Water, Wood, Fire, Earth }

public sealed record DemoCombatElementRules(int ImbuementQiCost, int CounterDamagePercent, DemoCombatElement RankedWolfElement,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DemoCombatWeaknessRules? RankedWolfWeakness = null)
{
    internal void Validate()
    {
        if (ImbuementQiCost is < 1 or > 1000 || CounterDamagePercent is < 1 or > 100 ||
            !Enum.IsDefined(RankedWolfElement))
            throw new InvalidDataException($"{DemoCombatChannelRules.ConfigurationPath}: invalid elemental combat rules");
        if (RankedWolfWeakness is { } weakness && (!Enum.IsDefined(weakness.Channel) ||
            weakness.ObservationHits is < 1 or > 10 || weakness.DamageBonusPercent is < 1 or > 100 ||
            weakness.PerceptionThreshold is < 1 or > 1000))
            throw new InvalidDataException($"{DemoCombatChannelRules.ConfigurationPath}: invalid ranked wolf weakness");
    }

    public static bool Generates(DemoCombatElement source, DemoCombatElement receiver) => (source, receiver) is
        (DemoCombatElement.Metal, DemoCombatElement.Water) or
        (DemoCombatElement.Water, DemoCombatElement.Wood) or
        (DemoCombatElement.Wood, DemoCombatElement.Fire) or
        (DemoCombatElement.Fire, DemoCombatElement.Earth) or
        (DemoCombatElement.Earth, DemoCombatElement.Metal);

    public static bool Counters(DemoCombatElement source, DemoCombatElement receiver) => (source, receiver) is
        (DemoCombatElement.Metal, DemoCombatElement.Wood) or
        (DemoCombatElement.Wood, DemoCombatElement.Earth) or
        (DemoCombatElement.Earth, DemoCombatElement.Water) or
        (DemoCombatElement.Water, DemoCombatElement.Fire) or
        (DemoCombatElement.Fire, DemoCombatElement.Metal);
}

public sealed record DemoCombatWeaknessRules(BoardAttackChannel Channel, int ObservationHits, int DamageBonusPercent,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? PerceptionThreshold = null);
