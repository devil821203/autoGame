using GitStages;
using System.Text.Json;

try
{
    if (args.Length == 0 || args[0] is "--help" or "-h")
    {
        Console.WriteLine("GitStages audit | plan | check-dev | push-dev | initialize | promote | verify | record | resume");
        Console.WriteLine("共同參數 --repo <路徑> --git <執行檔> --policy <路徑>");
        Console.WriteLine("投影參數 --source <完整SHA> --target <分支> --expected <完整SHA或absent> --profile <驗收範圍>");
        Console.WriteLine("正式寫入使用 --apply <計畫operation>，證據用 --evidence、--signature、--machine-key、--owner-key、--artifacts。");
        return 0;
    }
    if (args.Length % 2 != 1) throw new ArgumentException("參數必須是 --名稱 值");
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    string[] names = ["--repo", "--git", "--policy", "--source", "--target", "--expected", "--profile", "--apply",
        "--commit", "--evidence", "--signature", "--machine-key", "--owner-key", "--artifacts", "--kind", "--version"];
    for (int i = 1; i < args.Length; i += 2)
        if (!names.Contains(args[i]) || !options.TryAdd(args[i], args[i + 1]))
            throw new ArgumentException($"未知或重複參數 {args[i]}");
    string Get(string name) => options.TryGetValue("--" + name, out var value) ? value : throw new ArgumentException($"缺少 --{name}");
    string? Opt(string name) => options.GetValueOrDefault("--" + name);
    string? Key(string name) => Opt(name) is { } path ? File.ReadAllText(path) : null;
    void Print(object value) => Console.WriteLine(JsonSerializer.Serialize(value, Identity.Json));
    var git = new GitRepository(Opt("repo") ?? ".", Opt("git") ?? "git");
    if (args[0] == "audit")
    {
        Print(new
        {
            Repo = await git.Text("rev-parse", "--show-toplevel"), Head = await git.Text("rev-parse", "HEAD"),
            Upstream = GitRepository.Decode(await git.Run(["rev-parse", "--abbrev-ref", "@{upstream}"], allowExit: 128)).Trim(),
            Status = await git.Text("status", "--porcelain=v1", "-b"),
            Worktrees = await git.Text("worktree", "list", "--porcelain"),
            Refs = await git.Text("for-each-ref", "--format=%(refname) %(objectname)", "refs/heads", "refs/remotes", "refs/tags"),
            Remote = await git.Text("ls-remote", "--refs", "--heads", "--tags", "origin")
        });
        return 0;
    }
    string target = Get("target");
    if (!PromotionPolicy.Targets.Contains(target) && target != "dev") throw new ArgumentException("無效的晉升目標");
    if (target == "dev" && args[0] is not ("plan" or "check-dev" or "push-dev" or "resume"))
        throw new ArgumentException("dev 僅使用階段推送流程");
    byte[] policyBytes;
    if (Opt("policy") is { } explicitPolicy) policyBytes = File.ReadAllBytes(explicitPolicy);
    else
    {
        byte[] pinned = Opt("source") is { } source
            ? await git.Run(["show", Identity.Commit(source) + ":" + PromotionPolicy.VersionedPath], allowExit: 128)
            : [];
        policyBytes = pinned.Length == 0 ? File.ReadAllBytes(Path.Combine(git.Root, PromotionPolicy.VersionedPath)) : pinned;
    }
    var policy = new PromotionPolicy(policyBytes);
    var engine = new PromotionEngine(git, policy);
    if (args[0] == "verify")
    {
        Print(await engine.Verify(target, Identity.Commit(Get("commit"))));
        return 0;
    }
    string? expected = Get("expected") is "absent" ? null : Identity.Commit(Get("expected"));
    var plan = await engine.Plan(Identity.Commit(Get("source")), target == "dev" ? "sit" : target, expected, Get("profile"));
    if (target == "dev") plan = plan with { Target = target, Operation = Identity.Digest(new { target, plan.Operation }) };
    if (args[0] == "check-dev" && target == "dev")
    {
        await engine.CheckDev(plan);
        Print(new { plan.Source, plan.Expected, plan.Operation, Result = "passed" });
        return 0;
    }
    if (args[0] is not ("plan" or "push-dev" or "initialize" or "promote" or "record" or "resume") ||
        args[0] == "push-dev" && target != "dev")
        throw new ArgumentException("未知的操作");
    string? apply = Opt("apply");
    if (args[0] == "plan" || apply is null)
    {
        Print(plan);
        return plan.Problems.Length == 0 ? 0 : 2;
    }
    if (apply != plan.Operation) throw new InvalidOperationException("Apply 必須符合已核對的操作識別碼");
    using var operationLock = await engine.Lock();
    if (target == "dev")
        Print(await engine.PushDev(plan, File.ReadAllBytes(Get("evidence")), Get("artifacts")));
    else if (args[0] == "record" || args[0] == "resume" && Opt("kind") is not null)
    {
        if (target != "sit") throw new InvalidOperationException("驗收報告與人工核准只能記入 SIT 台帳");
        var state = await engine.State("sit");
        if (state.Remote is null || expected is null || !await git.Ancestor(expected, state.Remote))
            throw new InvalidOperationException("SIT 台帳已改變，需重新計畫");
        // For record retry, the report must bind the current tested candidate; unrelated SIT
        // commits are rejected by the engine when it checks the manifest and actual tested SHA.
        string kind = Get("kind");
        string key = Key(kind is "sit-result" or "preprod-result" ? "machine-key" : "owner-key")
            ?? throw new InvalidOperationException("缺少相應的可信授權來源");
        Print(await engine.Record(plan, File.ReadAllBytes(Get("evidence")), File.ReadAllBytes(Get("signature")),
            key, kind, Key("machine-key"), Opt("artifacts")));
    }
    else Print(await engine.Promote(plan, Key("machine-key"), Key("owner-key"), Opt("artifacts"),
        Opt("version"), args[0] == "initialize"));
    return 0;
}
catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}
