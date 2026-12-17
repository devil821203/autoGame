using Cultivation.Domain;
using Cultivation.AI;

namespace Cultivation.Simulation;

internal static class SectDuties
{
    internal static void Advance(WorldState w) => Advance(w, true, true, null);
    internal static void Advance(WorldState w, bool review = true, bool publish = true, string? actorId = null)
    {
        if (w.SectDuty is not { } r) return;
        var org = w.Organizations.Single(o => o.Id == r.OrganizationId);
        var members = w.Characters.Where(c => c.OrganizationId == org.Id && c.Id != org.LeaderId && c.Position is OrganizationPosition.Member or OrganizationPosition.Elder).OrderBy(c => c.Id, StringComparer.Ordinal).ToArray();
        var ids = members.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        w.MemberDuties.RemoveAll(d => d.OrganizationId == org.Id && !ids.Contains(d.ActorId));
        foreach (var member in members)
        {
            var duty = w.MemberDuties.SingleOrDefault(d => d.ActorId == member.Id && d.OrganizationId == org.Id);
            if (duty is null) { w.MemberDuties.Add(new(org.Id, member.Id, w.Clock.Tick, w.Clock.Tick, 0, w.NextSequence - 1)); continue; }
            if (!review || actorId is not null && actorId != member.Id || w.Clock.Tick - duty.LastReviewTick < r.ReviewIntervalTicks) continue;
            bool fulfilled = w.Deliveries.Any(d => d.ActorId == member.Id && d.Tick > duty.LastReviewTick && d.Tick <= w.Clock.Tick && d.Quantity > 0 && w.Missions.Any(m => m.Id == d.MissionId && m.OrganizationId == org.Id));
            fulfilled |= w.SectWorkReceipts.Any(d => d.ActorId == member.Id && d.OrganizationId == org.Id && d.Success && d.Quantity > 0 && d.Tick > duty.LastReviewTick && d.Tick <= w.Clock.Tick);
            fulfilled |= w.HuntReceipts.Any(d => d.ActorId == member.Id && d.Contribution > 0 && d.Tick > duty.LastReviewTick && d.Tick <= w.Clock.Tick && w.Hunts.Any(h => h.Id == d.MissionId && h.OrganizationId == org.Id));
            // Seconds-based worlds can complete and review work within the same projected tick.
            if (WorldPeriodEvents.Enabled(w))
            {
                var successes = w.Ledger.Where(e => e.Sequence > duty.LastReviewSequence && e.To == member.Id &&
                    e.Reason is "MissionPayment" or "ContributionWorkReward" or "ContributionHuntReward")
                    .Select(e => e.ActionId).ToHashSet(StringComparer.Ordinal);
                fulfilled = w.Deliveries.Any(d => d.ActorId == member.Id && successes.Contains(d.ActionId) &&
                    w.Missions.Any(m => m.Id == d.MissionId && m.OrganizationId == org.Id)) ||
                    w.SectWorkReceipts.Any(d => d.ActorId == member.Id && d.OrganizationId == org.Id && d.Success && d.Quantity > 0 && successes.Contains(d.Id)) ||
                    w.HuntReceipts.Any(d => d.ActorId == member.Id && successes.Contains(d.Id) &&
                    w.Hunts.Any(h => h.Id == d.MissionId && h.OrganizationId == org.Id));
            }
            int misses = fulfilled ? 0 : duty.Misses + 1;
            w.MemberDuties.Remove(duty);
            if (misses >= r.MissLimit)
            {
                int index = w.Characters.FindIndex(c => c.Id == member.Id);
                w.Characters[index] = member with { OrganizationId = null, Position = OrganizationPosition.None, MemberExperience = null };
                SectFacilityActions.ClearMembership(w, member.Id, "duty-expel:" + w.Clock.Tick);
                w.Plans.RemoveAll(p => p.ActorId == member.Id);
                ActionExecutor.Emit(w, member.Id, "DutyExpelled", $"{org.Id}:{misses} consecutive missed reviews");
            }
            else w.MemberDuties.Add(duty with { LastReviewTick = w.Clock.Tick, Misses = misses, LastReviewSequence = w.NextSequence - 1 });
            ActionExecutor.Emit(w, member.Id, "DutyReviewed", $"{org.Id}:fulfilled={fulfilled},misses={misses}");
        }
        if (!publish || w.Clock.Tick % r.MissionIntervalTicks != 0 || org.LeaderId is null) return;
        decimal constructionBudget=RequestConstructionMaterials(w,org.Id);
        Publish(w.MedicineOnly ? "herb" : "pill", r.PillQuantity, r.PillReward); Publish("beast-hide", r.HideQuantity, r.HideReward);
        void Publish(string item, long quantity, long reward)
        {
            if (w.Missions.Any(m => m.OrganizationId == org.Id && m.ResourceId == item && m.Status == MissionStatus.Active)) return;
            string id = $"sect-auto:{org.Id}:{item}:{w.Clock.Tick}";
            long available = (long)Math.Max(0,Inventory.Balance(w,org.Id,"spirit-stone")-constructionBudget);
            quantity = Math.Min(quantity, available / reward);
            long lifetime = r.MissionLifetimeTicks > 0 ? r.MissionLifetimeTicks : r.MissionIntervalTicks;
            if (quantity == 0 || lifetime > long.MaxValue - w.Clock.Tick) { ActionExecutor.Emit(w, id, "AutoMissionSkipped", "Insufficient funds or time"); return; }
            var intent = new ActionIntent(id, org.LeaderId!, org.Id, item, quantity, 0, DecisionSource.Npc, ActionKind.PublishMission,
                Offer: new(id, quantity, reward, w.Clock.Tick + lifetime, quantity * reward));
            string? error = MissionActions.Validate(w, intent);
            if (error is null) { MissionActions.Execute(w, intent); ActionExecutor.Emit(w, id, "AutoMissionPublished", item); }
            else ActionExecutor.Emit(w, id, "AutoMissionSkipped", error);
        }
    }

