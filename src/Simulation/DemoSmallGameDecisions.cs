using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class DemoSmallGameDecisions
{
    internal static ActionIntent? Choose(WorldState world, CharacterState actor, DecisionSource source)
    {
        if (source != DecisionSource.Npc || actor.Aspiration != Aspiration.Wealth || actor.TestProfession != TestProfession.None ||
            actor.Hostile || actor.OrganizationId is not null || actor.Health < 50 || actor.HexPosition is not { } cell ||
            world.HexMap is not { DemoWildHunting.Rules: { HideYield: > 0 } hunting, Regional.Frontier: not null } map ||
            world.Time?.MarketOrders is not { Settings.Rules.DemoSurplusBidRatio: decimal ratio } market ||
            Inventory.Balance(world, actor.Id, "spirit-stone") >= actor.DesiredStones)
            return null;

        var venue = market.Settings.Rules.Venues.FirstOrDefault(item => item.RegionId == actor.RegionId && item.LocationId == "town");
        if (venue is null || RegionGeometry.Resolve(map, actor, venue.LocationId) is not { } town || cell.DistanceTo(town) > 1)
            return null;

        const string hide = DemoWildHuntingActions.Hide;
        string key = venue.Id + ":" + hide;
        string outing = "hide-hunt-trip:" + venue.Id + ":";
        long now = MarketOrders.Now(world);
        if (cell != town)
        {
            var personal = market.Knowledge.GetValueOrDefault(actor.Id)?.GetValueOrDefault(key);
            if (personal is null) return null;
            int abundance = DemoWildHuntingActions.Abundance(world, actor.Id, cell) ?? 0;
            bool worthHunting = personal.ExpiresAt > now && personal.Bids.Any(bid => bid.Price >= personal.ReferencePrice * ratio) &&
                Inventory.Balance(world, actor.Id, hide) == 0 && abundance >= (hunting.MarketMinimumAbundance ?? 1);
            if (worthHunting)
            {
                var intent = new ActionIntent($"hide-hunt:{actor.Id}:{world.NextSequence}", actor.Id, cell.ToString(),
                    DemoWildHuntingActions.Resource, 1, 0, source, ActionKind.HuntSmallGame, "在親到的野地狩獵，回應自己見過的獸皮需求。");
                if (ActionValidator.Validate(world, intent) is null) return intent;
            }
            return Trip("hide-hunt-return:", town, "返回自己已到訪的市集。");
        }

        if (Inventory.Balance(world, actor.Id, hide) > 0 || !MarketOrders.IsAtVenue(world, actor, venue) ||
            world.Pending.Any(pending => pending.Intent.Id.StartsWith(outing, StringComparison.Ordinal)) ||
            world.Scheduled.Any(task => task.Intent.Id.StartsWith(outing, StringComparison.Ordinal)))
            return null;
        decimal fair = MarketOrders.Reference(world, venue.Id, hide) * ratio;
        if (fair <= 0 ||
            !market.Orders.Values.Any(order => order.VenueId == venue.Id && order.ResourceId == hide &&
                order.Side == MarketOrderSide.Buy && order.Phase == MarketOrderPhase.Open &&
                order.ExpiresAt > now && order.OwnerId != actor.Id && order.LimitPrice >= fair))
            return null;

        var local = MarketOrders.Observe(world, actor.Id, venue.Id, hide);
        if (local is null || !local.Bids.Any(bid => bid.Price >= local.ReferencePrice * ratio)) return null;
        foreach (var tile in map.Tiles.Where(tile => tile.Coord.IsAdjacentTo(town) && HexNavigation.Passable(tile) &&
            tile.PlaceId is null && tile.Settlement is null && DemoWildHuntingActions.HideYield(hunting, tile) > 0 &&
            RegionGeometry.Allows(map, town, tile.Coord)).OrderByDescending(tile => tile.Forest)
            .ThenBy(tile => tile.Coord.Q).ThenBy(tile => tile.Coord.R))
            if (Trip(outing, tile.Coord, "帶著親見的獸皮買單資訊，到鄰近野地找獵物。") is { } trip) return trip;
        return null;

        ActionIntent? Trip(string prefix, HexCoord target, string reason)
        {
            var request = new ActionIntent($"{prefix}{actor.Id}:{world.NextSequence}", actor.Id, target.ToString(),
                "travel", 1, 0, source, ActionKind.Travel, reason);
            return ActionValidator.Validate(world, request) is null ? request : null;
        }
    }
}
