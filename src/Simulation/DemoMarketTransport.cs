using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class DemoMarketTransport
{
    internal static ActionIntent? Choose(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (world.Time?.MarketOrders is not { } market ||
            market.Settings.Rules.DemoSurplusBidRatio is not { } ratio ||
            world.HexMap?.Regional?.Frontier is null || world.LifeSystem is not { } life ||
            actor.Health <= 0 || actor.Hostile || ProductionSkill(actor) is not { } skill ||
            !market.Knowledge.TryGetValue(actor.Id, out var facts))
            return null;

        long now = MarketOrders.Now(world);
        var materials = ProductionMaterials(life, skill);
        foreach (var fact in facts.Values.OrderByDescending(fact => fact.ObservedAt)
                     .ThenBy(fact => fact.VenueId, StringComparer.Ordinal)
                     .ThenBy(fact => fact.ResourceId, StringComparer.Ordinal))
        {
            if (fact.RegionId != actor.RegionId || fact.ExpiresAt <= now ||
                !materials.TryGetValue(fact.ResourceId, out long reserve) ||
                Inventory.Balance(world, actor.Id, fact.ResourceId) <= reserve ||
                fact.ReferencePrice <= 0 || !fact.Bids.Any(bid => bid.Price >= fact.ReferencePrice * ratio))
                continue;

            var venue = market.Settings.Rules.Venues.FirstOrDefault(location => location.Id == fact.VenueId);
            if (venue is null || MarketOrders.IsAtVenue(world, actor, venue)) continue;
            if (world.Missions.Any(mission => mission.Status == MissionStatus.Active &&
                    mission.DeadlineTick > world.Clock.Tick && mission.Participants.Contains(actor.Id)) ||
                SectDuties.ConstructionDeliveries(world, actor, source)
                    .Any(delivery => ActionValidator.ValidateForTravel(world, delivery.Intent) is null))
                return null;
            long travelTicks = HexNavigation.Duration(world, actor, venue.LocationId);
            long remaining = fact.ExpiresAt - now - MarketOrders.Duration(world);
            if (remaining <= 0 || travelTicks <= 0 || travelTicks > remaining / DiscreteTime.SecondsPerStep(world))
                continue;

            var intent = new ActionIntent($"market-trip:{actor.Id}:{world.NextSequence}", actor.Id,
                venue.LocationId, "travel", 1, 0, source, ActionKind.Travel,
                $"攜帶自有餘料前往市集查看先前取得的買單（{fact.ResourceId}）");
            if (ActionValidator.Validate(world, intent) is null) return intent;
        }
        return null;
    }

    internal static LifeSkillKind? ProductionSkill(CharacterState actor) => actor.TestProfession switch
    {
        TestProfession.Pharmacist => LifeSkillKind.Pharmacy,
        TestProfession.Smith => LifeSkillKind.Smithing,
        _ => null
    };

    internal static Dictionary<string, long> ProductionMaterials(LifeSystemState life, LifeSkillKind? skill) =>
        life.Recipes.Where(recipe => recipe.Skill == skill).SelectMany(recipe => recipe.Inputs)
            .GroupBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Max(pair => pair.Value), StringComparer.Ordinal);
}
