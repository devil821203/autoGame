using System.Text.Json;
using System.Text.RegularExpressions;

namespace GitStages;

internal sealed record StageManifest(string Source, string PolicyHash, string CommonHash, string Candidate, string Profile,
    string Target, string Operation, string? Expected, string? PreviousStageCommit, string? Version, string? ArtifactHash);
internal sealed record BranchState(string Target, string? Local, string? Remote);
internal sealed record ApplyResult(string State, string Commit, string Target, string Operation);

internal sealed partial class PromotionEngine(GitRepository git, PromotionPolicy policy)
{
    const string ManifestPath = "release-info.json";
    const string ReportRoot = "reports/sit/";
    static string Head(string target) => "refs/heads/" + target;
    static string Pending(string operation) => "refs/git-stages/operations/" + Identity.Sha256(operation);
    [GeneratedRegex(@"^reports/sit/[0-9a-f]{64}/(?:sit-result|uat-approval|preprod-result|prod-approval)-[0-9a-f]{64}\.(?:json|sig)$")]
    private static partial Regex ReportPath();

    public async Task<BranchState> State(string target) =>
        new(target, await git.Local(Head(target)), await git.Remote(Head(target)));

    public async Task<Projection> Plan(string source, string target, string? expected, string profile)
    {
        if (expected is not null) Identity.Commit(expected);
        var projection = policy.Plan(source, target, expected, profile, await git.Tree(source));
        var previous = expected is null ? new Dictionary<string, TreeFile>(StringComparer.Ordinal) :
            (await git.Tree(expected)).Where(file => file.Path != ManifestPath &&
                (target != "sit" || !ReportPath().IsMatch(file.Path))).ToDictionary(file => file.Path, StringComparer.Ordinal);
        var changes = new List<ProjectedChange>();
        foreach (var entry in projection.Included)
            if (!previous.Remove(entry.File.Path, out var old)) changes.Add(new(entry.File.Path, "add"));
            else if (old != entry.File) changes.Add(new(entry.File.Path, "modify"));
        changes.AddRange(previous.Keys.Select(path => new ProjectedChange(path, "remove")));
        return projection with { Changes = changes.OrderBy(change => change.Path, Utf8PathComparer.Instance).ToArray() };
    }

    public async Task<ApplyResult> PushDev(Projection plan, byte[] raw, string artifacts)
    {
        var proof = StageEvidence.ReadDevResult(raw, plan, policy, artifacts);
        string origin = plan.Expected ?? throw new InvalidOperationException("dev 初始化須先核對原專案基準");
        if (proof.Result != "passed" || proof.Reference != $"range:{origin}..{plan.Source}")
            throw new InvalidOperationException("dev 階段必要測試未全數通過或證據範圍不符");
        await CheckDev(plan);
        bool pushed = await Push("dev", plan.Source, origin, Scratch());
        return new(pushed ? "applied" : "already-applied", plan.Source, "dev", plan.Operation);
    }

