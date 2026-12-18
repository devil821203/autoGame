using Cultivation.Domain;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace Cultivation.Simulation;

public sealed record SmallGameCoverage(string? RegionId, int HuntingCells, int CellsWithGame, int CellsBelowCapacity,
    int VisitedHuntingCells, int RecoveredHuntingCells);

public static class DemoWildHuntingActions
{
    internal const string Source = "$demo-wild-hunt";
    internal const string Resource = "food";
    internal const string Hide = "beast-hide";
    internal const string Reward = "WildGameHarvested";
    private static readonly ConditionalWeakTable<DemoWildHuntReceipt, RareHideSample> VerifiedHideSamples = new();
    private sealed record RareHideSample(ulong Seed, int Roll);

    public static int? Abundance(WorldState world, string actorId, HexCoord cell)
    {
        if (HuntingSite(world, actorId, cell) is not { } tile) return null;
        var map = world.HexMap!;
        var state = map.DemoWildHunting!;
        int capacity = Capacity(map, tile, state.Rules);
        var last = state.Hunts.LastOrDefault(hunt => hunt.Site == cell);
        return Restored(world.Time!.Rules.TicksPerDay, state.Rules, capacity, world.Clock.Tick, last);
    }

    public static SmallGameCoverage[] SummarizeForAudit(WorldState world)
    {
        if (world.HexMap is not { DemoWildHunting: { } state } map || world.Time is not { } time)
            return [];

        var lastByCell = new Dictionary<HexCoord, DemoWildHuntReceipt>();
        foreach (var receipt in state.Hunts) lastByCell[receipt.Site] = receipt;
        var tiles = map.Tiles.ToDictionary(tile => tile.Coord);
        return map.Tiles.Where(IsHuntingGround).Select(tile =>
            {
                int capacity = Capacity(tile, state.Rules, FreshWater.At(map, tile.Coord, tiles));
                var last = lastByCell.GetValueOrDefault(tile.Coord);
                int amount = Restored(time.Rules.TicksPerDay, state.Rules, capacity, world.Clock.Tick, last);
                return (RegionId: RegionGeometry.At(map, tile.Coord)?.Id, Capacity: capacity, Amount: amount, Last: last);
            })
            .GroupBy(cell => cell.RegionId).OrderBy(cells => cells.Key, StringComparer.Ordinal)
            .Select(cells => new SmallGameCoverage(cells.Key, cells.Count(), cells.Count(cell => cell.Amount > 0),
                cells.Count(cell => cell.Amount < cell.Capacity), cells.Count(cell => cell.Last is not null),
                cells.Count(cell => cell.Last is not null && cell.Amount > cell.Last.After))).ToArray();
    }

    internal static string? Validate(WorldState world, ActionIntent intent)
    {
        var actor = world.Characters.Single(character => character.Id == intent.ActorId);
        if (actor.HexPosition is not { } cell || intent.TargetId != cell.ToString() || intent.ResourceId != Resource ||
            intent.Quantity != 1 || intent.DurationTicks != 0 || intent.MissionId is not null || intent.OrganizationId is not null ||
            Abundance(world, actor.Id, cell) is not > 0)
            return "需在當前有小型獵物的野地狩獵。";
        var rules = world.HexMap!.DemoWildHunting!.Rules;
        var tile = world.HexMap.Tiles.Single(item => item.Coord == cell);
        int hide = HideYield(rules, tile) + (RareHideEligible(rules, tile) ? rules.RareForestHide!.ExtraHide : 0);
        return InventoryCapacity.CanReceive(world, intent.ActorId, Resource, 1) &&
            (hide == 0 || InventoryCapacity.CanReceive(world, intent.ActorId, Hide, hide)) ? null : "行囊無法容納獵獲。";
    }

    internal static void Resolve(WorldState world, ActionIntent intent)
    {
        var actor = world.Characters.Single(character => character.Id == intent.ActorId);
        var cell = actor.HexPosition!.Value;
        var map = world.HexMap!;
        var state = map.DemoWildHunting!;
        var tile = map.Tiles.Single(tile => tile.Coord == cell);
        int capacity = Capacity(map, tile, state.Rules);
        int abundance = Abundance(world, actor.Id, cell)!.Value;
        ulong randomBefore = world.RandomState;
        var random = new SeededRandom(randomBefore);
        int roll = Roll(random);
        world.RandomState = random.State;
        DemoWildHuntAttempt? attempt = null;
        if (state.Rules.Senses is { } senses)
        {
            var attribute = world.DemoAttributes?.Attributes.SingleOrDefault(item => item.Id == DemoAttribute.Senses);
            decimal effective = attribute is null ? senses.Reference : DemoAttributeCalculator.Value(world, actor, attribute).EffectiveValue;
            attempt = new(effective, senses.Chance(abundance, effective), randomBefore, random.State);
        }
        bool caught = roll < (attempt?.Chance ?? abundance);
        var (rareRoll, bonus) = RareHide(world, tile, state.Rules, intent.Id, world.Clock.Tick, caught);
        int hide = caught ? HideYield(state.Rules, tile) + bonus : 0;
        int depletion = caught ? state.Rules.HarvestDepletion : state.Rules.SearchDepletion;
        state.Hunts.Add(new(intent.Id, actor.Id, cell, world.Clock.Tick, capacity, abundance, roll,
            Math.Max(0, abundance - depletion)) { HideQuantity = hide, RareHideRoll = rareRoll, Attempt = attempt });
        if (caught) ActionExecutor.Transfer(world, intent, Source, actor.Id, Reward);
        if (hide > 0) ActionExecutor.Transfer(world, intent with { ResourceId = Hide, Quantity = hide }, Source, actor.Id, Reward);
        ActionExecutor.Emit(world, intent.Id, caught ? "WildHuntCaught" : "WildHuntMissed", actor.Id);
        if (bonus > 0) ActionExecutor.Emit(world, intent.Id, "WildHuntRareHide", $"{actor.Id}:{bonus}");
        if (!caught) DemoPredatorEncounters.AfterFailedHunt(world, intent, actor, tile);
    }

