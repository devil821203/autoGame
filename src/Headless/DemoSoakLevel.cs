using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Cultivation.AI;
using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;

namespace Cultivation.Headless;

public sealed record DemoSoakLevel(string Name, int Years, int CheckpointDays, int? DayLimit)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CompressCheckpoints { get; init; }

    public static DemoSoakLevel Parse(string name) => name switch
    {
        "L0" => new(name, 1, 7, 7),
        "L1" => new(name, 1, 30, 30),
        "L2" => new(name, 1, 120, null),
        "L3" => new(name, 10, 120, null),
        "L4" => new(name, 50, 120, null),
        "L5" => new(name, 100, 120, null),
        _ => throw new ArgumentException("Choose a soak level from L0 to L5.", nameof(name))
    };

    internal const string ManifestName = "d11-run.json";

    internal static DemoSoakLevel ForRun(string name, int? checkpointDays, bool compression)
    {
        if (checkpointDays is < 1 or > 120) throw new ArgumentOutOfRangeException(nameof(checkpointDays));
        var level = Parse(name);
        return level with { CheckpointDays = checkpointDays ?? level.CheckpointDays, CompressCheckpoints = compression };
    }

    internal string VerifyManifest(string root, ulong seed, GameConfiguration configuration, bool hasCheckpoint, bool compactDecisions,
        bool existingOnly = false)
    {
        string content = ContentProfile.Fingerprint(configuration.CaptureContent());
        var assemblies = new[] { typeof(DemoSoak).Assembly, typeof(SimulationEngine).Assembly,
            typeof(WorldState).Assembly, typeof(SqliteWorldStore).Assembly, typeof(IActionPlanner).Assembly };
        var fingerprint = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (Assembly assembly in assemblies)
        {
            using var bytes = File.OpenRead(assembly.Location);
            fingerprint.Add(assembly.GetName().Name!, Convert.ToHexString(SHA256.HashData(bytes)));
        }
        var manifest = JsonSerializer.Serialize(new { Version = 2, Seed = seed, Level = this,
            ContentFingerprint = content, Assemblies = fingerprint, CompactDecisions = compactDecisions });
        string path = Path.Combine(root, ManifestName);
        if (File.Exists(path))
            DemoSoak.VerifyDailyReport(path, manifest, identifyManifestFields: true);
        else
        {
            if (existingOnly) throw new FileNotFoundException("The original soak manifest is required.", path);
            if (hasCheckpoint || Directory.EnumerateFiles(root, "day-*.json").Any())
                throw new InvalidDataException("Existing legacy soak data needs its original command or a new level directory.");
            DemoSoak.PublishDailyReport(path, manifest);
        }
        return content;
    }
}