    public async Task CheckDev(Projection plan)
    {
        string origin = plan.Expected ?? throw new InvalidOperationException("dev 初始化須先核對原專案基準");
        if (plan.Problems.Length != 0 ||
            !await git.Ancestor(origin, plan.Source) || await git.Local(Head("dev")) != plan.Source ||
            Identity.Hash(await git.Run(["show", plan.Source + ":" + PromotionPolicy.VersionedPath])) != plan.PolicyHash)
            throw new InvalidOperationException("dev 分類、待推祖先範圍或來源版本不符");
        var remote = await git.Remote(Head("dev"));
        if (remote != origin && remote != plan.Source)
            throw new InvalidOperationException("origin/dev 已改變，需重新核對待推範圍");
        // Scan every newly introduced blob, including objects removed again before the final SHA.
        string[] revisions = (await git.Text("rev-list", plan.Source, "^" + origin))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var toScan = new List<ClassifiedFile>();
        foreach (string line in revisions)
        {
            string revision = Identity.Commit(line.Trim());
            var additions = GitRepository.Decode(await git.Run(["diff-tree", "--root", "-m", "-r", "--diff-filter=AM",
                "--no-commit-id", "--name-only", "-z", revision])).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
            foreach (var file in (await git.Tree(revision)).Where(file => additions.Contains(file.Path)))
            {
                if (!PromotionPolicy.SafePath(file.Path) || PromotionPolicy.Sensitive(file) || file.Type != "blob" ||
                    file.Mode is not ("100644" or "100755") || file.Bytes > policy.Rules.MaxBlobBytes ||
                    (PromotionPolicy.RestrictedPath(file.Path) && !file.Path.EndsWith(".log", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException($"dev 待推範圍含需隔離的內容：{file.Path}");
                toScan.Add(new(file, "dev"));
            }
        }
        await Scan(toScan);
    }

    private async Task AssertSource(Projection plan)
    {
        if (plan.Problems.Length != 0) throw new InvalidDataException("分類計畫仍有阻塞");
        var dev = await git.Remote(Head("dev"));
        if (dev is null || !await git.Ancestor(plan.Source, dev))
            throw new InvalidOperationException("固定來源尚未存在於 origin/dev");
        if (Identity.Hash(await git.Run(["show", plan.Source + ":" + PromotionPolicy.VersionedPath])) != plan.PolicyHash)
            throw new InvalidDataException("固定來源沒有同一份已核定分類政策");
    }

    public async Task<StageManifest> Manifest(string commit) => JsonSerializer.Deserialize<StageManifest>(
        await git.Run(["show", Identity.Commit(commit) + ":" + ManifestPath]), Identity.Json)
        ?? throw new InvalidDataException("目標提交缺少受控晉升證明");

    public async Task<StageManifest> Verify(string target, string commit)
    {
        var manifest = await Manifest(commit);
        if (manifest.Target != target) throw new InvalidDataException("目標提交缺少已辨識的管理來源");
        if (manifest.PolicyHash != policy.Hash)
        {
            var priorPolicy = new PromotionPolicy(await git.Run(["show",
                Identity.Commit(manifest.Source) + ":" + PromotionPolicy.VersionedPath]));
            if (priorPolicy.Hash != manifest.PolicyHash) throw new InvalidDataException("既有候選政策雜湊不符");
            return await new PromotionEngine(git, priorPolicy).Verify(target, commit);
        }
        var plan = await Plan(manifest.Source, target, manifest.Expected, manifest.Profile);
        if (plan.Candidate != manifest.Candidate || plan.Operation != manifest.Operation ||
            plan.CommonHash != manifest.CommonHash || plan.Problems.Length != 0)
            throw new InvalidDataException("目標證明無法對應固定來源");
        var files = (await git.Tree(commit)).ToDictionary(file => file.Path, StringComparer.Ordinal);
        if (!files.Remove(ManifestPath, out var metadata) || metadata.Mode != "100644")
            throw new InvalidDataException("目標版本證明模式無效");
        foreach (var row in plan.Included)
            if (!files.Remove(row.File.Path, out var actual) || actual != row.File)
                throw new InvalidDataException($"目標內容與固定來源不符：{row.File.Path}");
        if (files.Values.Any(file => target != "sit" || file.Mode != "100644" ||
            !ReportPath().IsMatch(file.Path) || file.Bytes > policy.Rules.MaxEvidenceBytes))
            throw new InvalidDataException("既有目標含未審查檔案，禁止覆蓋");
        return manifest;
    }

    public async Task<string> CandidateCommit(string sitHead, StageManifest manifest)
    {
        for (string? commit = sitHead; commit is not null;)
        {
            var info = await Manifest(commit);
            if (info.Operation != manifest.Operation) break;
            string? parent = (await git.Text("show", "-s", "--format=%P", commit)).Split(' ', StringSplitOptions.RemoveEmptyEntries).SingleOrDefault();
            if (parent == manifest.Expected || manifest.Expected is null && parent == manifest.Source) return commit;
            commit = parent;
        }
        throw new InvalidDataException("無法找到實際受測的 SIT 程式提交");
    }

    private async Task<TreeFile> Blob(string path, byte[] bytes)
    {
        if (bytes.LongLength > policy.Rules.MaxEvidenceBytes)
            throw new InvalidDataException("證據超過 Git 小型證據預算，請保存外部雜湊索引");
        string oid = GitRepository.Decode(await git.Run(["hash-object", "-w", "--stdin"], bytes)).Trim();
        return new(path, "100644", "blob", Identity.Commit(oid), bytes.LongLength);
    }

    private async Task<string> MakeCommit(IEnumerable<TreeFile> files, string parent, string subject, string body, string temp)
    {
        var environment = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = Path.Combine(temp, "index") };
        string entries = string.Concat(files.Select(file => $"{file.Mode} {file.Oid}\t{file.Path}\0"));
        await git.Run(["read-tree", "--empty"], environment: environment);
        await git.Run(["update-index", "-z", "--index-info"], GitRepository.Encode(entries), environment);
        string tree = GitRepository.Decode(await git.Run(["write-tree"], environment: environment)).Trim();
        return Identity.Commit(await git.Text("commit-tree", tree, "-p", parent, "-m", subject, "-m", body));
    }

    private async Task Scan(IEnumerable<ClassifiedFile> files)
    {
        var candidates = files.Select(row => row.File).Where(file => file.Bytes > 0)
            .DistinctBy(file => file.Oid).ToArray();
        // Separate bounded batches retain the exact blob bytes, including non-text assets.
        foreach (var chunk in candidates.Chunk(32))
        {
            byte[] output = await git.Run(["cat-file", "--batch"], GitRepository.Encode(string.Join('\n', chunk.Select(file => file.Oid)) + "\n"));
            int start = 0;
            foreach (var file in chunk)
            {
                int headerEnd = Array.IndexOf(output, (byte)'\n', start);
                if (headerEnd < 0 || GitRepository.Decode(output[start..headerEnd]) != $"{file.Oid} blob {file.Bytes}")
                    throw new InvalidDataException("Git blob 不符政策計畫");
                int end = checked(headerEnd + 1 + (int)file.Bytes);
                if (end >= output.Length || output[end] != '\n') throw new InvalidDataException("Git blob 長度不符");
                string text = System.Text.Encoding.Latin1.GetString(output, headerEnd + 1, (int)file.Bytes);
                if (text.StartsWith("version https://git-lfs.github.com/spec/v1\n", StringComparison.Ordinal) ||
                    PromotionPolicy.SecretContent().IsMatch(text))
                    throw new InvalidDataException($"檔案含未支援 LFS 或可能的秘密，保留本機：{file.Path}");
                start = end + 1;
            }
            if (start != output.Length) throw new InvalidDataException("Git blob 批次輸出不完整");
        }
    }

    private static string Header(string type, string state, string text) => $"[Git五階段-20261216][GIT02-GIT05][{type}][{state}] {text}";

    private async Task<string> Reusable(string reference, Func<Task<string>> create)
    {
        string? saved = await git.Local(reference);
        if (saved is not null) return saved;
        string commit = await create();
        await git.RefUpdate(reference, commit, null);
        return commit;
    }

    private async Task<bool> Push(string target, string commit, string? expected, string temp, string? version = null)
    {
        string reference = Head(target);
        string? local = await git.Local(reference);
        string? remote = await git.Remote(reference);
        if (local != commit) await git.RequireUnattached(reference);
        if (local != expected && local != commit && (local is not null || remote != expected))
            throw new InvalidOperationException("本地目標與計畫分歧");
        if (version is not null && !VersionName().IsMatch(version))
            throw new InvalidDataException("版本標籤格式錯誤");
        string? tag = version is null ? null : "refs/tags/" + version;
        if (tag is not null && (await git.Local(tag) is { } localTag && localTag != commit ||
            await git.Remote(tag) is { } remoteTag && remoteTag != commit))
            throw new InvalidOperationException("正式 Tag 已存在且指向其他提交");
        if (remote == commit && (tag is null || await git.Remote(tag) == commit))
        {
            if (local != commit) await git.RefUpdate(reference, commit, local);
            if (tag is not null && await git.Local(tag) is null) await git.RefUpdate(tag, commit, null);
            return false;
        }
        if (remote != expected && remote != commit) throw new InvalidOperationException("遠端預期 SHA 已改變");
        if (remote is not null && !await git.Ancestor(remote, commit))
            throw new InvalidOperationException("拒絕非快轉推送");
        var plan = new List<(string Ref, string Old)>();
        if (remote != commit) plan.Add((reference, remote ?? new string('0', commit.Length)));
        if (tag is not null && await git.Remote(tag) is null) plan.Add((tag, new string('0', commit.Length)));
        string hookDir = Path.Combine(temp, "hooks");
        Directory.CreateDirectory(hookDir);
        string originalHook = await git.Text("rev-parse", "--path-format=absolute", "--git-path", "hooks/pre-push");
        // The advertised old object participates in ordinary receive-pack CAS. Check it
        // even if the reference moved backwards between ls-remote and push.
        var cases = string.Join("\n", plan.Select(item =>
            $"{item.Ref}) [ \"$old\" = '{item.Old}' ] || exit 1 ;;"));
        string hook = "#!/bin/sh\nset -eu\ninput=\"$0.stdin\"\ncat > \"$input\"\ncount=0\n" +
            "while read -r local new remote old; do\n[ \"$new\" = '" + commit + "' ] || exit 1\ncase \"$remote\" in\n" +
            cases + "\n*) exit 1 ;;\nesac\ncount=$((count+1))\ndone < \"$input\"\n" +
            $"[ \"$count\" -eq {plan.Count} ] || exit 1\n" +
            "if [ -x \"$GIT_STAGES_ORIGINAL_HOOK\" ]; then \"$GIT_STAGES_ORIGINAL_HOOK\" \"$@\" < \"$input\"; fi\n";
        string hookPath = Path.Combine(hookDir, "pre-push");
        await File.WriteAllBytesAsync(hookPath, GitRepository.Encode(hook));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(hookPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var args = new List<string> { "-c", $"core.hooksPath={hookDir.Replace('\\', '/')}", "push", "--porcelain" };
        if (plan.Count > 1) args.Add("--atomic");
        args.Add("origin");
        args.AddRange(plan.Select(item => $"{commit}:{item.Ref}"));
        await git.Run(args.ToArray(), environment: new Dictionary<string, string> { ["GIT_STAGES_ORIGINAL_HOOK"] = originalHook.Replace('\\', '/') });
        if (await git.Remote(reference) != commit || tag is not null && await git.Remote(tag) != commit)
            throw new InvalidOperationException("推送後 ref 和實際候選不符");
        if (local != commit) await git.RefUpdate(reference, commit, local);
        if (tag is not null && await git.Local(tag) is null) await git.RefUpdate(tag, commit, null);
        return true;
    }

    [GeneratedRegex(@"^v[0-9]+\.[0-9]+\.[0-9]+(?:-[a-z0-9]+(?:[.-][a-z0-9]+)*)?$")]
    private static partial Regex VersionName();

    public async Task<FileStream> Lock()
    {
        string commonDir = await git.Text("rev-parse", "--path-format=absolute", "--git-common-dir");
        return new FileStream(Path.Combine(commonDir, "git-stages.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static string Scratch() => Directory.CreateTempSubdirectory("git-stages-").FullName;
    private async Task<(string Commit, StageManifest Manifest)> Prior(string target, Projection plan)
    {
        string commit = await git.Remote(Head(target)) ?? throw new InvalidOperationException($"遠端尚無 {target} 候選");
        var manifest = await Verify(target, commit);
        if (manifest.Candidate != plan.Candidate || manifest.Profile != plan.Profile)
            throw new InvalidOperationException($"遠端 {target} 目前是其他候選");
        return (commit, manifest);
    }

    private async Task<VerifiedEvidence> Latest(string reportHead, Projection plan, string kind, string tested,
        string key, string? artifacts)
    {
        string prefix = ReportRoot + plan.Candidate + "/" + kind + "-";
        var records = new List<VerifiedEvidence>();
        var files = (await git.Tree(reportHead)).ToDictionary(file => file.Path, StringComparer.Ordinal);
        foreach (var file in files.Values.Where(file =>
            file.Path.StartsWith(prefix, StringComparison.Ordinal) && file.Path.EndsWith(".json", StringComparison.Ordinal)))
        {
            var bytes = await git.Run(["cat-file", "blob", file.Oid]);
            var parsed = JsonSerializer.Deserialize<Evidence>(bytes, Identity.Json);
            if (parsed?.TestedCommit != tested || parsed.Profile != plan.Profile) continue;
            if (file.Path != prefix + Identity.Hash(bytes) + ".json") throw new InvalidDataException("報告雜湊與路徑不符");
            if (!files.TryGetValue(file.Path[..^5] + ".sig", out var proof) || proof.Bytes is < 1 or > 4096)
                throw new InvalidDataException("報告缺少有效簽章檔");
            var signature = await git.Run(["cat-file", "blob", proof.Oid]);
            records.Add(StageEvidence.Verify(bytes, signature, key, kind, plan, tested, policy, artifacts));
        }
        if (records.Count == 0) throw new InvalidOperationException($"缺少 {kind} 的可信證據");
        var ordered = records.OrderByDescending(item => item.Record.RecordedAt).ToArray();
        if (ordered.Length > 1 && ordered[0].Record.RecordedAt == ordered[1].Record.RecordedAt)
            throw new InvalidDataException("同一時間有衝突證據");
        return ordered[0];
    }

    public async Task<ApplyResult> Promote(Projection plan, string? machineKey, string? ownerKey, string? artifacts,
        string? version, bool initialize = false)
    {
        await AssertSource(plan);
        if (initialize && plan.Expected is not null) throw new InvalidOperationException("初始化僅可建立缺少的分支");
        if (plan.Expected is not null) await Verify(plan.Target, plan.Expected);
        string? predecessor = null;
        string? artifactHash = null;
        if (plan.Target != "sit")
        {
            if (plan.Target is "preprod" or "prod" && !policy.Profile(plan.Profile).FullRelease)
                throw new InvalidOperationException("階段 UAT 驗收無法用於正式發行");
            var (sit, sitManifest) = await Prior("sit", plan);
            var tested = await CandidateCommit(sit, sitManifest);
            var sitResult = await Latest(sit, plan, "sit-result", tested,
                machineKey ?? throw new InvalidOperationException("缺少機器證據公鑰"), artifacts);
            if (sitResult.Record.Result != "passed") throw new InvalidOperationException("SIT 必要測試尚未通過");
            predecessor = sit;
            if (plan.Target is "preprod" or "prod")
            {
                var (uat, _) = await Prior("uat", plan);
                var approval = await Latest(sit, plan, "uat-approval", uat,
                    ownerKey ?? throw new InvalidOperationException("缺少使用者授權公鑰"), artifacts);
                if (approval.Record.Result != "accepted") throw new InvalidOperationException("指定 UAT 候選尚未核准");
                predecessor = uat;
                if (plan.Target == "prod")
                {
                    var (preprod, _) = await Prior("preprod", plan);
                    predecessor = preprod;
                    var preprodResult = await Latest(sit, plan, "preprod-result", preprod, machineKey!, artifacts);
                    if (preprodResult.Record.Result != "passed") throw new InvalidOperationException("Preprod 最終封裝驗證尚未通過");
                    var release = await Latest(sit, plan, "prod-approval", preprod, ownerKey, artifacts);
                    artifactHash = preprodResult.Record.Package!.Sha256;
                    if (release.Record.Result != "accepted" || version is null || !VersionName().IsMatch(version) ||
                        release.Record.Version != version || release.Record.Package != preprodResult.Record.Package)
                        throw new InvalidOperationException("指定版本與封包尚未獲得正式發布核准");
                }
            }
        }
        if (plan.Target != "prod" && version is not null) throw new InvalidDataException("版本 Tag 僅用於正式發布");
        string temp = Scratch();
        string? actual = await git.Remote(Head(plan.Target));
        if (actual is not null && actual != plan.Expected)
        {
            var applied = await Verify(plan.Target, actual);
            if (applied.Operation != plan.Operation || applied.Version != version || applied.ArtifactHash != artifactHash)
                throw new InvalidOperationException("遠端已前進至其他操作，保留其提交");
            if (plan.Target == "sit" && await CandidateCommit(actual, applied) is { } tested && tested != actual)
                return new("already-applied", tested, plan.Target, plan.Operation);
            await Push(plan.Target, actual, plan.Expected, temp, version);
            return new("already-applied", actual, plan.Target, plan.Operation);
        }
        string record = Pending(version is null ? plan.Operation : Identity.Digest(new { plan.Operation, version, artifactHash }));
        string commit = await Reusable(record, async () =>
        {
            await Scan(plan.Included);
            var files = plan.Included.Select(row => row.File).ToList();
            if (plan.Target == "sit" && plan.Expected is not null)
                files.AddRange((await git.Tree(plan.Expected)).Where(file => ReportPath().IsMatch(file.Path)));
            var manifest = new StageManifest(plan.Source, plan.PolicyHash, plan.CommonHash, plan.Candidate, plan.Profile,
                plan.Target, plan.Operation, plan.Expected, predecessor, version, artifactHash);
            files.Add(await Blob(ManifestPath, Identity.Bytes(manifest)));
            return await MakeCommit(files, plan.Expected ?? plan.Source,
                Header("PROMOTE", "測試中", $"投影 {plan.Target} 候選"),
                $"來源 {plan.Source}\n政策 {plan.PolicyHash}\n候選 {plan.Candidate}\n原目標 {plan.Expected}\n操作 {plan.Operation}", temp);
        });
        var persisted = await Verify(plan.Target, commit);
        if (persisted.Operation != plan.Operation || persisted.Version != version || persisted.ArtifactHash != artifactHash)
            throw new InvalidOperationException("保存的操作屬於其他候選或發行封包");
        bool pushed = await Push(plan.Target, commit, plan.Expected, temp, version);
        return new(pushed ? "applied" : "already-applied", commit, plan.Target, plan.Operation);
    }

    public async Task<object> Record(Projection plan, byte[] bytes, byte[] signature, string publicKey, string kind,
        string? machineKey, string? artifacts)
    {
        await AssertSource(plan);
        var (latestSit, manifest) = await Prior("sit", plan);
        string tested = kind switch
        {
            "sit-result" => await CandidateCommit(latestSit, manifest),
            "uat-approval" => (await Prior("uat", plan)).Commit,
            "preprod-result" or "prod-approval" => (await Prior("preprod", plan)).Commit,
            _ => throw new InvalidDataException("未定義的證據種類")
        };
        var evidence = StageEvidence.Verify(bytes, signature, publicKey, kind, plan, tested, policy, artifacts);
        var paths = (await git.Tree(latestSit)).ToList();
        string stem = ReportRoot + plan.Candidate + "/" + kind + "-" + Identity.Hash(bytes);
        string stored = latestSit;
        if (!paths.Any(file => file.Path == stem + ".json"))
        {
            string temp = Scratch();
            var report = await Blob(stem + ".json", bytes);
            var sig = await Blob(stem + ".sig", signature);
            paths.Add(report);
            paths.Add(sig);
            if (paths.Where(file => file.Path.StartsWith(ReportRoot + plan.Candidate + "/", StringComparison.Ordinal))
                .Sum(file => file.Bytes) > 52_428_800)
                throw new InvalidDataException("候選證據超過 Git 預算");
            string op = Identity.Digest(new { plan.Candidate, latestSit, stem });
            stored = await Reusable(Pending(op), () => MakeCommit(paths, latestSit,
                Header("TEST", evidence.Record.Result == "passed" ? "專項通過" : "測試中", $"保存 {kind} 證據"),
                $"受測 {tested}\n候選 {plan.Candidate}\n操作 {op}", temp));
            await Verify("sit", stored);
            await Push("sit", stored, latestSit, temp);
        }
        ApplyResult? uat = null;
        if (kind == "sit-result" && evidence.Record.Result == "passed" &&
            (await Latest(stored, plan, kind, tested, publicKey, artifacts)).Record.Result == "passed")
        {
            string? oldUat = await git.Remote(Head("uat"));
            var previous = oldUat is null ? null : await Verify("uat", oldUat);
            if (previous is null || previous.Candidate != plan.Candidate || previous.Profile != plan.Profile)
                uat = await Promote(await Plan(plan.Source, "uat", oldUat, plan.Profile), machineKey ?? publicKey, null, artifacts, null);
        }
        return new { StoredAt = stored, Tested = tested, evidence.Record.Result, Uat = uat };
    }
}
