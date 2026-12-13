namespace Cultivation.Domain;

public enum DemoCombatElement { Metal = 1, Water, Wood, Fire, Earth }

public sealed record DemoCombatElementRules(int ImbuementQiCost, int CounterDamagePercent, DemoCombatElement RankedWolfElement)
{
    internal void Validate()
    {
        if (ImbuementQiCost is < 1 or > 1000 || CounterDamagePercent is < 1 or > 100 ||
            !Enum.IsDefined(RankedWolfElement))
            throw new InvalidDataException($"{DemoCombatChannelRules.ConfigurationPath}: invalid elemental combat rules");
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
