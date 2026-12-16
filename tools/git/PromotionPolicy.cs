using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GitStages;

internal static partial class Identity
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };
    public static byte[] Bytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Json);
    public static string Hash(byte[] value) => Convert.ToHexString(SHA256.HashData(value)).ToLowerInvariant();
    public static string Digest<T>(T value) => Hash(Bytes(value));

    [GeneratedRegex("^(?:[0-9a-f]{40}|[0-9a-f]{64})$")]
    private static partial Regex CommitPattern();
    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex DigestPattern();
    public static string Commit(string value) => CommitPattern().IsMatch(value) ? value
        : throw new InvalidDataException("必須使用完整小寫 Git SHA");
    public static string Sha256(string value) => DigestPattern().IsMatch(value) ? value
        : throw new InvalidDataException("必須使用完整小寫 SHA-256");
}

internal sealed record Rule(string Kind, string Path, string Class);
internal sealed record LegacyExclusion(string Path, string Oid);
internal sealed record TestProfile(string Id, string[] Dev, string[] Sit, string[] Preprod, bool FullRelease);
internal sealed record Policy(string Version, string Status, string Remote, Rule[] Rules,
    LegacyExclusion[] LegacyExclusions, TestProfile[] Profiles, long MaxBlobBytes, long MaxEvidenceBytes,
    string[] MachineKeys, string[] OwnerKeys);
internal sealed record ClassifiedFile(TreeFile File, string Category);
internal sealed record Problem(string? Path, string Reason);
internal sealed record ProjectedChange(string Path, string Status);
internal sealed record Projection(string Source, string Target, string? Expected, string PolicyHash, string Profile,
    string CommonHash, string Candidate, string Operation, ClassifiedFile[] Included, ClassifiedFile[] Excluded,
    Problem[] Problems)
{
    public ProjectedChange[] Changes { get; init; } = [];
}

internal sealed partial class PromotionPolicy
{
    public const string VersionedPath = "tools/git/branch-policy.json";
    public static readonly string[] Targets = ["sit", "uat", "preprod", "prod"];
    public static readonly HashSet<string> Common = ["runtime", "build", "public", "license"];
    private static readonly HashSet<string> Categories = [.. Common, "tests", "dev_docs", "dev_tools", "legacy", "forbidden"];

    public Policy Rules { get; }
    public string Hash { get; }
    public PromotionPolicy(byte[] bytes)
    {
        Rules = JsonSerializer.Deserialize<Policy>(bytes, Identity.Json) ?? throw new InvalidDataException("缺少分類策略");
        Hash = Identity.Hash(bytes);
        if (Rules.Remote != "origin" || Rules.Status is not ("reviewed" or "draft") ||
            Rules.MaxBlobBytes is < 1 or > 52_428_800 || Rules.MaxEvidenceBytes is < 1 or > 10_485_760 ||
            Rules.Rules.Length == 0 || Rules.Profiles.Length == 0)
            throw new InvalidDataException("策略目標、狀態或預算不符");
        foreach (var rule in Rules.Rules)
            if (!Categories.Contains(rule.Class) ||
                rule.Kind switch
                {
                    "exact" => !SafePath(rule.Path),
                    "prefix" => !rule.Path.EndsWith('/') || !SafePath(rule.Path[..^1]),
                    _ => true
                }) throw new InvalidDataException($"非法規則：{rule.Path}");
        foreach (var item in Rules.LegacyExclusions)
        {
            Identity.Commit(item.Oid);
            if (!SafePath(item.Path)) throw new InvalidDataException("歷史排除路徑非法");
        }
        foreach (string key in Rules.MachineKeys.Concat(Rules.OwnerKeys)) Identity.Sha256(key);
        if (Rules.MachineKeys.Intersect(Rules.OwnerKeys).Any())
            throw new InvalidDataException("人工與機器證據必須使用不同的信任來源");
        if (Rules.LegacyExclusions.Select(x => x.Path).Distinct().Count() != Rules.LegacyExclusions.Length ||
            Rules.Profiles.Select(profile => profile.Id).Distinct().Count() != Rules.Profiles.Length ||
            Rules.Profiles.Any(profile => !Label().IsMatch(profile.Id) ||
                !ValidTests(profile.Dev) || !ValidTests(profile.Sit) || !ValidTests(profile.Preprod)))
            throw new InvalidDataException("重複歷史排除資料或測試矩陣無效");
    }

