using Cultivation.AI;
using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class MarketOrderDecisions
{
    internal static ActionIntent? LocalMaterialOrder(WorldState w, CharacterState actor, DecisionSource source)
    {
        if (w.HexMap?.Regional?.Frontier is null || w.Time?.MarketOrders is not { } market ||
            w.LifeSystem is not { } life || actor.Health <= 0 || actor.Hostile) return null;
        if (actor.TestProfession is not (TestProfession.Pharmacist or TestProfession.Physician or TestProfession.Smith) &&
            market.Orders.Count==0) return null;
        var venue=market.Settings.Rules.Venues.FirstOrDefault(v=>MarketOrders.IsAtVenue(w,actor,v));
        if (venue is null) return null;
        LifeSkillKind? skill=actor.TestProfession switch
        {
            TestProfession.Pharmacist=>LifeSkillKind.Pharmacy,
            TestProfession.Smith=>LifeSkillKind.Smithing,
            _=>null
        };
        var materials=life.Recipes.Where(recipe=>recipe.Skill==skill).SelectMany(recipe=>recipe.Inputs)
            .GroupBy(pair=>pair.Key,StringComparer.Ordinal).ToDictionary(group=>group.Key,group=>group.Max(pair=>pair.Value));
        if (actor.TestProfession==TestProfession.Physician) materials["herb"]=life.Options.SevereHerbs;
        long cash=Inventory.Balance(w,actor.Id,"spirit-stone");
        foreach (var (item,needed) in materials.OrderBy(pair=>pair.Key,StringComparer.Ordinal))
        {
            long shortage=needed-Inventory.Balance(w,actor.Id,item);
            if (shortage<=0 || !market.Settings.BasePrices.ContainsKey(item)) continue;
            long price=checked((long)decimal.Ceiling(MarketOrders.Reference(w,venue.Id,item)));
            if (price<=0 || cash<price) continue;
            var order=Offer(ActionKind.PlaceMarketBuy,item,Math.Min(shortage,cash/price),price,"為本業預備一批材料");
            if (order is not null) return order;
        }
        if (cash>=actor.DesiredStones) return null;
        foreach (var bid in market.Orders.Values.Where(o=>o.VenueId==venue.Id && o.Side==MarketOrderSide.Buy &&
                     o.Phase==MarketOrderPhase.Open && o.ExpiresAt>MarketOrders.Now(w) && o.OwnerId!=actor.Id)
                     .OrderByDescending(o=>o.LimitPrice).ThenBy(o=>o.Sequence))
        {
            if (!life.Recipes.Any(recipe=>recipe.Inputs.ContainsKey(bid.ResourceId))) continue;
            long surplus=Inventory.Balance(w,actor.Id,bid.ResourceId)-materials.GetValueOrDefault(bid.ResourceId);
            if (surplus<=0) continue;
            var order=Offer(ActionKind.PlaceMarketSell,bid.ResourceId,Math.Min(surplus,bid.Remaining),bid.LimitPrice,"出售自用以外材料以滿足當地買單");
            if (order is not null) return order;
        }
        return null;

        ActionIntent? Offer(ActionKind kind,string item,long quantity,long price,string reason)
        {
            var side=kind==ActionKind.PlaceMarketBuy ? MarketOrderSide.Buy : MarketOrderSide.Sell;
            if (market.Orders.Values.Any(o=>o.OwnerId==actor.Id && o.VenueId==venue.Id && o.ResourceId==item &&
                    o.Side==side && o.Phase is MarketOrderPhase.Open or MarketOrderPhase.Submitting)) return null;
            var intent=new ActionIntent($"material-order:{actor.Id}:{w.NextSequence}",actor.Id,venue.Id,item,quantity,0,source,kind,reason,LimitPrice:price);
            return ActionValidator.Validate(w,intent) is null ? intent : null;
        }
    }
    internal static ScoredAction? Map(WorldState w,CharacterState actor,ScoredAction candidate)
    {
        var i=candidate.Intent;
        if(w.Time?.MarketOrders is not {} m||i.Kind is not (ActionKind.Buy or ActionKind.Sell))return candidate;
        var venue=m.Settings.Rules.Venues.FirstOrDefault(v=>MarketOrders.IsAtVenue(w,actor,v));
        if(venue is null||!m.Settings.BasePrices.ContainsKey(i.ResourceId))return null;
        if(m.Orders.Values.Any(o=>o.OwnerId==actor.Id&&o.VenueId==venue.Id&&o.ResourceId==i.ResourceId&&o.Side==(i.Kind==ActionKind.Buy?MarketOrderSide.Buy:MarketOrderSide.Sell)&&o.Phase is MarketOrderPhase.Open or MarketOrderPhase.Submitting))
            return null;
        var book=MarketOrders.Observe(w,actor.Id,venue.Id,i.ResourceId)!;
        long price=i.Kind==ActionKind.Buy?book.Asks.FirstOrDefault()?.Price??checked((long)decimal.Ceiling(book.ReferencePrice)):book.Bids.FirstOrDefault()?.Price??checked((long)decimal.Floor(book.ReferencePrice));
        return candidate with {Intent=i with {TargetId=venue.Id,Kind=i.Kind==ActionKind.Buy?ActionKind.PlaceMarketBuy:ActionKind.PlaceMarketSell,LimitPrice=price,DurationTicks=0,MissionId=null,Plan=null},Reason=candidate.Reason+"；依本地公開訂單簿掛限價單"};
    }
}