    internal static void ValidateHistory(WorldState world, IReadOnlySet<string> processedIntents,
        IReadOnlyDictionary<HexCoord, HexTile> tiles)
    {
        if (world.HexMap is not { DemoWildHunting: { } state } map) return;
        state.Rules.Validate();
        if (world.Time is not { Rules.TicksPerDay: > 0 } time || state.Hunts is null)
            throw new InvalidDataException("Missing wild hunting calendar or history");
        if (state.Hunts.Count == 0) return;
        var bySite = new Dictionary<HexCoord, DemoWildHuntReceipt>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var actors = world.Characters.Select(actor => actor.Id).ToHashSet(StringComparer.Ordinal);
        var events = world.Events.Where(item => item.Kind is "WildHuntCaught" or "WildHuntMissed" or "WildHuntRareHide")
            .ToLookup(item => item.ActionId);
        var rewards = world.Ledger.Where(item => item.From == Source).ToLookup(item => item.ActionId);
        foreach (var hunt in state.Hunts)
        {
            var last = bySite.GetValueOrDefault(hunt.Site);
            if (!tiles.TryGetValue(hunt.Site, out var tile) || !IsHuntingGround(tile))
                throw new InvalidDataException("Invalid wild hunting ground.");
            var (rareRoll, bonus) = ValidateRareHide(world, tile, state.Rules, hunt);
            var huntEvents = events[hunt.ActionId];
            if (!actors.Contains(hunt.ActorId) ||
                !ids.Add(hunt.ActionId) || !processedIntents.Contains(hunt.ActionId) || hunt.Tick < (last?.Tick ?? 0) ||
                hunt.Tick > world.Clock.Tick || hunt.Roll is < 0 or >= 100 || !ValidAttempt(hunt, state.Rules) ||
                !PossibleCapacity(tile, state.Rules, hunt.Capacity) ||
                hunt.Before <= 0 || hunt.Before != Restored(time.Rules.TicksPerDay, state.Rules, hunt.Capacity, hunt.Tick, last) ||
                hunt.After != Math.Max(0, hunt.Before - (hunt.Caught ? state.Rules.HarvestDepletion : state.Rules.SearchDepletion)) ||
                huntEvents.Count() != (bonus > 0 ? 2 : 1) || !huntEvents.Any(item => item.Tick == hunt.Tick &&
                    item.Kind == (hunt.Caught ? "WildHuntCaught" : "WildHuntMissed") && item.Detail == hunt.ActorId) ||
                hunt.RareHideRoll != rareRoll || bonus > 0 && !huntEvents.Any(row => row.Kind == "WildHuntRareHide" &&
                    row.Tick == hunt.Tick && row.Detail == $"{hunt.ActorId}:{bonus}") ||
                hunt.HideQuantity != (hunt.Caught ? HideYield(state.Rules, tile) + bonus : 0) || !ValidRewards(hunt, rewards[hunt.ActionId]))
                throw new InvalidDataException("Invalid wild hunting history or reward");
            bySite[hunt.Site] = hunt;
        }
        if (rewards.Any(group => !ids.Contains(group.Key)) || events.Any(group => !ids.Contains(group.Key)))
            throw new InvalidDataException("Unbacked hunting reward");
    }

    private static int Roll(SeededRandom random) => (int)((ulong)random.NextUInt32() * 100 >> 32);

    private static bool ValidAttempt(DemoWildHuntReceipt hunt, DemoWildHuntingRules rules)
    {
        if (rules.Senses is not { } senses) return hunt.Attempt is null;
        if (hunt.Attempt is not { EffectiveSenses: >= 0 } attempt ||
            attempt.Chance != senses.Chance(hunt.Before, attempt.EffectiveSenses)) return false;
        var random = new SeededRandom(attempt.RandomBefore);
        return Roll(random) == hunt.Roll && random.State == attempt.RandomAfter;
    }

