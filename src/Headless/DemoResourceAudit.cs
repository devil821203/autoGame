using Cultivation.Domain;
using Cultivation.Simulation;

namespace Cultivation.Headless;

public static class DemoResourceAudit
{
    public sealed record ResourceTotals(string Item, Dictionary<string,long> Sources,
        Dictionary<string,long> Consumed, long Available, long Reserved, long Circulating)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public long InPrivateStorage { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public long InPouches { get; init; }
    }

    public static IEnumerable<ResourceTotals> ResourceReport(WorldState world) => ResourceReport(world.Ledger, world.Clock.Tick);

    internal static IEnumerable<ResourceTotals> ResourceReport(DemoDailySample sample) =>
        ResourceReport(sample.Ledger, sample.Tick);

    private static IEnumerable<ResourceTotals> ResourceReport(IEnumerable<LedgerEntry> ledger, long tick)
    {
        var flows = new Dictionary<string, LedgerFlows>(StringComparer.Ordinal);
        foreach (var entry in ledger)
        {
            if (!flows.TryGetValue(entry.ResourceId, out var flow))
                flows.Add(entry.ResourceId, flow = new());
            flow.Balances.TryAdd(entry.To, 0);
        }
        foreach (var entry in ledger)
        {
            var flow = flows[entry.ResourceId];
            // Issuance accounts only send. Receivers include real escrow balances.
            if (flow.Balances.TryGetValue(entry.From, out long held))
                flow.Balances[entry.From] = checked(held - entry.Quantity);
            else
                Add(flow.Sources, entry.From, entry.Quantity);
            Add(flow.Balances, entry.To, entry.Quantity);
            if (entry.To == "consumed") Add(flow.Consumed, entry.Reason, entry.Quantity);
        }

        foreach (var (resource, flow) in flows)
            yield return Summarize(resource, tick, flow.Sources, flow.Consumed, flow.Balances);
    }

    internal static ResourceTotals Summarize(string resource, long tick, Dictionary<string, long> sources,
        Dictionary<string, long> consumed, IEnumerable<KeyValuePair<string, long>> balances)
    {
        if (sources.Keys.Any(id => !id.StartsWith('$') || id.StartsWith("$order:", StringComparison.Ordinal) ||
            id.StartsWith("$escrow:", StringComparison.Ordinal) || id.StartsWith("$mission:", StringComparison.Ordinal) ||
            PrivateHomeStorage.IsAccount(id) || DemoStoragePouchRules.IsAccount(id)))
            throw new InvalidDataException($"Unfunded transfer in {resource} ledger");
        long available = 0, reserved = 0, stored = 0, inPouches = 0;
        foreach (var (owner, balance) in balances)
        {
            if (balance < 0) throw new InvalidDataException($"Resource conservation failed for {resource} at tick {tick}");
            if (PrivateHomeStorage.IsAccount(owner)) stored = checked(stored + balance);
            else if (DemoStoragePouchRules.IsAccount(owner)) inPouches = checked(inPouches + balance);
            else if (owner.StartsWith('$')) reserved = checked(reserved + balance);
            else if (owner != "consumed") available = checked(available + balance);
        }
        long circulating = checked(sources.Values.Sum() - consumed.Values.Sum());
        if (circulating != checked(available + reserved + stored + inPouches))
            throw new InvalidDataException($"Resource conservation failed for {resource} at tick {tick}");
        return new(resource, sources, consumed, available, reserved, circulating) { InPrivateStorage = stored, InPouches = inPouches };
    }

    private static void Add(Dictionary<string, long> totals, string account, long quantity) =>
        totals[account] = checked(totals.GetValueOrDefault(account) + quantity);

    private sealed class LedgerFlows
    {
        internal Dictionary<string, long> Balances { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, long> Sources { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, long> Consumed { get; } = new(StringComparer.Ordinal);
    }
}
