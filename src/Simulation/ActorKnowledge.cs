using Cultivation.AI;
using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class ActorKnowledge
{
    internal static bool CanSeeMission(CharacterState actor, MissionState mission) =>
        actor.RegionId == mission.RegionId && (!mission.MembersOnly || actor.OrganizationId == mission.OrganizationId);

    public static bool CanReadBoardEntry(WorldState world, CharacterState actor, MissionState mission) =>
        CanSeeMission(actor, mission) && (!world.DemoMapEnabled || actor.DemoLocationId == "sect" ||
            HexBuildingActions.HasService(world, actor, "sect"));

    public static bool CanInspectMissionBudget(WorldState world, CharacterState actor, MissionState mission) =>
        world.Organizations.Any(org => org.Id == mission.OrganizationId && GovernanceActions.CanManageMissions(world, actor, org));

    // The regional gathering site advertises availability for travel planning.
    internal static long Gatherable(WorldState world, CharacterState actor)
    {
        if (world.ExplorationIntelligence is not null)
            return RegionalHerbKnowledge(world, actor) is { Amount: > 0 } fact && !ExplorationIntelligence.IsStale(world, fact) ? 1 : 0;
        string? owner = world.HexMap?.Regional is { } regional
            ? regional.Regions.SingleOrDefault(r => r.Id == actor.RegionId)?.ResourceOwner
            : actor.RegionId == "valley" ? "grove" : null;
        if (owner is null) return 0;
        return Inventory.Balance(world, owner, "herb") > 0 ? 1 : 0;
    }

    internal static DecisionKnowledge[] Describe(WorldState world, LocalObservation observation)
    {
        long now = world.Time!.DiscreteEvents!.WorldTime;
        long step = DiscreteTime.SecondsPerStep(world);
        long expiry = MemoryExpiry(world, now);
        long Until(long deadlineTick) => deadlineTick > expiry / step ? expiry : deadlineTick * step;
        var facts = new List<DecisionKnowledge>();
        void Add(DecisionKnowledgeKind kind, string id, string source, long until, string detail)
        {
            if (until > now) facts.Add(new(kind, id, source, now, until, 1) { Detail = detail });
        }
        foreach (var mission in observation.Missions ?? [])
            Add(DecisionKnowledgeKind.Mission, mission.Id, mission.Source, Until(mission.DeadlineTick),
                FormattableString.Invariant($"品項 {mission.ResourceId}｜剩餘 {mission.Remaining}｜單價 {mission.UnitPrice}｜已接取 {mission.Accepted}"));
        foreach (var notice in observation.Organizations ?? [])
            Add(DecisionKnowledgeKind.Admission, notice.Policy.OrganizationId, notice.Source, expiry,
                FormattableString.Invariant($"開放申請 {notice.Policy.OpenApplications}｜成員 {notice.Members}/{notice.Policy.MaximumMembers}｜聲望門檻 {notice.Policy.MinimumReputation}"));
        foreach (var target in observation.Opponents ?? [])
            Add(DecisionKnowledgeKind.Sight, target.Id, target.Source, expiry,
                FormattableString.Invariant($"生命 {target.Health}｜攻擊 {target.Attack}｜防禦 {target.Defense}"));
        foreach (var offer in observation.SocialOffers ?? [])
            Add(DecisionKnowledgeKind.Invitation, offer.Id, offer.Source, Until(offer.ExpiresTick), $"{offer.Kind}｜發起者 {offer.FromId}");
        if (world.ExplorationIntelligence is null)
            Add(DecisionKnowledgeKind.Gathering, "grove", "resource-site:" + observation.Actor.RegionId, expiry,
                observation.Gatherable > 0 ? "有可採資源" : "目前無可採資源");
        else if (RegionalHerbKnowledge(world, observation.Actor) is { } herbs && !ExplorationIntelligence.IsStale(world, herbs))
            facts.Add(new(DecisionKnowledgeKind.Gathering, "grove", "intelligence:" + herbs.Id, herbs.ObservedAt,
                herbs.ObservedAt + world.ExplorationIntelligence.Policy.FreshnessSeconds, 1)
            { Detail = herbs.Amount > 0 ? "上次查見有藥材" : "上次調查未發現藥材" });
        return facts.ToArray();
    }

    private static IntelligenceObservation? RegionalHerbKnowledge(WorldState world, CharacterState actor) =>
        world.HexMap?.Regional?.Regions.FirstOrDefault(region => region.Id == actor.RegionId) is { } local
            ? ExplorationIntelligence.Known(world, actor.Id, local.Resource, IntelligenceField.Herbs) : null;

    private static long MemoryExpiry(WorldState world, long now) =>
        checked(now + checked(world.Rules.MemoryTicks * DiscreteTime.SecondsPerStep(world)));

    public static KnownMarketFact? ReadMarket(WorldState w,string actorId,string item)
    {
        var mode=w.Time?.EventDecisions??throw new InvalidOperationException("R3 not enabled");
        var actor=w.Characters.Single(a=>a.Id==actorId);long now=w.Time!.DiscreteEvents!.WorldTime;
        string marketId=w.HexMap?.Regional?.Regions.SingleOrDefault(r=>r.Id==actor.RegionId)?.MarketOwner??"market";
        var market=w.Organizations.SingleOrDefault(o=>o.Id==marketId);
        if(market is not null&&market.RegionId==actor.RegionId&&actor.DemoLocationId=="town"&&w.Items.Any(i=>i.Id==item))
        {
            MarketQuote quote;
            if(w.Time?.MarketOrders is {} orders)
            {
                var venue=orders.Settings.Rules.Venues.FirstOrDefault(v=>v.RegionId==actor.RegionId&&v.LocationId==actor.DemoLocationId);
                var book=venue is null || !MarketOrders.Tradable(w,item)
                    ? null : MarketOrders.Observe(w,actorId,venue.Id,item);
                if(book is null)return null;
                quote=new(venue!.Id,item,book.Asks.FirstOrDefault()?.Price??checked((long)decimal.Ceiling(book.ReferencePrice)),book.Bids.FirstOrDefault()?.Price??checked((long)decimal.Floor(book.ReferencePrice)),book.Asks.Sum(q=>q.Quantity),w.Clock.Tick,"orderbook:"+venue.Id);
                if (quote.BuyPrice <= 0 || quote.SellPrice <= 0) return null;
            }
            else quote=MarketPricing.Quote(w,item,marketId);
            var fact=new KnownMarketFact(actorId,actor.RegionId,actor.DemoLocationId,quote,now,
                MemoryExpiry(w,now),1,"observed:market:"+actor.RegionId);
            if(!mode.MarketKnowledge.TryGetValue(actorId,out var facts))mode.MarketKnowledge.Add(actorId,facts=new(StringComparer.Ordinal));
            facts[item]=fact;return fact;
        }
        if(mode.MarketKnowledge.TryGetValue(actorId,out var known)&&known.TryGetValue(item,out var cached)&&cached.RegionId==actor.RegionId&&cached.ExpiresAt>now)
            return cached;
        return null;
    }
}
