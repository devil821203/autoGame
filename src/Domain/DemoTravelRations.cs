namespace Cultivation.Domain;

public sealed record DemoTravelRationRules(int StepsPerRation, int HungryStamina, int HungryMindset, int HungryHealth)
{
    public const string ConfigurationPath = "world/playable-demo-travel-rations.json";

    public void Validate()
    {
        if (StepsPerRation is < 1 or > 100 || HungryStamina is < 1 or > 20 ||
            HungryMindset is < 1 or > 100 || HungryHealth is < 1 or > 20)
            throw new InvalidDataException($"{ConfigurationPath}: invalid travel interval or hunger penalty");
    }
}

public sealed record DemoTravelRationProgress(int Steps, long MissedMeals);

public sealed class DemoTravelRations
{
    public required DemoTravelRationRules Rules { get; init; }
    public Dictionary<string, DemoTravelRationProgress> Progress { get; init; } = new(StringComparer.Ordinal);

    public long Needed(string actorId, int remainingSteps) =>
        ((long)(Progress.GetValueOrDefault(actorId)?.Steps ?? 0) + remainingSteps) / Rules.StepsPerRation;
}
