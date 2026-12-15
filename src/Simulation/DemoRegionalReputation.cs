using Cultivation.Domain;
using System.Text.Json;

namespace Cultivation.Simulation;

public static class DemoRegionalReputation
{
    private const string VictoryKind = "RegionalBoardVictory";
    private sealed record BattleVictory(string ActorId, string RegionId, BattleSide Side);

    public static int Score(WorldState world, string ownerId, string regionId, RegionalReputationKind kind)
    {
        if (world.HexMap?.DemoRegionalReputation is not { } state) return 0;
        long points = state.Awards.Where(award => award.OwnerId == ownerId && award.RegionId == regionId && award.Kind == kind)
            .Sum(award => (long)award.Points);
        return (int)Math.Min(points, state.Rules.MaximumScore);
    }

    internal static void Record(WorldState world, string source, string owner, string region, RegionalReputationKind kind)
    {
        if (world.HexMap?.DemoRegionalReputation is not { } state ||
            world.HexMap.Regional?.Regions.Any(place => place.Id == region) != true ||
            Value(state.Rules, kind) is not int points) return;
        state.Awards.Add(new(source, owner, region, kind, world.Clock.Tick, points));
    }

    private static int? Value(DemoRegionalReputationRules rules, RegionalReputationKind kind) => kind switch
    {
        RegionalReputationKind.Martial when rules.PerBoardVictory > 0 => rules.PerBoardVictory,
        RegionalReputationKind.Commercial => rules.PerOrderFill,
        RegionalReputationKind.Professional => rules.PerCompletedService,
        RegionalReputationKind.Social => rules.PerMissionDelivery,
        _ => null
    };

    internal static string? ServiceRegion(WorldState world, PaidServiceContract contract) =>
        world.HexMap is { } map && contract.Position is { } position ? RegionGeometry.At(map, position)?.Id : null;

    internal static void RecordBoardVictory(WorldState world, BoardBattle battle)
    {
        if (world.HexMap?.DemoRegionalReputation?.Rules.PerBoardVictory is not > 0 || battle.Winner is not { } winningSide)
            return;
        foreach (var fighter in battle.Fighters.Where(fighter => fighter.Side == winningSide))
        {
            var actor = world.Characters.Single(person => person.Id == fighter.ActorId);
            if (actor.MonsterKind != MonsterKind.None || actor.Health <= 0 ||
                world.HexMap.Regional?.Regions.Any(region => region.Id == actor.RegionId) != true) continue;
            ActionExecutor.Emit(world, battle.Id, VictoryKind, JsonSerializer.Serialize(new BattleVictory(actor.Id, actor.RegionId, winningSide)));
            Record(world, battle.Id, actor.Id, actor.RegionId, RegionalReputationKind.Martial);
        }
    }