    internal static decimal RequestConstructionMaterials(WorldState w,string organization)
    {
        var map=w.HexMap;
        if(map?.Regional?.Frontier is null || map.ConstructionOffers is not {Count:>0} offers ||
            w.SectDuty is not { } rules || rules.OrganizationId!=organization ||
            w.Organizations.Single(o=>o.Id==organization).LeaderId is not { } leader || w.SettlementRules is null) return 0;
        var sites=map.Sites.Where(s=>s.OrganizationId==organization).Select(s=>s.Id).ToHashSet();
        var definitions=offers.Where(o=>sites.Contains(o.SiteId))
            .Select(o=>map.BuildingDefinitions.Single(d=>d.Id==o.Offer.Blueprint.DefinitionId)).ToArray();
        decimal constructionBudget=definitions.Sum(d=>d.Cost+HexBuildingActions.QuotedWage(w,d));
        decimal available=Inventory.Balance(w,organization,"spirit-stone")-constructionBudget;
        long lifetime=rules.MissionLifetimeTicks>0 ? rules.MissionLifetimeTicks : rules.MissionIntervalTicks;
        if(available<=0 || lifetime>long.MaxValue-w.Clock.Tick) return constructionBudget;
        foreach(var group in definitions.Where(d=>d.Materials is not null).SelectMany(d=>d.Materials!)
            .GroupBy(p=>p.Key).OrderBy(g=>g.Key,StringComparer.Ordinal))
        {
            string item=group.Key;
            if(w.SettlementRules is not { } economy || economy.Prices.SingleOrDefault(p=>p.Item==item) is not { } quote ||
                economy.DailyWage>long.MaxValue-quote.Sell) continue;
            long price=quote.Sell+economy.DailyWage;
            decimal pending=w.Missions.Where(m=>m.OrganizationId==organization && m.ResourceId==item && m.Status==MissionStatus.Active)
                .Sum(m=>(decimal)m.Required-m.Delivered);
            decimal shortage=group.Sum(p=>(decimal)p.Value)-Inventory.Balance(w,organization,item)-pending;
            if(shortage<=0) continue;
            long quantity=(long)Math.Min(shortage,decimal.Floor(available/price));
            if(quantity<=0) continue;
            string id=$"construction-supply:{organization}:{item}:{w.NextSequence}";
            long budget=quantity*price;
            var intent=new ActionIntent(id,leader,organization,item,quantity,0,DecisionSource.Npc,ActionKind.PublishMission,
                Offer:new(id,quantity,price,w.Clock.Tick+lifetime,budget));
            if(MissionActions.Validate(w,intent,constructionSupply:true) is not null) continue;
            MissionActions.Execute(w,intent);
            available-=budget;
        }
        return constructionBudget;
    }

    internal static void ReleaseUnusedConstructionFunds(WorldState w,string organization)
    {
        var map=w.HexMap!;
        var pending=map.ConstructionOffers!.Where(o=>map.Sites.Any(s=>s.Id==o.SiteId && s.OrganizationId==organization))
            .Select(o=>map.BuildingDefinitions.Single(d=>d.Id==o.Offer.Blueprint.DefinitionId))
            .Where(d=>d.Materials is not null).SelectMany(d=>d.Materials!)
            .GroupBy(p=>p.Key).ToDictionary(g=>g.Key,g=>g.Sum(p=>(decimal)p.Value));
        var supply=w.Missions.Where(m=>m.OrganizationId==organization && m.Status==MissionStatus.Active &&
            m.Id.StartsWith("construction-supply:",StringComparison.Ordinal)).ToArray();
        foreach(var group in supply.GroupBy(m=>m.ResourceId))
        {
            decimal shortage=pending.GetValueOrDefault(group.Key)-Inventory.Balance(w,organization,group.Key);
            foreach(var mission in group.OrderByDescending(m=>m.Participants.Count>0))
            {
                long outstanding=mission.Required-mission.Delivered;
                if(outstanding<=shortage) shortage-=outstanding;
                else MissionActions.Close(w,mission,MissionStatus.Cancelled,"withdraw:"+mission.Id);
            }
        }
    }

