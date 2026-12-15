namespace Cultivation.Domain;

public sealed record AutonomousPriority(AutonomousActionCategory Category, int Level, int Order, bool Enabled = true)
{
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
