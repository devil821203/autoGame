using Cultivation.Domain;
using Cultivation.AI;

namespace Cultivation.Simulation;

internal static class DemoSettlementExploration
{
    internal static IEnumerable<ScoredAction> Evaluate(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (source != DecisionSource.Player || world.HexMap is not { Regional.Frontier: not null } map)
            yield break;
        var priority = actor.AutonomousPriorities?.FirstOrDefault(item => item.Category == AutonomousActionCategory.Exploration);
        bool roleExplores = actor.DemoRole?.PriorityFocus?.Contains(AutonomousActionCategory.Exploration) == true;
        if (priority?.Enabled == false || !roleExplores && priority?.Level is not (>= AutonomousPriority.FocusLevel))
            yield break;

        var here = HexNavigation.Position(map, actor);
        if (world.ExplorationIntelligence is not null)
        {
            var observed = ExplorationIntelligence.Known(world, actor.Id, IntelligenceField.Geography).ToArray();
            bool foundSettlement = false;
            foreach (var fact in observed
                         .Where(fact => fact.Cell != here && fact.Geography?.SiteKind is SiteKind.Village or SiteKind.Town or SiteKind.City)
                         .OrderBy(fact => here.DistanceTo(fact.Cell)).ThenBy(fact => fact.Id))
            {
                if (HexTravelKnowledge.HasArrived(world, actor.Id, fact.Cell)) continue;
                string reason = $"前往已知聚落「{fact.Geography!.SiteName}」查訪可用的補給與交易。";
                if (ExplorationIntelligence.Travel(world, actor, source, fact.Cell, reason) is { } trip)
                {
                    foundSettlement = true;
                    yield return new(trip, 3, reason);
                }
            }
            if (foundSettlement) yield break;
            const string frontierReason = "已知聚落已查訪，前往有未觀察鄰地的邊緣找新路線。";
            if (ExplorationIntelligence.ExploreFrontier(world, actor, source, frontierReason) is { } frontier)
                yield return new(frontier, 1, frontier.DecisionDetail ?? frontierReason);
            yield break;
        }
        var known = HexTravelKnowledge.Observe(world, actor.Id, radius: 3);
        int burden = DemoTravelLoad.For(world, actor)?.Burden?.StepTicks ?? 0;
        foreach (var site in map.Sites.Where(site => site.Kind is SiteKind.Village or SiteKind.Town or SiteKind.City)
                     .Where(site => site.Anchor != here && known.Contains(site.Anchor))
                     .OrderBy(site => here.DistanceTo(site.Anchor)).ThenBy(site => site.Id, StringComparer.Ordinal))
        {
            if (HexTravelKnowledge.HasArrived(world, actor.Id, site.Anchor) ||
                HexTravelKnowledge.Waypoint(map, here, site.Anchor, known, burden) is not { } waypoint || waypoint == here)
                continue;

            string reason = $"前往已知聚落「{site.Name}」查訪可用的補給與交易。";
            yield return new(new ActionIntent($"settlement-scout:{actor.Id}:{world.NextSequence}:{site.Id}", actor.Id,
                waypoint.ToString(), "travel", 1, 0, source, ActionKind.Travel, reason), 3, reason);
        }
    }
}
