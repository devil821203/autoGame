namespace Cultivation.Domain;

public enum BattleSide { Left, Right }
public enum BoardBattlePhase { Active, Finished }
public readonly record struct BattleCell(int Row, int Depth)
{
    public bool InBounds => Row is >= 0 and < 5 && Depth is >= 0 and < 5;
}
public sealed record BoardFighter(string ActorId, BattleSide Side, BattleCell Cell,
    int Speed, int Range, bool Ranged = false);
public sealed record BoardTurn(string BattleId, int Round, BattleCell? MoveTo = null, string? AttackTargetId = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public BoardAttackChannel Channel { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Retreat { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? TechniqueId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool EarthStep { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Reinforce { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoCombatElement? Element { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool GuideWater { get; init; }
}
public sealed record BoardQueuedTurn(string ActorId, BoardTurn Order);
public sealed record BoardTechniqueUse(string ActorId, string TechniqueId, int Round, int StaminaCost);
public sealed record BoardWeaknessObservation(string ObserverId, string TargetId, int SuccessfulHits, int LastObservedRound,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool Perceived = false);
public sealed class BoardBattle
{
    public bool PlayerAutoCombat { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PlayerAutoRetreat { get; set; }
    public string Id { get; set; } = "board-demo";
    public int Round { get; set; }
    public BoardBattlePhase Phase { get; set; }
    public BattleSide? Winner { get; set; }
    public List<BoardFighter> Fighters { get; set; } = [];
    public List<BoardQueuedTurn> Orders { get; set; } = [];
    public List<string> LastInitiative { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, DemoBattleReserve>? DemoReserves { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RetreatedActorId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<BoardTechniqueUse>? TechniqueUses { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<BoardWeaknessObservation>? WeaknessObservations { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, Dictionary<DemoInjuryKind, int>>? InjuryDamage { get; set; }
}
public sealed record BoardBattleRules(int MaximumRounds = 100);
public sealed record BoardScenarioSettings(List<BoardFighter> Fighters);


public static class BoardBattleGeometry
{
    public static bool Concealed(BoardBattle battle, string actorId, int round) =>
        battle.DemoReserves?.GetValueOrDefault(actorId) is { ConcealedThroughRound: > 0 } reserve &&
        reserve.ConcealedThroughRound >= round;

    public static int Distance(BattleCell own, BattleCell enemy) => own.Depth + 1 + enemy.Depth + Math.Abs(own.Row - enemy.Row);
    public static bool CanTarget(BoardFighter actor, BoardFighter target, IEnumerable<BoardFighter> livingEnemies) =>
        actor.Side != target.Side && Distance(actor.Cell, target.Cell) <= actor.Range &&
        (actor.Ranged || actor.Cell.Row == target.Cell.Row && !livingEnemies.Any(e => e.Cell.Row == target.Cell.Row && e.Cell.Depth < target.Cell.Depth));
    public static bool CanMove(BoardFighter actor, BattleCell destination, IEnumerable<BoardFighter> fighters) =>
        destination.InBounds && Math.Abs(actor.Cell.Row - destination.Row) + Math.Abs(actor.Cell.Depth - destination.Depth) <= 1 &&
        !fighters.Any(f => f.ActorId != actor.ActorId && f.Side == actor.Side && f.Cell == destination);
}

