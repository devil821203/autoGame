using System.Numerics;
using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class SettlementShopTaxes
{
    internal const string PaymentReason = "SettlementShopTax";
    private const int BasisPoints = 10_000;

    public static (long Subtotal, long Tax)? PurchaseQuote(WorldState world, ActionIntent intent)
    {
        if (intent.Kind != ActionKind.SettlementBuy || world.SettlementRules is not { ShopTax: { } rules } settings ||
            world.Settlements.SingleOrDefault(item => item.Id == intent.TargetId) is not { } settlement ||
            world.Characters.SingleOrDefault(actor => actor.Id == intent.ActorId) is not { } actor ||
            settings.Prices.SingleOrDefault(item => item.Item == intent.ResourceId) is not { } price ||
            price.Sell <= 0 || intent.Quantity <= 0 || intent.Quantity > long.MaxValue / price.Sell)
            return null;
        long subtotal = intent.Quantity * price.Sell;
        var shares = SettlementInfluenceShare.Read(settlement);
        var share = actor.OrganizationId is { } owner ? shares.FirstOrDefault(item => item.OrganizationId == owner) : default;
        return (subtotal, Calculate(rules, subtotal, share.Points, share.Total));
    }

    internal static SettlementShopTaxReceipt? Record(WorldState world, SettlementState settlement, CharacterState buyer,
        string shopOwner, string actionId, long subtotal)
    {
        if (world.SettlementRules?.ShopTax is not { } rules) return null;
        var share = buyer.OrganizationId is { } owner
            ? SettlementInfluenceShare.Read(settlement).FirstOrDefault(item => item.OrganizationId == owner) : default;
        long tax = Calculate(rules, subtotal, share.Points, share.Total);
        var receipt = new SettlementShopTaxReceipt(actionId, buyer.Id, shopOwner, world.Clock.Tick,
            subtotal, tax, share.Points, share.Total);
        (settlement.ShopTaxReceipts ??= []).Add(receipt);
        return receipt;
    }

    private static long Calculate(SettlementShopTaxRules rules, long subtotal, long influence, Int128 total)
    {
        if (influence == 0 || total == 0) return (long)((Int128)subtotal * rules.RateBasisPoints / BasisPoints);
        var denominator = (BigInteger)total * BasisPoints;
        var afterRelief = denominator - (BigInteger)influence * rules.MaximumInfluenceReliefBasisPoints;
        return checked((long)((BigInteger)subtotal * rules.RateBasisPoints * afterRelief / (denominator * BasisPoints)));
    }

    internal static IReadOnlySet<string> Validate(WorldState world, Func<ILookup<string, LedgerEntry>> loadLedgerByAction,
        IReadOnlySet<string> processed)
    {
        var rules = world.SettlementRules?.ShopTax;
        if (rules is not null && (rules.RateBasisPoints is < 1 or > BasisPoints ||
            rules.MaximumInfluenceReliefBasisPoints is < 0 or >= BasisPoints))
            throw new InvalidDataException($"{SettlementShopTaxRules.ConfigurationPath}: invalid tax or relief.");

        var recorded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var settlement in world.Settlements.Where(item => item.ShopTaxReceipts?.Count > 0))
        {
            var ledger = loadLedgerByAction();
            foreach (var receipt in settlement.ShopTaxReceipts!)
            {
                if (rules is null || receipt is null || !recorded.Add(receipt.ActionId) || !processed.Contains(receipt.ActionId) ||
                    receipt.Tick < 0 || receipt.Tick > world.Clock.Tick || receipt.Influence < 0 || receipt.TotalInfluence < receipt.Influence ||
                    receipt.Subtotal <= 0 || receipt.Tax != Calculate(rules, receipt.Subtotal, receipt.Influence, receipt.TotalInfluence) ||
                    !world.Characters.Any(actor => actor.Id == receipt.BuyerId) || !world.Organizations.Any(owner => owner.Id == receipt.ShopOwnerId))
                    throw new InvalidDataException("Invalid settlement purchase tax receipt.");
                var entries = ledger[receipt.ActionId].ToArray();
                var goods = entries.FirstOrDefault(row => row.Reason == "SettlementShopGoods");
                var price = world.SettlementRules!.Prices.SingleOrDefault(item => item.Item == goods?.ResourceId);
                if (goods is null || price is null || goods.Tick != receipt.Tick || goods.From != receipt.ShopOwnerId ||
                    goods.To != receipt.BuyerId || (Int128)goods.Quantity * price.Sell != receipt.Subtotal ||
                    entries.Count(row => row.Reason == "SettlementShopGoods") != 1 ||
                    entries.Count(row => row.Reason == "SettlementShopPayment" && row.Tick == receipt.Tick && row.ResourceId == "spirit-stone" &&
                        row.From == receipt.BuyerId && row.To == receipt.ShopOwnerId && row.Quantity == receipt.Subtotal) != 1 ||
                    entries.Length != (receipt.Tax > 0 ? 3 : 2) ||
                    receipt.Tax > 0 && entries.Count(row => row.Reason == PaymentReason && row.Tick == receipt.Tick && row.ResourceId == "spirit-stone" &&
                        row.From == receipt.BuyerId && row.To == settlement.OrganizationId && row.Quantity == receipt.Tax) != 1)
                    throw new InvalidDataException("Settlement purchase tax does not match its actual payments.");
            }
        }

        return recorded;
    }
}
