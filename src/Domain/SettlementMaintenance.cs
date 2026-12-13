namespace Cultivation.Domain;

public sealed record SettlementMaintenanceRules(int IntervalDays, int Wear, int Repair, int MinimumCondition,
    long Wood, long Wage)
{
    public const int FullCondition = 100;
    public const string ConfigurationPath = "settlements/playable-demo-maintenance.json";

    public void Validate()
    {
        if (IntervalDays is < 1 or > 120 || Wear is < 1 or > FullCondition || Repair is < 1 or > FullCondition ||
            MinimumCondition is < 1 or > FullCondition || Wood <= 0 || Wage <= 0)
            throw new InvalidDataException($"{ConfigurationPath}: invalid maintenance interval, condition, wood or wages");
    }
}

public sealed record SettlementMaintenanceReceipt(string BuildingId, string OwnerId, long Tick, int Before, int After,
    bool Worn, bool Repaired, int? WorkerShift);
