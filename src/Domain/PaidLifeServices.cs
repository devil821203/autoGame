namespace Cultivation.Domain;

public enum ServiceMaterialSource { Client, Provider }
public sealed record PaidServiceRules(int RequestActionPoints, double MedicalUtility, Dictionary<string, long> LaborFees,
    Dictionary<string, long> MaterialPrices);
public sealed record DemoClinicRules(BuildingDefinition Building, int TreatmentSlots, string OperatingItem, long OperatingUnits)
{
    public const string ConfigurationPath = "life/playable-demo-clinic.json";
    public const string BuildingId = "organization-clinic";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool EnableSettlementClinics { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool EnablePrivateClinics { get; init; }
}
public sealed record PrivateClinicInstallation(string Id, string DoctorId, string VillageId, HexCoord Position, long OpenedAtTick, long Sequence);
public sealed record PaidServiceContract(string ClientId, string ProviderId, ServiceMaterialSource MaterialSource,
    string ServiceId, long Fee, long StartedTick, string LocationId, HexCoord? Position)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DemoInjury? InjuryTreatment { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ClinicId { get; init; }
}
public sealed record PaidServiceReceipt(string ActionId, PaidServiceContract Contract, bool Success, long Tick, string? Output);