    internal static IEnumerable<ScoredAction> ConstructionDeliveries(WorldState w,CharacterState actor,DecisionSource source)
    {
        if(w.HexMap?.Regional?.Frontier is null || w.HexMap.ConstructionOffers is not {Count:>0}) yield break;
        foreach(var mission in w.Missions.Where(m=>m.Status==MissionStatus.Active && m.Id.StartsWith("construction-supply:",StringComparison.Ordinal) &&
            ActorKnowledge.CanSeeMission(actor,m) && m.DeadlineTick>w.Clock.Tick+1))
        {
            long quantity=Math.Min(mission.Required-mission.Delivered,Inventory.Balance(w,actor.Id,mission.ResourceId));
            if(quantity<=0)
            {
                if(w.SettlementRules?.Prices.SingleOrDefault(p=>p.Item==mission.ResourceId) is not { } quote ||
                    quote.Sell>=mission.UnitPrice) continue;
                foreach(var settlement in w.Settlements.Where(s=>SceneSites.IsAt(w.HexMap,actor,w.HexMap.Sites.Single(t=>t.Id==s.SiteId).Anchor)))
                {
                    var buy=new ActionIntent($"ai:{actor.Id}:{w.Clock.Tick}",actor.Id,settlement.Id,mission.ResourceId,1,0,source,ActionKind.SettlementBuy);
                    if(SettlementOperations.Shop(w,settlement,buy) is not { } shop) continue;
                    string owner=SettlementOperations.Owner(w,settlement,shop);
                    long units=Math.Min(mission.Required-mission.Delivered,Math.Min(
                        SettlementDailyEconomy.Available(w,settlement,owner,mission.ResourceId),
                        SettlementDailyEconomy.Available(w,settlement,actor.Id,"spirit-stone")/quote.Sell));
                    if(units<=0) continue;
                    yield return new(buy with {Quantity=units},(double)units*(mission.UnitPrice-quote.Sell)*(actor.WealthWeight+actor.SocialWeight),
                        $"當地商店有施工用料，採購 {units} 份後可運至宗門交貨。");
                }
                continue;
            }
            bool accepted=mission.IsAcceptedBy(actor.Id);
            var action=accepted ? ActionKind.DeliverMission : ActionKind.AcceptMission;
            string reason=$"施工缺料，攜帶 {quantity} 份 {mission.ResourceId} 可交付，單價 {mission.UnitPrice}。";
            yield return new(new($"ai:{actor.Id}:{w.Clock.Tick}",actor.Id,mission.OrganizationId,mission.ResourceId,
                accepted ? quantity : 1,0,source,action,reason,MissionId:mission.Id),
                (double)quantity*mission.UnitPrice*(actor.WealthWeight+actor.SocialWeight),reason);
        }
    }

    internal static IEnumerable<ScoredAction> MemberDeliveries(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (source != DecisionSource.Player || actor.DemoRole is null ||
            actor.Position is not (OrganizationPosition.Member or OrganizationPosition.Elder) ||
            actor.OrganizationId is not { } organization)
            yield break;

        foreach (var mission in world.Missions.Where(mission => mission.OrganizationId == organization &&
                     mission.Status == MissionStatus.Active && ActorKnowledge.CanSeeMission(actor, mission))
                     .OrderBy(mission => mission.DeadlineTick).ThenBy(mission => mission.Id, StringComparer.Ordinal))
        {
            long held = Inventory.Balance(world, actor.Id, mission.ResourceId);
            long deliverable = Math.Min(mission.Required - mission.Delivered,
                held - InventoryGoal.MinimumHeld(actor, mission.ResourceId));
            if (deliverable <= 0) continue;
            bool accepted = mission.IsAcceptedBy(actor.Id);
            var action = accepted ? ActionKind.DeliverMission : ActionKind.AcceptMission;
            string reason = $"同宗任務要求的物品已備妥，可交付 {deliverable} 份。";
            yield return new(new ActionIntent($"member-delivery:{actor.Id}:{world.NextSequence}:{mission.Id}", actor.Id,
                organization, mission.ResourceId, accepted ? deliverable : 1, 0, source, action, reason, MissionId: mission.Id),
                deliverable * (double)mission.UnitPrice * (actor.WealthWeight + actor.SocialWeight), reason);
        }
    }
}
