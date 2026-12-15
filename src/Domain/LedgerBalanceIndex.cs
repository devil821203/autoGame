namespace Cultivation.Domain;

// A derived index used only on the engine's private transaction copy. Never serialized.
internal sealed class LedgerBalanceIndex(List<LedgerEntry> ledger)
{
    private readonly List<LedgerEntry> source = ledger;
    private readonly Dictionary<(string, string), long> balances = [];
    private int cursor;
    internal static bool Supports(string owner) => !owner.StartsWith('$') ||
        owner.StartsWith("$escrow:",StringComparison.Ordinal) || owner.StartsWith("$mission:",StringComparison.Ordinal) ||
        owner.StartsWith("$order:",StringComparison.Ordinal) || PrivateHomeStorage.IsAccount(owner);

    internal long Balance(List<LedgerEntry> rows, string owner, string item)
    {
        if (!ReferenceEquals(rows, source) || rows.Count < cursor) throw new InvalidOperationException("Transaction ledger must remain append-only");
        while (cursor < rows.Count)
        {
            var e = rows[cursor++];
            if (Supports(e.From))
                balances[(e.From, e.ResourceId)] = checked(balances.GetValueOrDefault((e.From, e.ResourceId)) - e.Quantity);
            balances[(e.To, e.ResourceId)] = checked(balances.GetValueOrDefault((e.To, e.ResourceId)) + e.Quantity);
        }
        return balances.GetValueOrDefault((owner, item));
    }
}