    private static bool ValidTests(string[] tests) => tests.Length > 0 && tests.All(test => Label().IsMatch(test))
        && tests.Distinct().Count() == tests.Length;
    public TestProfile Profile(string name) => Rules.Profiles.SingleOrDefault(item => item.Id == name)
        ?? throw new InvalidDataException("未定義的驗收矩陣");
    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,63}$")]
    internal static partial Regex Label();
    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])$", RegexOptions.IgnoreCase)]
    private static partial Regex Reserved();
    [GeneratedRegex(@"(?i)(^|/)(\.env($|\.)|\.ssh/|id_rsa($|\.)|id_ed25519($|\.)|credentials\.json$)|\.(pfx|p12|pem|key)$")]
    private static partial Regex SecretName();
    [GeneratedRegex(@"(?i)(^|/)(saves|bin|obj|\.godot)(/|$)|\.(sqlite[0-9]?|db|exe|dll|zip|7z|pck|pyc|log|tmp)$")]
    private static partial Regex Restricted();
    [GeneratedRegex(@"-----BEGIN (?:[A-Z]+ )*PRIVATE KEY-----|gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{25,}|(?:AKIA|ASIA)[A-Z0-9]{16}|https://[^ /:@]{1,80}:[^ /@]{8,}@")]
    internal static partial Regex SecretContent();
    public static bool SafePath(string path) => path.IsNormalized() && path.Split('/').All(part =>
        part.Length > 0 && part is not ("." or "..") && !part.Equals(".git", StringComparison.OrdinalIgnoreCase) &&
        !part.EndsWith('.') && !part.EndsWith(' ') && !part.Any(c => c < 32 || "<>:\"|?*\\".Contains(c)) &&
        !Reserved().IsMatch(part.Split('.')[0]));
    public static bool EvidencePath(string path) => SafePath(path) && !SecretName().IsMatch(path);
    public static bool Sensitive(TreeFile file) => SecretName().IsMatch(file.Path);
    public static bool RestrictedPath(string path) => Restricted().IsMatch(path);
    public static string CommonDigest(IEnumerable<TreeFile> files) => Identity.Digest(files
        .OrderBy(file => file.Path, Utf8PathComparer.Instance).Select(file => new { file.Path, file.Mode, file.Oid }).ToArray());

    public Projection Plan(string source, string target, string? expected, string profile, TreeFile[] tree)
    {
        if (!Targets.Contains(target)) throw new InvalidDataException("目標必須為 sit、uat、preprod 或 prod");
        Profile(profile);
        var include = new List<ClassifiedFile>();
        var exclude = new List<ClassifiedFile>();
        var problems = new List<Problem>();
        var reviewedExclusions = Rules.LegacyExclusions.ToDictionary(entry => entry.Path, entry => entry.Oid, StringComparer.Ordinal);
        foreach (var file in tree)
        {
            var matches = Rules.Rules.Where(rule => rule.Kind == "exact" ? file.Path == rule.Path :
                file.Path.StartsWith(rule.Path, StringComparison.Ordinal)).ToArray();
            string classification = matches.Length == 1 ? matches[0].Class : "unknown";
            var row = new ClassifiedFile(file, classification);
            if (!SafePath(file.Path) || file.Type != "blob" || file.Mode is not ("100644" or "100755") || Sensitive(file))
                problems.Add(new(file.Path, "不安全路徑、秘密檔名或未支援的 Git 模式"));
            else if (matches.Length != 1)
                problems.Add(new(file.Path, matches.Length == 0 ? "未分類" : "規則重疊"));
            else if (classification == "legacy" && reviewedExclusions.GetValueOrDefault(file.Path) != file.Oid)
                problems.Add(new(file.Path, "舊檔排除尚未審查此 blob"));
            else if (classification == "forbidden" ||
                ((Common.Contains(classification) || classification == "tests") &&
                 (file.Bytes > Rules.MaxBlobBytes || RestrictedPath(file.Path))))
                problems.Add(new(file.Path, "禁止檔案或超過發行與測試來源的大小限制"));
            else if (Common.Contains(classification) || classification == "tests" && target == "sit")
            {
                if (file.Path == "release-info.json" || file.Path.StartsWith("reports/sit/", StringComparison.Ordinal))
                    problems.Add(new(file.Path, "來源不得提供目標專屬證明或報告"));
                include.Add(row);
                continue;
            }
            exclude.Add(row);
        }
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in include)
        {
            string current = "";
            foreach (string part in file.File.Path.Split('/'))
            {
                current += (current.Length == 0 ? "" : "/") + part;
                if (!paths.TryAdd(current, current) && paths[current] != current)
                    problems.Add(new(current, "Windows 大小寫路徑衝突"));
            }
        }
        var common = include.Where(row => Common.Contains(row.Category)).Select(row => row.File).ToArray();
        if (Rules.Status != "reviewed" || common.Length == 0)
            problems.Add(new(null, "策略未核定或共同發行樹為空"));
        string commonHash = CommonDigest(common);
        string candidate = Identity.Digest(new { source, policy = Hash, commonHash });
        string operation = Identity.Digest(new { candidate, target, expected, profile });
        return new(source, target, expected, Hash, profile, commonHash, candidate, operation,
            include.ToArray(), exclude.ToArray(), problems.ToArray());
    }
}
