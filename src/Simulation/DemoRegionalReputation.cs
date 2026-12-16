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
        RegionalReputationKind.Infamy when rules.PerWitnessedHostileAttack > 0 => rules.PerWitnessedHostileAttack,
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

    internal static void RecordWitnessedAttack(WorldState world, string attackerId, string defenderId,
        IReadOnlyCollection<string>? allies = null)
    {
        if (world.HexMap?.DemoRegionalReputation is not { Rules.PerWitnessedHostileAttack: > 0 } state) return;
        var attacker = world.Characters.Single(actor => actor.Id == attackerId);
        if (attacker is not { Hostile: true, MonsterKind: MonsterKind.None, HexPosition: { } position }) return;
        var defender = world.Characters.Single(actor => actor.Id == defenderId);
        if (defender is not { Hostile: false, MonsterKind: MonsterKind.None } || defender.HexPosition != position ||
            RegionGeometry.At(world.HexMap, position) is not { } region)
            return;
        var witness = world.Characters.Where(actor => actor.Id != attackerId && actor.Id != defenderId &&
                allies?.Contains(actor.Id) != true && actor.MonsterKind == MonsterKind.None && !actor.Hostile &&
                actor.Health > 0 && actor.HexPosition == position && actor.RegionId == region.Id)
            .MinBy(actor => actor.Id, StringComparer.Ordinal);
        if (witness is null) return;
        var started = world.Events[^1];
        if (!DescribesAttack(started, attackerId, defenderId))
            throw new InvalidOperationException("An accepted hostile attack lacks its battle start event.");
        (state.WitnessedAttacks ??= []).Add(new(started.ActionId, attackerId, defenderId, witness.Id,
            position, started.Tick, world.Events.Count - 1, started.Sequence));
        Record(world, started.ActionId, attackerId, region.Id, RegionalReputationKind.Infamy);
    }

    private static bool DescribesAttack(WorldEvent started, string attackerId, string defenderId) =>
        started.Kind == "CombatStarted" && started.Detail == $"{attackerId}:{defenderId}" ||
        started.Kind == "TimedBattleStarted" && started.Detail == $"{attackerId}->{defenderId}";

    internal static void Validate(WorldState world)
    {
        if (world.HexMap?.DemoRegionalReputation is not { } state) return;
        if (world.HexMap.Regional is not { } topology ||
            state.Rules is not { MaximumScore: >= 1 and <= 1000, PerOrderFill: >= 1 and <= 100,
                PerCompletedService: >= 1 and <= 100, PerMissionDelivery: >= 1 and <= 100, PerBoardVictory: >= 0 and <= 100,
                PerWitnessedHostileAttack: >= 0 and <= 100 } ||
            state.Awards is null)
            throw new InvalidDataException($"{DemoRegionalReputationRules.ConfigurationPath}: invalid scope, award points or score cap.");
        var market = world.Time?.MarketOrders;
        if (state.Awards.Count == 0 && state.WitnessedAttacks is null && (market?.Fills.Count ?? 0) == 0 &&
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
        var attacks = VerifyWitnessedAttacks(world, state);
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
        foreach (var attack in attacks)
            Require(attack.Key.Attack, attack.Key.Attacker, attack.Value.Region, RegionalReputationKind.Infamy);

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
            RegionalReputationKind.Infamy => attacks.TryGetValue((award.SourceId, award.OwnerId), out var attack) &&
                attack.Region == award.RegionId && attack.Tick == award.Tick,
            _ => false
        };
    }

    private static Dictionary<(string Attack, string Attacker), (string Region, long Tick)> VerifyWitnessedAttacks(
        WorldState world, DemoRegionalReputationState state)
    {
        var result = new Dictionary<(string Attack, string Attacker), (string Region, long Tick)>();
        if (state.WitnessedAttacks is null) return result;
        var humans = world.Characters.Where(actor => actor.MonsterKind == MonsterKind.None).Select(actor => actor.Id)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var attack in state.WitnessedAttacks)
        {
            if (state.Rules.PerWitnessedHostileAttack <= 0 || attack is null || attack.EventIndex < 0 ||
                !humans.Contains(attack.AttackerId) || !humans.Contains(attack.DefenderId) || !humans.Contains(attack.WitnessId) ||
                attack.AttackerId == attack.DefenderId || attack.WitnessId == attack.AttackerId || attack.WitnessId == attack.DefenderId ||
                RegionGeometry.At(world.HexMap!, attack.Position) is not { } region)
                throw new InvalidDataException("Invalid regional witness or hostile attack location.");
            var started = attack.EventIndex < world.Events.Count && world.Events[attack.EventIndex].Sequence == attack.EventSequence
                ? world.Events[attack.EventIndex] : world.Events.FirstOrDefault(item => item.Sequence == attack.EventSequence);
            if (started is null || started.ActionId != attack.ActionId || started.Tick != attack.Tick ||
                !DescribesAttack(started, attack.AttackerId, attack.DefenderId) ||
                !result.TryAdd((attack.ActionId, attack.AttackerId), (region.Id, attack.Tick)))
                throw new InvalidDataException("Regional infamy lacks a distinct witnessed battle start.");
        }
        return result;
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
