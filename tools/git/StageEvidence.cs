using System.Security.Cryptography;
using System.Text.Json;

namespace GitStages;

internal sealed record Artifact(string Path, long Bytes, string Sha256);
internal sealed record TestOutcome(string Id, string Command, string Outcome, int? ExitCode, Artifact Evidence);
internal sealed record Evidence(string Kind, string Candidate, string TestedCommit, string Profile, string Result,
    DateTimeOffset RecordedAt, string Actor, string Environment, string Reference, TestOutcome[]? Tests,
    string? Version, Artifact? Package);
internal sealed record VerifiedEvidence(Evidence Record, byte[] Raw, byte[] Signature, string Fingerprint);

internal static class StageEvidence
{
    public static VerifiedEvidence Verify(byte[] raw, byte[] signature, string publicKey,
        string kind, Projection plan, string testedCommit, PromotionPolicy policy, string? artifactRoot)
    {
        bool machine = kind is "sit-result" or "preprod-result";
        if (!machine && kind is not ("uat-approval" or "prod-approval"))
            throw new InvalidDataException("不支援的下游證據種類");
        using var rsa = RSA.Create();
        rsa.ImportFromPem(publicKey);
        string fingerprint = Identity.Hash(rsa.ExportSubjectPublicKeyInfo());
        if (rsa.KeySize < 2048 || !(machine ? policy.Rules.MachineKeys : policy.Rules.OwnerKeys).Contains(fingerprint) ||
            !rsa.VerifyData(raw, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
            throw new InvalidDataException("證據無可信來源簽章");
        return new(Validate(raw, kind, plan, testedCommit, policy, artifactRoot), raw, signature, fingerprint);
    }

    internal static Evidence ReadDevResult(byte[] raw, Projection plan, PromotionPolicy policy, string artifactRoot) =>
        Validate(raw, "dev-result", plan, plan.Source, policy, artifactRoot);

    private static Evidence Validate(byte[] raw, string kind, Projection plan, string testedCommit,
        PromotionPolicy policy, string? artifactRoot)
    {
        var record = JsonSerializer.Deserialize<Evidence>(raw, Identity.Json) ?? throw new InvalidDataException("證據無資料");
        if (record.Kind != kind || record.Candidate != plan.Candidate || record.TestedCommit != testedCommit ||
            record.Profile != plan.Profile || record.RecordedAt == default ||
            record.RecordedAt > DateTimeOffset.UtcNow.AddMinutes(5) ||
            string.IsNullOrWhiteSpace(record.Actor) || string.IsNullOrWhiteSpace(record.Reference) ||
            string.IsNullOrWhiteSpace(record.Environment) || PromotionPolicy.SecretContent().IsMatch(GitRepository.Decode(raw)))
            throw new InvalidDataException("證據候選、版本、時間或範圍不符");
        if (kind is "dev-result" or "sit-result" or "preprod-result")
        {
            var profile = policy.Profile(plan.Profile);
            var required = kind switch
            {
                "dev-result" => profile.Dev,
                "preprod-result" => profile.Preprod,
                _ => profile.Sit
            };
            var tests = record.Tests ?? throw new InvalidDataException("未提供必要測試");
            if (!tests.Select(test => test.Id).Order().SequenceEqual(required.Order()) ||
                tests.Any(test => string.IsNullOrWhiteSpace(test.Command) ||
                    test.Outcome is not ("passed" or "failed" or "blocked" or "unverified") ||
                    (test.Outcome == "passed") != (test.ExitCode == 0) ||
                    test.Outcome == "failed" && test.ExitCode is null))
                throw new InvalidDataException("證據缺少必要測試、命令或實際結束碼");
            string result = tests.All(test => test.Outcome == "passed") ? "passed" :
                tests.Any(test => test.Outcome == "failed") ? "failed" : "blocked";
            if (record.Result != result) throw new InvalidDataException("測試總結與個別結果不符");
            foreach (var evidence in tests.Select(test => test.Evidence)) CheckArtifact(evidence, artifactRoot);
            if (kind == "preprod-result" && result == "passed")
                CheckArtifact(record.Package ?? throw new InvalidDataException("缺少正式候選封包"), artifactRoot);
        }
        else if (record.Result is not ("accepted" or "rejected" or "revoked") || record.Tests is not null)
            throw new InvalidDataException("人工驗收結論或範圍不符");
        return record;
    }

    public static void CheckArtifact(Artifact artifact, string? root)
    {
        if (root is null || !PromotionPolicy.EvidencePath(artifact.Path))
            throw new InvalidDataException("沒有受控的證據位置");
        string path = Path.GetFullPath(root);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("證據位置不得經過連結");
        foreach (string part in artifact.Path.Split('/'))
        {
            path = Path.Combine(path, part);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("證據位置不得經過連結");
        }
        using var stream = File.OpenRead(path);
        if (stream.Length != artifact.Bytes ||
            Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant() != Identity.Sha256(artifact.Sha256))
            throw new InvalidDataException("證據容量或雜湊不符");
    }
}
