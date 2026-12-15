using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class SettlementRankProgression
{
    private const string AutomaticPrefix = "settlement-rank:";
    private const string DeclineEvent = "SettlementRankDecreased";
    internal static string HousingActionId(string settlementId) => "settlement-public-housing:" + settlementId;

    internal static string? Eligibility(WorldState world, SettlementState settlement)
    {
        if (world.SettlementRules?.RankProgression is not { } rules) return null;
        if (settlement.LastHappiness is not { Food: 1 } || settlement.Happiness < rules.MinimumHappiness)
            return "聚落需要穩定的食物供給與足夠幸福度。";
        if (!settlement.Buildings.Any(building => building.Kind == SettlementBuildingKind.Housing &&
            SettlementMaintenance.IsUsable(world, building)))
            return "聚落需要已完工且可使用的住房。";
        var map = world.HexMap!;
        var anchor = map.Sites.Single(site => site.Id == settlement.SiteId).Anchor;
        if (!settlement.Territory.Any(cell => FreshWater.At(map, cell) != FreshWaterLevel.Scarce))
            return "聚落需要穩定淡水。";
        var housingRules = world.SettlementBuildingRules!.Single(building => building.Kind == SettlementBuildingKind.Housing);
        bool hasLand = map.Tiles.Any(tile => tile.Coord.DistanceTo(anchor) <= HexTerritoryState.MaximumDistanceFromOriginalCenter &&
            tile.PlaceId is null && tile.Settlement is null && SettlementPlacement.Allows(housingRules, tile) &&
            (tile.LocalOrganizationId is null || tile.LocalOrganizationId == settlement.OrganizationId) &&
            !world.Settlements.Any(other => other.Id != settlement.Id && other.Territory.Contains(tile.Coord)) &&
            !settlement.Buildings.Any(building => building.Position == tile.Coord) &&
            !map.Buildings.Any(building => building.Coord == tile.Coord && building.Status != BuildingStatus.Cancelled));
        return hasLand ? null : "聚落三格內尚無可用的合法用地。";
    }

    internal static void Advance(WorldState world, SettlementState settlement)
    {
        if (world.SettlementRules?.RankProgression is not { } rules ||
            settlement.RankObservation?.LastDayTick >= world.Clock.Tick) return;
        var next = world.SettlementRules.Levels.SingleOrDefault(level => level.Level == settlement.Level + 1);
        if (next is not null && settlement.Population >= next.RequiredPopulation)
            BuildPublicHousing(world, settlement);
        var previous = settlement.RankObservation;
        if (previous?.LastDayTick != world.Clock.Tick - world.Time!.Rules.TicksPerDay) previous = null;
        int eligible = next is not null && settlement.Population >= next.RequiredPopulation &&
            Inventory.Balance(world, settlement.OrganizationId, "spirit-stone") >= next.Stones &&
            Inventory.Balance(world, settlement.OrganizationId, "wood") >= next.Wood &&
            Eligibility(world, settlement) is null ? (previous?.EligibleDays ?? 0) + 1 : 0;
        var current = world.SettlementRules.Levels.SingleOrDefault(level => level.Level == settlement.Level);
        int decline = rules.DeclineDays > 0 && current is not null && settlement.Population < current.RequiredPopulation &&
            settlement.Happiness <= rules.MaximumDeclineHappiness &&
            settlement.PopulationCapacity - world.SettlementRules.HallCapacityPerLevel >= settlement.Population
            ? (previous?.DecliningDays ?? 0) + 1 : 0;
        settlement.RankObservation = new(world.Clock.Tick, eligible) { DecliningDays = decline };
        if (next is not null && eligible >= rules.UpgradeDays)
        {
            string id = $"{AutomaticPrefix}{settlement.Id}:{world.Clock.Tick}";
            Upgrade(world, settlement, next, id);
            ActionExecutor.Emit(world, id, "SettlementRankIncreased", $"{settlement.Id}:{next.Level}");
        }
        else if (decline > 0 && decline >= rules.DeclineDays)
        {
            string id = $"settlement-decline:{settlement.Id}:{world.Clock.Tick}";
            settlement.Level--;
            settlement.PopulationCapacity -= world.SettlementRules.HallCapacityPerLevel;
            settlement.RankObservation = new(world.Clock.Tick, 0);
            (settlement.RankDeclines ??= []).Add(new(id, world.Clock.Tick, settlement.Level));
            ActionExecutor.Emit(world, id, DeclineEvent, settlement.Id);
            EventDecisions.SettlementPlanningChanged(world, settlement);
        }
    }

    private static void BuildPublicHousing(WorldState world, SettlementState settlement)
    {
        if (settlement.Buildings.Any(building => building.Kind == SettlementBuildingKind.Housing) ||
            settlement.LastHappiness is not { Food: 1 } || world.SettlementConstructionRules?.SingleOrDefault(rule =>
                rule.Kind == SettlementBuildingKind.Housing) is not { } cost ||
            SettlementDailyEconomy.Available(world, settlement, settlement.OrganizationId, "spirit-stone") < cost.Stones ||
            SettlementDailyEconomy.Available(world, settlement, settlement.OrganizationId, "wood") < cost.Wood ||
            settlement.PopulationCapacity > int.MaxValue - world.SettlementRules!.HousingCapacity) return;
        var map = world.HexMap!;
        var anchor = map.Sites.Single(site => site.Id == settlement.SiteId).Anchor;
        var tile = map.Tiles.Single(item => item.Coord == anchor);
        var buildingRule = world.SettlementBuildingRules!.Single(rule => rule.Kind == SettlementBuildingKind.Housing);
        if (!SettlementPlacement.Allows(buildingRule, tile)) return;
        string id = HousingActionId(settlement.Id);
        SettlementConstruction.BuildPublicHousing(world, settlement, anchor, id);
        ActionExecutor.Emit(world, id, "SettlementPublicHousingBuilt", settlement.Id);
    }

    internal static void Upgrade(WorldState world, SettlementState settlement, SettlementLevelRule next, string actionId)
    {
        foreach (var (item, quantity) in new[] { ("spirit-stone", next.Stones), ("wood", next.Wood) })
            if (quantity > 0)
                world.Ledger.Add(new(world.NextSequence++, world.Clock.Tick, actionId,
                    settlement.OrganizationId, "consumed", item, quantity, "SettlementUpgrade"));
        settlement.Level = next.Level;
        settlement.PopulationCapacity = checked(settlement.PopulationCapacity + world.SettlementRules!.HallCapacityPerLevel);
        if (world.SettlementRules.RankProgression is not null)
        {
            (settlement.RankUpgrades ??= []).Add(new(actionId, world.Clock.Tick, next.Level));
            if (settlement.RankObservation is { } observation)
                settlement.RankObservation = observation with { EligibleDays = 0, DecliningDays = 0 };
        }
        EventDecisions.OrganizationChanged(world, settlement.OrganizationId);
        EventDecisions.SettlementPlanningChanged(world, settlement);
    }

    internal static void Validate(WorldState world, Func<ILookup<string, LedgerEntry>> loadLedgerByAction)
    {
        var runtime = world.SettlementRules;
        var rules = runtime?.RankProgression;
        rules?.Validate();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var town in world.Settlements)
        {
            if (rules is null)
            {
                if (town.RankObservation is not null || town.RankUpgrades is not null || town.RankDeclines is not null)
                    throw new InvalidDataException("A village has rank progress without its rules.");
                continue;
            }
            int dailyTicks = world.Time!.Rules.TicksPerDay;
            if (town.RankObservation is { } sample && (sample.LastDayTick <= 0 || sample.LastDayTick > world.Clock.Tick ||
                sample.LastDayTick % dailyTicks != 0 || sample.EligibleDays < 0 || sample.EligibleDays >= rules.UpgradeDays ||
                sample.DecliningDays < 0 || sample.DecliningDays > 0 && sample.DecliningDays >= rules.DeclineDays))
                throw new InvalidDataException($"Invalid rank progress for {town.Id}.");
            int expected = runtime!.InitialLevel;
            long lastTick = -1;
            var transitions = (town.RankUpgrades ?? []).Select(row => (row.ActionId, row.Tick, row.Level, Step: 1))
                .Concat((town.RankDeclines ?? []).Select(row => (row.ActionId, row.Tick, row.Level, Step: -1)))
                .OrderBy(row => row.Tick).ThenBy(row => row.Level);
            foreach (var change in transitions)
            {
                int from = expected;
                expected += change.Step;
                var level = runtime.Levels.SingleOrDefault(item => item.Level == Math.Max(from, expected));
                if (level is null || change.Level != expected || expected < runtime.InitialLevel || !ids.Add(change.ActionId) ||
                    change.Tick < lastTick || change.Tick < 0 || change.Tick > world.Clock.Tick)
                    throw new InvalidDataException($"Invalid rank transition for {town.Id}.");
                lastTick = change.Tick;
                var payments = loadLedgerByAction()[change.ActionId].ToArray();
                if (change.Step < 0)
                {
                    if (rules.DeclineDays == 0 || change.Tick == 0 || change.Tick % dailyTicks != 0 || payments.Length != 0 ||
                        world.Events.Count(item => item.ActionId == change.ActionId &&
                            item.Kind == DeclineEvent && item.Tick == change.Tick && item.Detail == town.Id) != 1)
                        throw new InvalidDataException($"Invalid rank decline for {town.Id}.");
                    continue;
                }
                var expectedPayments = new[] { ("spirit-stone", level.Stones), ("wood", level.Wood) }.Where(row => row.Item2 > 0).ToArray();
                if (payments.Length != expectedPayments.Length || expectedPayments.Any(pair =>
                    payments.Count(row => row.From == town.OrganizationId && row.To == "consumed" &&
                        row.Reason == "SettlementUpgrade" && row.Tick == change.Tick &&
                        row.ResourceId == pair.Item1 && row.Quantity == pair.Item2) != 1))
                    throw new InvalidDataException($"Missing confirmed upgrade cost for {town.Id}.");
            }
            if (town.Level != expected)
                throw new InvalidDataException($"Missing village rank history for {town.Id}.");
        }
    }

    internal static int HighestLevel(SettlementState settlement) =>
        settlement.RankDeclines is { Count: > 0 } && settlement.RankUpgrades is { Count: > 0 } history
            ? Math.Max(settlement.Level, history.Max(change => change.Level)) : settlement.Level;

    internal static long HistoricalCapacity(SettlementState settlement, SettlementRuntimeRules rules) =>
        settlement.PopulationCapacity + (long)(HighestLevel(settlement) - settlement.Level) * rules.HallCapacityPerLevel;
}
