using Cultivation.Domain;

namespace Cultivation.Headless;

// A diagnostic derived from the append-only soak ledger. It is rebuilt after a
// restart and never stored in the world or used to decide simulation outcomes.
internal sealed class DemoResourceRollup
{
    private sealed class Resource
    {
        internal Dictionary<string, long> Balances { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, long> Sources { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, long> Consumed { get; } = new(StringComparer.Ordinal);
    }

    private readonly Dictionary<string, Resource> resources = new(StringComparer.Ordinal);
    internal int Cursor { get; private set; }

    internal void Append(IReadOnlyList<LedgerEntry> batch)
    {
        // Classify receivers first. An account that becomes a receiver later
        // stops counting as issuance, including all its historical debits.
        foreach (var entry in batch)
        {
            if (!resources.TryGetValue(entry.ResourceId, out var flow))
                resources.Add(entry.ResourceId, flow = new());
            if (flow.Balances.ContainsKey(entry.To)) continue;
            flow.Sources.TryGetValue(entry.To, out long previouslySent);
            flow.Balances.Add(entry.To, checked(-previouslySent));
        }
        foreach (var entry in batch)
        {
            var flow = resources[entry.ResourceId];
            flow.Balances[entry.To] = checked(flow.Balances[entry.To] + entry.Quantity);
            if (flow.Balances.TryGetValue(entry.From, out long balance))
                flow.Balances[entry.From] = checked(balance - entry.Quantity);
            else
                Add(flow.Sources, entry.From, entry.Quantity);
            if (entry.To == "consumed") Add(flow.Consumed, entry.Reason, entry.Quantity);
        }
        Cursor = checked(Cursor + batch.Count);
    }

    internal IEnumerable<DemoResourceAudit.ResourceTotals> Report(long tick)
    {
        foreach (var (resource, flow) in resources)
        {
            // Preserve the first appearance order used by the full-ledger report.
            var issuance = flow.Sources.Where(entry => !flow.Balances.ContainsKey(entry.Key))
                .ToDictionary(StringComparer.Ordinal);
            yield return DemoResourceAudit.Summarize(resource, tick, issuance, flow.Consumed, flow.Balances);
        }
    }

    private static void Add(Dictionary<string, long> totals, string account, long quantity) =>
        totals[account] = checked(totals.GetValueOrDefault(account) + quantity);
}
