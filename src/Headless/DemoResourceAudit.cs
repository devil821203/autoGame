using Cultivation.Domain;

namespace Cultivation.Headless;

public static class DemoResourceAudit
{
    public sealed record ResourceTotals(string Item, Dictionary<string,long> Sources,
        Dictionary<string,long> Consumed, long Available, long Reserved, long Circulating);

    public static IEnumerable<ResourceTotals> ResourceReport(WorldState world)
    {
        Inventory.BeginFrame(world);
        foreach (var group in world.Ledger.GroupBy(entry => entry.ResourceId))
        {
            // Receivers have real balances, including escrow accounts. Issuance accounts only occur as senders.
            var balances = group.Select(entry => entry.To).Distinct(StringComparer.Ordinal)
                .ToDictionary(owner => owner, owner => Inventory.Balance(world,owner,group.Key),StringComparer.Ordinal);
            var sources = group.Where(entry => !balances.ContainsKey(entry.From))
                .GroupBy(entry => entry.From).ToDictionary(g => g.Key,g => g.Sum(entry => entry.Quantity));
            if (sources.Keys.Any(id => !id.StartsWith('$') || id.StartsWith("$order:",StringComparison.Ordinal) ||
                id.StartsWith("$escrow:",StringComparison.Ordinal) || id.StartsWith("$mission:",StringComparison.Ordinal)))
                throw new InvalidDataException($"Unfunded transfer in {group.Key} ledger");
            var consumed = group.Where(entry => entry.To == "consumed")
                .GroupBy(entry => entry.Reason).ToDictionary(g => g.Key,g => g.Sum(entry => entry.Quantity));
            long available = balances.Where(p => p.Key != "consumed" && !p.Key.StartsWith('$')).Sum(p => p.Value);
            long reserved = balances.Where(p => p.Key.StartsWith('$')).Sum(p => p.Value);
            long circulating = checked(sources.Values.Sum() - consumed.Values.Sum());
            if (balances.Values.Any(value => value < 0) || circulating != checked(available + reserved))
                throw new InvalidDataException($"Resource conservation failed for {group.Key} at tick {world.Clock.Tick}");
            yield return new(group.Key,sources,consumed,available,reserved,circulating);
        }
    }
}
