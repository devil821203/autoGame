namespace Cultivation.Domain;

public sealed record CombatRules(long RoundTicks = 2, int MaximumRounds = 20,
    int DamageVariance = 2, int PowerMultiplier = 2, double RetreatChance = 0.8,
    int MinimumEngageHealth = 30, long MaximumLootStones = 25, long VictoryExperience = 5,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? PhysicalDefenseScale = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoCombatChannelRules? DemoChannels { get; init; }
}
public enum CombatStatus { Active, Victory, Draw, Retreated }
public sealed record CombatEncounter(string Id, string InitiatorId, string DefenderId,
    long StartedTick, long NextRoundTick, int Rounds = 0, CombatStatus Status = CombatStatus.Active,
    string? WinnerId = null, long? EndedTick = null, bool InitiatorBoost = false,
    bool DefenderBoost = false, long InitiatorCommandTick = -1, long DefenderCommandTick = -1,
    List<string>? Allies = null, List<string>? PreparedAllies = null, List<string>? CommandedAllies = null, long AllyCommandTick = -1,
    List<string>? Withdrawn = null);
public sealed record LootReceipt(string CombatId, long Tick, string WinnerId, string LoserId, string ResourceId, long Quantity);

public static class CombatMath
{
    public static int Damage(int attack, int defense, int multiplier = 1, int variance = 0, int? defenseScale = null,
        int damagePercent = 100)
    {
        long baseDamage = (long)attack * multiplier + variance;
        if (defenseScale is null && damagePercent == 100) return (int)Math.Clamp(baseDamage - defense, 1, 100);
        decimal raw = damagePercent == 100 ? baseDamage : decimal.Floor(baseDamage * (decimal)damagePercent / 100);
        if (defenseScale is not int scale) return (int)Math.Clamp(raw - defense, 1, 100);
        decimal reduced = decimal.Floor(raw * scale / ((long)scale + Math.Max(0, defense)));
        return (int)Math.Clamp(reduced, 1, 100);
    }
}