    private static bool RareHideEligible(DemoWildHuntingRules rules, HexTile tile) =>
        rules.RareForestHide is not null && tile.Forest && HideYield(rules, tile) > 0;

    internal static (int? Roll, int Bonus) RareHide(WorldState world, HexTile tile, DemoWildHuntingRules rules,
        string actionId, long tick, bool caught)
    {
        if (!caught || !RareHideEligible(rules, tile) || world.HexMap?.Regional is not { } regional) return (null, 0);
        int roll = ComputeRareHideRoll(regional.Seed, tile.Coord, actionId, tick);
        return (roll, roll < rules.RareForestHide!.ChancePercent ? rules.RareForestHide.ExtraHide : 0);
    }

    private static (int? Roll, int Bonus) ValidateRareHide(WorldState world, HexTile tile, DemoWildHuntingRules rules,
        DemoWildHuntReceipt hunt)
    {
        if (!hunt.Caught || !RareHideEligible(rules, tile) || world.HexMap?.Regional is not { } regional) return (null, 0);
        // Transaction clones share immutable receipts. An independently loaded receipt still recomputes its sample.
        if (!VerifiedHideSamples.TryGetValue(hunt, out var sample))
            sample = VerifiedHideSamples.GetValue(hunt, receipt =>
                new(regional.Seed, ComputeRareHideRoll(regional.Seed, receipt.Site, receipt.ActionId, receipt.Tick)));
        int roll = sample.Seed == regional.Seed ? sample.Roll : ComputeRareHideRoll(regional.Seed, hunt.Site, hunt.ActionId, hunt.Tick);
        return (roll, roll < rules.RareForestHide!.ChancePercent ? rules.RareForestHide.ExtraHide : 0);
    }

    private static int ComputeRareHideRoll(ulong seed, HexCoord cell, string actionId, long tick)
    {
        string key = FormattableString.Invariant($"demo-rare-hide:1:{seed}:{cell.Q}:{cell.R}:{tick}:{actionId}");
        uint sample = BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return (int)((ulong)sample * 100 >> 32);
    }

    private static bool ValidRewards(DemoWildHuntReceipt hunt, IEnumerable<LedgerEntry> rewards)
    {
        var rows = rewards.ToArray();
        if (!hunt.Caught) return rows.Length == 0;
        return rows.Length == (hunt.HideQuantity > 0 ? 2 : 1) &&
            rows.All(item => item.Tick == hunt.Tick && item.To == hunt.ActorId && item.Reason == Reward) &&
            rows.Any(item => item.ResourceId == Resource && item.Quantity == 1) &&
            (hunt.HideQuantity == 0 || rows.Any(item => item.ResourceId == Hide && item.Quantity == hunt.HideQuantity));
    }

    internal static int HideYield(DemoWildHuntingRules rules, HexTile tile) =>
        tile.Terrain == HexTerrain.Plains ? rules.HideYield ?? 0 : 0;

    private static HexTile? HuntingSite(WorldState world, string actorId, HexCoord cell) =>
        world.Time is not null && world.HexMap is { DemoWildHunting: not null } map &&
        world.Characters.Any(actor => actor.Id == actorId && actor.HexPosition == cell)
            ? map.Tiles.FirstOrDefault(tile => tile.Coord == cell && IsHuntingGround(tile)) : null;

    private static bool IsHuntingGround(HexTile tile) => HexNavigation.Passable(tile) && tile.Settlement is null && tile.PlaceId is null;

    private static int Capacity(HexMapState map, HexTile tile, DemoWildHuntingRules rules) =>
        Capacity(tile, rules, FreshWater.At(map, tile.Coord));

    private static int Capacity(HexTile tile, DemoWildHuntingRules rules, FreshWaterLevel water) =>
        Math.Min(100, TerrainCapacity(tile, rules) + (water != FreshWaterLevel.Scarce ? rules.FreshWaterBonus : 0));

    private static bool PossibleCapacity(HexTile tile, DemoWildHuntingRules rules, int capacity)
    {
        int terrain = TerrainCapacity(tile, rules);
        return capacity == Math.Min(100, terrain) || capacity == Math.Min(100, terrain + rules.FreshWaterBonus);
    }

    private static int TerrainCapacity(HexTile tile, DemoWildHuntingRules rules) =>
        (tile.Terrain == HexTerrain.Desert ? rules.Desert : rules.Plains) + (tile.Forest ? rules.ForestBonus : 0);

    private static int Restored(int ticksPerDay, DemoWildHuntingRules rules, int capacity, long tick, DemoWildHuntReceipt? last)
    {
        if (last is null) return capacity;
        long days = Math.Min(capacity, tick / ticksPerDay - last.Tick / ticksPerDay);
        return (int)Math.Min(capacity, last.After + days * rules.RecoveryPerDay);
    }
}
