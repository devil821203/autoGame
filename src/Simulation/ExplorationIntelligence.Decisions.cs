using Cultivation.Domain;
using System.Globalization;

namespace Cultivation.Simulation;

public static partial class ExplorationIntelligence
{
    internal static IEnumerable<ActionIntent> Candidates(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (world.ExplorationIntelligence is not { } state || world.HexMap is not { } map || actor.HexPosition is not { } here)
            yield break;
        long now = Now(world);
        if (state.Commissions.TryGetValue(actor.Id, out var assignment) && now - assignment.AcceptedAt < state.Policy.FreshnessSeconds &&
            world.Settlements.FirstOrDefault(item => item.Id == assignment.CenterId) is { } commissioningCenter &&
            map.Sites.FirstOrDefault(site => site.Id == commissioningCenter.SiteId) is { } commissioningSite)
        {
            IntelligenceObservation? OwnObservation(IntelligenceField field) =>
                Known(world, actor.Id, assignment.Target, field) is { } fact &&
                fact.Observer == actor.Id && fact.ObservedAt >= assignment.AcceptedAt ? fact : null;
            var food = OwnObservation(IntelligenceField.Food);
            bool surveyed = OwnObservation(IntelligenceField.Herbs) is not null || food is { Amount: > 0 } ||
                food is not null && OwnObservation(IntelligenceField.Wildlife) is not null;
            if (!surveyed && here == assignment.Target)
                yield return Intent(world, actor, source, ActionKind.SurveyIntelligence, here.ToString(),
                    (food is null ? IntelligenceField.Food : IntelligenceField.Wildlife).ToString(),
                    reason: "抵達委託地塊，實地調查補給或野生動物。");
            else if (surveyed && here == commissioningSite.Anchor)
            {
                foreach (var report in Reports(world, actor, commissioningCenter.Id).Where(report =>
                             report.Cell == assignment.Target && CommissionField(report.Field))
                             .OrderByDescending(report => OwnObservation(report.Field) is { } fact &&
                                 (fact.Amount > 0 || fact.SmallGame > 0)).ThenBy(report => report.Version))
                    yield return Intent(world, actor, source, ActionKind.ReportIntelligence, commissioningCenter.Id,
                        report.Version.ToString(CultureInfo.InvariantCulture), report.Reward, "提交委託所需的親自調查結果。");
            }
            else if (Travel(world, actor, source, surveyed ? commissioningSite.Anchor : assignment.Target,
                         surveyed ? "返回任務中心回報實地發現。" : "前往已承接的探索委託區域。") is { } trip)
                yield return trip;
            yield break;
        }

        if (LocalCenter(world, actor) is { } center && source == DecisionSource.Npc)
            foreach (var report in Reports(world, actor, center.Id).Take(1))
                yield return Intent(world, actor, source, ActionKind.ReportIntelligence, center.Id,
                    report.Version.ToString(CultureInfo.InvariantCulture), report.Reward, "將探索途中實際取得的見聞回報任務中心。");
    }

