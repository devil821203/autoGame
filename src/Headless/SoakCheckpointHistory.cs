using System.Security.Cryptography;
using System.Text.Json;
using Cultivation.Persistence;

namespace Cultivation.Headless;

internal sealed class SoakCheckpointHistory
{
    internal const string DirectoryName = "d11-retained";

    private readonly record struct Receipt(int Version, long Day, string ManifestSha256, string CheckpointSha256);
    private readonly string directory;
    private readonly int olderCopies;
    private readonly string manifestHash;

    internal SoakCheckpointHistory(string run, int totalCopies)
    {
        directory = Directory.CreateDirectory(Path.Combine(run, DirectoryName)).FullName;
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The retained checkpoint directory must be local to the soak run.");
        olderCopies = totalCopies - 1;
        manifestHash = Hash(Path.Combine(run, DemoSoakLevel.ManifestName));
    }

    internal void KeepPrevious(string current, long previousDay, string replacement, bool replacementAlreadyVerified)
    {
        if (!replacementAlreadyVerified) SqliteWorldStore.VerifySegmentedPayload(replacement);
        if (previousDay <= 0 || !File.Exists(current)) return;
        string hash = Hash(current);
        if (ReadReceipts().Any(entry => entry.Receipt.Day == previousDay && entry.Receipt.CheckpointSha256 == hash &&
                Hash(entry.Checkpoint) == hash)) return;

        string prefix = Path.Combine(directory, $"day-{previousDay:D6}-{Guid.NewGuid():N}");
        string staged = prefix + ".tmp";
        bool ownStagingFile = false;
        try
        {
            using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownStagingFile = true;
                using var input = File.OpenRead(current);
                input.CopyTo(output);
                output.Flush(flushToDisk: true);
            }
            if (Hash(staged) != hash) throw new InvalidDataException("Retained checkpoint copy differs from its source.");
            SqliteWorldStore.VerifySegmentedPayload(staged);
            File.Move(staged, prefix + ".sqlite");
            var proof = new Receipt(1, previousDay, manifestHash, hash);
            DemoSoak.PublishDailyReport(prefix + ".proof.json", JsonSerializer.Serialize(proof));
        }
        finally
        {
            if (ownStagingFile) File.Delete(staged);
        }
    }

    internal void Trim(long currentDay)
    {
        var entries = ReadReceipts().Where(entry => entry.Receipt.Day < currentDay)
            .OrderByDescending(entry => entry.Receipt.Day).ThenBy(entry => entry.Checkpoint, StringComparer.Ordinal);
        int confirmed = 0;
        foreach (var entry in entries)
        {
            // Only a verified owned copy counts toward the floor or qualifies for removal.
            if (Hash(entry.Checkpoint) != entry.Receipt.CheckpointSha256) continue;
            if (++confirmed <= olderCopies) continue;
            File.Delete(entry.Checkpoint);
            File.Delete(entry.Proof);
        }
    }

    private IEnumerable<(string Proof, string Checkpoint, Receipt Receipt)> ReadReceipts()
    {
        const string suffix = ".proof.json";
        foreach (string proof in Directory.EnumerateFiles(directory, "*" + suffix))
        {
            if (IsLink(proof) || new FileInfo(proof).Length > 4096) continue;
            Receipt receipt;
            try { receipt = JsonSerializer.Deserialize<Receipt>(File.ReadAllText(proof)); }
            catch (JsonException) { continue; }
            if (receipt.Version != 1 || receipt.Day <= 0 || receipt.ManifestSha256 != manifestHash) continue;
            string name = Path.GetFileName(proof);
            string dayPrefix = $"day-{receipt.Day:D6}-";
            if (name.Length != dayPrefix.Length + 32 + suffix.Length || !name.StartsWith(dayPrefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(name.AsSpan(dayPrefix.Length, 32), "N", out _)) continue;
            string checkpoint = proof[..^suffix.Length] + ".sqlite";
            if (File.Exists(checkpoint) && !IsLink(checkpoint)) yield return (proof, checkpoint, receipt);
        }
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static string Hash(string path)
    {
        using var bytes = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
}
