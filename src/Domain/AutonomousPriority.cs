namespace Cultivation.Domain;

public sealed record AutonomousPriority(AutonomousActionCategory Category, int Level, int Order, bool Enabled = true)
{
    public static AutonomousPriority[] Preset(IReadOnlyList<AutonomousActionCategory>? focus = null)
    {
        var categories = Enum.GetValues<AutonomousActionCategory>();
        focus ??= [];
        ValidateFocus(focus);
        return focus.Select((category, index) => new AutonomousPriority(category, 3, index))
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