    internal static IEnumerable<ActionIntent> FoodCandidates(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (actor.HexPosition is not { } here) yield break;
        var current = Known(world, actor.Id, here, IntelligenceField.Food);
        var wildlife = Known(world, actor.Id, here, IntelligenceField.Wildlife);
        var geography = Known(world, actor.Id, here, IntelligenceField.Geography)?.Geography;
        if (current is { Amount: > 0 } && !IsStale(world, current))
            yield return Intent(world, actor, source, ActionKind.GatherWildFood, here.ToString(), "food",
                reason: "依近期實地情報採集當地糧食。");
        if (wildlife is { SmallGame: > 0 } && !IsStale(world, wildlife))
            yield return Intent(world, actor, source, ActionKind.HuntSmallGame, here.ToString(), "food",
                reason: "依近期實地情報在當地狩獵。");
        if (geography is { SiteName: null, Mountain: false, Terrain: not (HexTerrain.Ocean or HexTerrain.Lake) } &&
            (current is null || IsStale(world, current)))
            yield return Intent(world, actor, source, ActionKind.SurveyIntelligence, here.ToString(), nameof(IntelligenceField.Food),
                reason: "實地查明目前能否取得糧食，不先猜測存量。");

        if (geography is { SiteName: null, Mountain: false, Terrain: not (HexTerrain.Ocean or HexTerrain.Lake) } &&
            (wildlife is null || IsStale(world, wildlife)))
            yield return Intent(world, actor, source, ActionKind.SurveyIntelligence, here.ToString(), nameof(IntelligenceField.Wildlife),
                reason: "在當前地塊查找小型獵物與活動跡象。");

        var food = Known(world, actor.Id, IntelligenceField.Food).Where(fact => fact.Amount > 0)
            .Concat(Known(world, actor.Id, IntelligenceField.Wildlife).Where(fact => fact.SmallGame > 0))
            .Where(fact => fact.Cell != here && !IsStale(world, fact))
            .OrderBy(fact => here.DistanceTo(fact.Cell)).ThenBy(fact => fact.Id).ToArray();
        foreach (var fact in food)
            if (Travel(world, actor, source, fact.Cell, "依本人掌握的近期糧食情報前往查找食材。") is { } trip)
                yield return trip;

        if (food.Length == 0 && (PurchaseCandidate(world, actor, source, IntelligenceField.Wildlife,
                "缺少糧食線索，向本鎮任務中心查詢狩獵情報。") ??
            PurchaseCandidate(world, actor, source, IntelligenceField.Food,
                "缺少糧食線索，向本鎮任務中心查詢付費情報。")) is { } purchase)
            yield return purchase;

        var destinations = Known(world, actor.Id, IntelligenceField.Geography).Where(fact => fact.Cell != here &&
            fact.Geography is { Mountain: false, Terrain: not (HexTerrain.Ocean or HexTerrain.Lake) });
        foreach (var place in destinations.Where(place => place.Geography?.SiteKind is SiteKind.Town or SiteKind.City or SiteKind.Village)
                     .OrderBy(place => here.DistanceTo(place.Cell)).ThenBy(place => place.Id))
            if (!HexTravelKnowledge.HasArrived(world, actor.Id, place.Cell) &&
                Travel(world, actor, source, place.Cell, "本地供給不足，前往已知聚落詢問補給。") is { } trip) yield return trip;

        foreach (var frontier in destinations.Where(place => place.Geography?.SiteName is null && place.Cell.IsAdjacentTo(here) &&
                     Known(world, actor.Id, place.Cell, IntelligenceField.Food) is null).OrderBy(place => place.Id))
            if (Travel(world, actor, source, frontier.Cell, "欠缺資源情報，探索已觀察地形的相鄰地塊。") is { } trip)
                yield return trip;
    }

    internal static ActionIntent? PurchaseCandidate(WorldState world, CharacterState actor, DecisionSource source,
        IntelligenceField field, string reason)
    {
        if (source != DecisionSource.Npc || world.ExplorationIntelligence is not { } state ||
            LocalCenter(world, actor) is not { } center) return null;
        long now = Now(world);
        long balance = Inventory.Balance(world, actor.Id, "spirit-stone");
        var quote = Catalog(world, actor, center.Id).FirstOrDefault(entry => entry.Field == field && !entry.AlreadyKnown &&
            entry.Price <= balance && now - entry.ObservedAt < state.Policy.FreshnessSeconds);
        return quote is null ? null : Intent(world, actor, source, ActionKind.AcquireIntelligence, center.Id,
            quote.Version.ToString(CultureInfo.InvariantCulture), quote.Price, reason);
    }

    internal static ActionIntent? Travel(WorldState world, CharacterState actor, DecisionSource source, HexCoord destination, string reason)
    {
        if (world.HexMap is not { } map || actor.HexPosition is not { } here || destination == here) return null;
        var known = Known(world, actor.Id, IntelligenceField.Geography).Where(fact => CanWalk(fact.Geography))
            .Select(fact => fact.Cell).ToHashSet();
        known.Add(here);
        if (destination.IsAdjacentTo(here)) known.Add(destination);
        var tree = RouteTree(here, known);
        if (!tree.TryGetValue(destination, out var previous)) return null;
        while (previous != here)
        {
            destination = previous;
            previous = tree[destination];
        }
        int burden = DemoTravelLoad.For(world, actor)?.Burden?.StepTicks ?? 0;
        return HexTravelKnowledge.Waypoint(map, here, destination, known, burden) is { } step && step != here
            ? new($"intel-travel:{actor.Id}:{world.NextSequence}:{step}", actor.Id, step.ToString(), "travel", 1, 0,
                source, ActionKind.Travel, reason) : null;
    }
}
