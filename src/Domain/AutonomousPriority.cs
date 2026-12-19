namespace Cultivation.Domain;

public enum InventoryGoalHorizon { Short, Medium, Long }

public sealed record InventoryGoal(InventoryGoalHorizon Horizon, string ResourceId, long Quantity)
{
    public const long MaximumQuantity = 1_000_000;

    public static long MinimumHeld(CharacterState actor, string resourceId) =>
        actor.InventoryGoals?.Where(goal => goal.ResourceId == resourceId)
            .Select(goal => goal.Quantity).DefaultIfEmpty(0).Max() ?? 0;

    public static void Validate(IReadOnlyList<InventoryGoal> goals, IReadOnlyCollection<ItemDefinition> items)
    {
        if (goals.Count > Enum.GetValues<InventoryGoalHorizon>().Length || goals.Any(goal =>
                goal is null || !Enum.IsDefined(goal.Horizon) || goal.Quantity is < 1 or > MaximumQuantity ||
                !items.Any(item => item.Id == goal.ResourceId)) ||
            goals.Select(goal => goal.Horizon).Distinct().Count() != goals.Count)
            throw new InvalidDataException("庫存目標的期限、品項或數量不合法。");
    }
}

public sealed record AutonomousPriority(AutonomousActionCategory Category, int Level, int Order, bool Enabled = true)
{
    public const int FocusLevel = 3;

    public static AutonomousPriority[] Preset(IReadOnlyList<AutonomousActionCategory>? focus = null)
    {
        var categories = Enum.GetValues<AutonomousActionCategory>();
        focus ??= [];
        ValidateFocus(focus);
        return focus.Select((category, index) => new AutonomousPriority(category, FocusLevel, index))
            .Concat(categories.Except(focus).Select((category, index) => new AutonomousPriority(category, 2, focus.Count + index)))
            .ToArray();
    }

    public static void ValidateFocus(IReadOnlyList<AutonomousActionCategory> focus)
    {
        if (focus.Any(category => !Enum.IsDefined(category)) || focus.Distinct().Count() != focus.Count)
            throw new InvalidDataException("The autonomous strategy preset has an invalid or repeated category.");
    }

    public static void Validate(IReadOnlyList<AutonomousPriority> priorities)
    {
        if (priorities.Count != Enum.GetValues<AutonomousActionCategory>().Length ||
            priorities.Any(priority => priority is null || !Enum.IsDefined(priority.Category) ||
                priority.Level is < 0 or > 4 || priority.Order < 0) ||
            priorities.Select(priority => priority.Category).Distinct().Count() != priorities.Count ||
            priorities.Select(priority => (priority.Level, priority.Order)).Distinct().Count() != priorities.Count)
            throw new InvalidDataException("Invalid autonomous priority levels, categories or ordering.");
    }
}
