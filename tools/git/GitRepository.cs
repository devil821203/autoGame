using System.Diagnostics;
using System.Text;

namespace GitStages;

internal sealed class GitRepository(string directory, string executable)
{
    public string Root { get; } = Path.GetFullPath(directory);

    public async Task<byte[]> Run(string[] args, byte[]? input = null,
        IReadOnlyDictionary<string, string>? environment = null, int? allowExit = null)
    {
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Root, UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        // Caller-supplied Git routing must never redirect writes into another worktree or index.
        foreach (var name in new[] { "GIT_DIR", "GIT_WORK_TREE", "GIT_COMMON_DIR", "GIT_INDEX_FILE",
            "GIT_OBJECT_DIRECTORY", "GIT_ALTERNATE_OBJECT_DIRECTORIES", "GIT_NAMESPACE", "GIT_QUARANTINE_PATH",
            "GIT_PREFIX", "GIT_REPLACE_REF_BASE", "GIT_GRAFT_FILE", "GIT_SHALLOW_FILE" })
            info.Environment.Remove(name);
        info.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        if (environment is not null)
            foreach (var pair in environment) info.Environment[pair.Key] = pair.Value;
        foreach (var argument in new[] { "--no-optional-locks", "-c", "core.quotePath=false" }.Concat(args))
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new IOException("無法啟動 Git");
        using var output = new MemoryStream();
        var readOutput = process.StandardOutput.BaseStream.CopyToAsync(output);
        var readError = process.StandardError.ReadToEndAsync();
        if (input is not null) await process.StandardInput.BaseStream.WriteAsync(input);
        process.StandardInput.Close();
        await Task.WhenAll(readOutput, readError, process.WaitForExitAsync());
        if (process.ExitCode != 0 && process.ExitCode != allowExit)
            throw new InvalidOperationException($"Git {args[0]} 失敗（{process.ExitCode}）。{(args.Contains("origin") ? "遠端錯誤詳情請由權限持有人於本機查核。" : readError.Result.Trim())}");
        return output.ToArray();
    }

    static readonly UTF8Encoding Utf8 = new(false, true);
    public static string Decode(byte[] bytes) => Utf8.GetString(bytes);
    public static byte[] Encode(string text) => Utf8.GetBytes(text);
    public async Task<string> Text(params string[] args) => Decode(await Run(args)).Trim();

    public async Task<string?> Local(string reference)
    {
        string value = Decode(await Run(["show-ref", "--verify", "--hash", reference], allowExit: 128)).Trim();
        return value.Length == 0 ? null : Identity.Commit(value);
    }

    public async Task<string?> Remote(string reference)
    {
        string value = await Text("ls-remote", "--refs", "origin", reference);
        if (value.Length == 0) return null;
        string[] fields = value.Split('\t');
        if (fields.Length != 2 || fields[1] != reference) throw new InvalidDataException("遠端回報了非預期的 ref");
        return Identity.Commit(fields[0]);
    }

    public async Task<TreeFile[]> Tree(string sha)
    {
        Identity.Commit(sha);
        if (await Text("cat-file", "-t", sha) != "commit") throw new InvalidDataException("來源必須是固定的提交");
        return Decode(await Run(["ls-tree", "-rlz", sha])).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(item =>
            {
                int tab = item.IndexOf('\t');
                string[] metadata = item[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return new TreeFile(item[(tab + 1)..], metadata[0], metadata[1], metadata[2],
                    long.TryParse(metadata[3], out var bytes) ? bytes : -1);
            }).OrderBy(item => item.Path, Utf8PathComparer.Instance).ToArray();
    }

    public async Task<bool> Ancestor(string older, string newer)
    {
        // rev-list returns the first common ancestor count without conflating failure with divergence.
        return await Text("rev-list", "--count", older, "^" + newer) == "0";
    }

    public async Task RequireUnattached(string reference)
    {
        string check = await Text("worktree", "list", "--porcelain");
        if (check.Split('\n').Any(line => line.TrimEnd('\r') == "branch " + reference))
            throw new InvalidOperationException("目標正在另一個工作樹檢出，保留其原有狀態");
    }

    public async Task RefUpdate(string reference, string sha, string? expected)
    {
        await RequireUnattached(reference);
        await Run(["update-ref", reference, sha, expected ?? new string('0', sha.Length)]);
    }
}

internal sealed record TreeFile(string Path, string Mode, string Type, string Oid, long Bytes);

internal sealed class Utf8PathComparer : IComparer<string>
{
    public static readonly Utf8PathComparer Instance = new();
    public int Compare(string? left, string? right) =>
        GitRepository.Encode(left ?? "").AsSpan().SequenceCompareTo(GitRepository.Encode(right ?? ""));
}
