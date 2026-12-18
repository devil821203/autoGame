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
            bool surveyed = Known(world, actor.Id, assignment.Target, IntelligenceField.Food) is { } fact &&
                fact.Observer == actor.Id && fact.ObservedAt >= assignment.AcceptedAt;
            if (!surveyed && here == assignment.Target)
                yield return Survey("抵達受委託地塊，實地調查糧食。");
            else if (surveyed && here == commissioningSite.Anchor)
            {
                foreach (var report in Reports(world, actor, commissioningCenter.Id).Where(report =>
                             report.Cell == assignment.Target && report.Field == IntelligenceField.Food))
                    yield return Intent(world, actor, source, ActionKind.ReportIntelligence, commissioningCenter.Id,
                        report.Version.ToString(CultureInfo.InvariantCulture), report.Reward, "提交委託所需的親自調查結果。");
            }
            else if (Travel(surveyed ? commissioningSite.Anchor : assignment.Target,
                         surveyed ? "返回任務中心回報實地發現。" : "前往已承接的探索委託區域。") is { } trip)
                yield return trip;
            yield break;
        }

        if (world.Time?.DemoEssence is not { } essence ||
            (actor.TestProfession != TestProfession.Cook && (actor.MortalCultivation is null || essence.Current(actor) >= essence.TrainingCost)) ||
            Inventory.Balance(world, actor.Id, "food") > 0) yield break;
        if (actor.AutonomousPriorities?.Any(priority => priority.Category == AutonomousActionCategory.Survival && !priority.Enabled) == true)
            yield break;

        var center = LocalCenter(world, actor);
        var food = Known(world, actor.Id, IntelligenceField.Food).Where(fact => fact.Amount > 0 && !IsStale(world, fact))
            .OrderBy(fact => here.DistanceTo(fact.Cell)).ThenBy(fact => fact.Id).ToArray();
        foreach (var fact in food)
            if (here != fact.Cell && Travel(fact.Cell, "依本人掌握的近期糧食情報前往查找食材。") is { } trip)
                yield return trip;

        if (source == DecisionSource.Npc && center is not null && food.Length == 0)
        {
            var quote = Catalog(world, actor, center.Id).FirstOrDefault(entry => entry.Field == IntelligenceField.Food && !entry.AlreadyKnown &&
                now - entry.ObservedAt < state.Policy.FreshnessSeconds);
            if (quote is not null)
                yield return Intent(world, actor, source, ActionKind.AcquireIntelligence, center.Id,
                    quote.Version.ToString(CultureInfo.InvariantCulture), quote.Price, "缺少糧食線索，向本鎮任務中心查詢付費情報。");
        }

        ActionIntent Survey(string reason) => Intent(world, actor, source, ActionKind.SurveyIntelligence,
            here.ToString(), nameof(IntelligenceField.Food), reason: reason);

        ActionIntent? Travel(HexCoord destination, string reason)
        {
            if (destination == here) return null;
            var known = Known(world, actor.Id, IntelligenceField.Geography).Select(fact => fact.Cell).ToHashSet();
            known.Add(here);
            if (destination.IsAdjacentTo(here)) known.Add(destination);
            int burden = DemoTravelLoad.For(world, actor)?.Burden?.StepTicks ?? 0;
            return HexTravelKnowledge.Waypoint(map, here, destination, known, burden) is { } step && step != here
                ? new($"intel-travel:{actor.Id}:{world.NextSequence}:{step}", actor.Id, step.ToString(), "travel", 1, 0,
                    source, ActionKind.Travel, reason) : null;
        }
    }
}