    internal static void Validate(WorldState world)
    {
        if (world.HexMap?.DemoRegionalReputation is not { } state) return;
        if (world.HexMap.Regional is not { } topology ||
            state.Rules is not { MaximumScore: >= 1 and <= 1000, PerOrderFill: >= 1 and <= 100,
                PerCompletedService: >= 1 and <= 100, PerMissionDelivery: >= 1 and <= 100, PerBoardVictory: >= 0 and <= 100 } ||
            state.Awards is null)
            throw new InvalidDataException($"{DemoRegionalReputationRules.ConfigurationPath}: invalid scope, award points or score cap.");
        var market = world.Time?.MarketOrders;
        if (state.Awards.Count == 0 && (market?.Fills.Count ?? 0) == 0 &&
            world.PaidServiceReceipts.Count == 0 && world.Deliveries.Count == 0 &&
            (state.Rules.PerBoardVictory == 0 || world.LifeSystem?.FinishedBattles.Count is null or 0)) return;
        var owners = world.Characters.Select(actor => actor.Id).Concat(world.Organizations.Select(owner => owner.Id))
            .ToHashSet(StringComparer.Ordinal);
        var regions = topology.Regions.Select(region => region.Id).ToHashSet(StringComparer.Ordinal);
        var trades = market?.Fills.ToDictionary(fill => fill.Id, StringComparer.Ordinal);
        var services = world.PaidServiceReceipts.Where(receipt => receipt.Success).ToDictionary(receipt => receipt.ActionId, StringComparer.Ordinal);
        var deliveries = world.Deliveries.ToDictionary(receipt => receipt.ActionId, StringComparer.Ordinal);
        var missions = world.Missions.ToDictionary(mission => mission.Id, StringComparer.Ordinal);
        var victories = ReadVictories(world, state.Rules.PerBoardVictory > 0);
        var unique = new HashSet<(string SourceId, string OwnerId, RegionalReputationKind Kind)>();
        foreach (var award in state.Awards)
        {
            if (award is null || !owners.Contains(award.OwnerId) || !regions.Contains(award.RegionId) ||
                award.Points != Value(state.Rules, award.Kind) || award.Tick < 0 || award.Tick > world.Clock.Tick ||
                !unique.Add((award.SourceId, award.OwnerId, award.Kind)) || !Backed(award))
                throw new InvalidDataException("Regional reputation is duplicated or lacks a verified local source.");
        }

        void Require(string source, string owner, string? region, RegionalReputationKind kind)
        {
            if (region is not null && regions.Contains(region) && !unique.Contains((source, owner, kind)))
                throw new InvalidDataException("A verified local transaction lacks its regional reputation record.");
        }
        if (market is not null)
        {
            var venues = market.Settings.Rules.Venues.ToDictionary(venue => venue.Id, venue => venue.RegionId, StringComparer.Ordinal);
            foreach (var fill in market.Fills)
            {
                string? region = venues.GetValueOrDefault(fill.VenueId);
                Require(fill.Id, market.Orders[fill.BuyOrderId].OwnerId, region, RegionalReputationKind.Commercial);
                Require(fill.Id, market.Orders[fill.SellOrderId].OwnerId, region, RegionalReputationKind.Commercial);
            }
        }
        foreach (var service in services.Values)
            Require(service.ActionId, service.Contract.ProviderId, ServiceRegion(world, service.Contract), RegionalReputationKind.Professional);
        foreach (var delivery in deliveries.Values)
            Require(delivery.ActionId, delivery.ActorId, missions.GetValueOrDefault(delivery.MissionId)?.RegionId, RegionalReputationKind.Social);
        foreach (var victory in victories)
            Require(victory.Key.Battle, victory.Key.Actor, victory.Value.Region, RegionalReputationKind.Martial);

        bool Backed(RegionalReputationAward award) => award.Kind switch
        {
            RegionalReputationKind.Martial => victories.TryGetValue((award.SourceId, award.OwnerId), out var victory) &&
                victory.Region == award.RegionId && victory.Tick == award.Tick,
            RegionalReputationKind.Commercial => trades?.GetValueOrDefault(award.SourceId) is { } fill &&
                market!.Settings.Rules.Venues.Any(venue => venue.Id == fill.VenueId && venue.RegionId == award.RegionId) &&
                (market.Orders.GetValueOrDefault(fill.BuyOrderId)?.OwnerId == award.OwnerId ||
                    market.Orders.GetValueOrDefault(fill.SellOrderId)?.OwnerId == award.OwnerId),
            RegionalReputationKind.Professional => services.TryGetValue(award.SourceId, out var service) &&
                service.Contract.ProviderId == award.OwnerId && service.Tick == award.Tick &&
                ServiceRegion(world, service.Contract) == award.RegionId,
            RegionalReputationKind.Social => deliveries.TryGetValue(award.SourceId, out var delivery) &&
                delivery.ActorId == award.OwnerId && delivery.Tick == award.Tick &&
                missions.GetValueOrDefault(delivery.MissionId)?.RegionId == award.RegionId,
            _ => false
        };
    }

    private static Dictionary<(string Battle, string Actor), (string Region, long Tick)> ReadVictories(WorldState world, bool enabled)
    {
        var result = new Dictionary<(string Battle, string Actor), (string Region, long Tick)>();
        if (!enabled || world.LifeSystem?.FinishedBattles.Count is null or 0) return result;
        var victories = world.Events.Where(item => item.Kind == VictoryKind).ToArray();
        if (victories.Length == 0) return result;
        var battleIds = victories.Select(item => item.ActionId).ToHashSet(StringComparer.Ordinal);
        var ended = world.Events.Where(item => item.Kind == "BoardBattleEnded" && battleIds.Contains(item.ActionId))
            .ToLookup(item => item.ActionId, StringComparer.Ordinal);
        foreach (var item in victories)
        {
            BattleVictory? victory;
            try { victory = JsonSerializer.Deserialize<BattleVictory>(item.Detail); }
            catch (JsonException error) { throw new InvalidDataException("Invalid regional victory record.", error); }
            if (victory is null || !world.LifeSystem.FinishedBattles.Contains(item.ActionId) ||
                ended[item.ActionId].Count(end => end.Detail == victory.Side.ToString() && end.Tick <= item.Tick) != 1 ||
                !result.TryAdd((item.ActionId, victory.ActorId), (victory.RegionId, item.Tick)))
                throw new InvalidDataException("Regional victory is duplicated or lacks a finished battle result.");
        }
        return result;
    }
}
