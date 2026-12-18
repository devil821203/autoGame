using Cultivation.Domain;
using System.Globalization;

namespace Cultivation.Simulation;

public static partial class ExplorationIntelligence
{
    public static bool Handles(ActionKind kind) => kind is ActionKind.SurveyIntelligence or ActionKind.ReportIntelligence or
        ActionKind.AcquireIntelligence or ActionKind.AcceptExplorationCommission;

    public static ActionIntent Intent(WorldState world, CharacterState actor, DecisionSource source, ActionKind kind,
        string target, string selection, long? price = null, string? reason = null) =>
        new($"intelligence:{actor.Id}:{world.NextSequence}:{kind}", actor.Id, target, selection, 1, 0, source,
            kind, reason, LimitPrice: price);

    internal static string? Validate(WorldState world, CharacterState actor, ActionIntent intent)
    {
        if (world.ExplorationIntelligence is not { } state || world.HexMap is not { } map ||
            intent.Quantity != 1 || intent.DurationTicks != 0 || intent.MissionId is not null ||
            intent.OrganizationId is not null || intent.Offer is not null || intent.Plan is not null)
            return "這項情報操作目前無法使用。";

        if (intent.Kind == ActionKind.SurveyIntelligence)
        {
            if (actor.HexPosition is not { } cell || intent.TargetId != cell.ToString() ||
                map.Journeys.Any(journey => journey.ActorId == actor.Id) ||
                !Enum.TryParse(intent.ResourceId, out IntelligenceField field) ||
                field is not (IntelligenceField.Food or IntelligenceField.Wildlife or IntelligenceField.Herbs or IntelligenceField.Spirit or IntelligenceField.Ore) ||
                field == IntelligenceField.Spirit && map.DemoSpiritField is null ||
                field == IntelligenceField.Ore && OreStock(world, actor) is null)
                return "需在目前地塊親自調查。";
            if (Known(world, actor.Id, cell, field) is { } known && !IsStale(world, known) &&
                known.Observer == actor.Id && known.ObservedAt / 3600 == Now(world) / 3600)
                return "這一小時已完成同類調查。";
            return null;
        }

        if (LocalCenter(world, actor) is not { } center || center.Id != intent.TargetId)
            return "需親自到達這座任務中心。";
        if (intent.Kind == ActionKind.AcceptExplorationCommission)
            return intent.ResourceId != "intelligence" || state.Commissions.TryGetValue(actor.Id, out var accepted) &&
                Now(world) - accepted.AcceptedAt < state.Policy.FreshnessSeconds ||
                CommissionTarget(world, center.Id) is null
                ? "目前沒有可承接且有預算的探索委託。" : null;

        if (!int.TryParse(intent.ResourceId, NumberStyles.None, CultureInfo.InvariantCulture, out int id) || Find(state, id) is not { } fact)
            return "情報版本無效。";

        bool report = intent.Kind == ActionKind.ReportIntelligence;
        int amount = report ? state.Policy.ReportReward : Price(state, fact);
        if (intent.LimitPrice != amount) return "報價已變更，請重新查詢。";
        if (report && !CanReport(world, state, actor.Id, center.Id, fact)) return "這份情報無法以新的實地成果回報。";
        if (!report && (!state.Centers.TryGetValue(center.Id, out var archive) ||
                archive.GetValueOrDefault(Key(fact.Cell, fact.Field)) != id || !AddsKnowledge(world, actor.Id, fact)))
            return "這個版本未上架，或角色已掌握相同或更新的情報。";
        string payer = report ? center.OrganizationId : actor.Id;
        string recipient = report ? actor.Id : center.OrganizationId;
        if (amount > 0 && (SettlementDailyEconomy.Available(world, center, payer, "spirit-stone") < amount ||
                !InventoryCapacity.CanReceive(world, recipient, "spirit-stone", amount)))
            return "可用錢財不足或收款容量不足。";
        return null;
    }

    internal static void Execute(WorldState world, ActionIntent intent)
    {
        var state = world.ExplorationIntelligence!;
        var actor = world.Characters.Single(person => person.Id == intent.ActorId);
        long now = Now(world);
        if (intent.Kind == ActionKind.SurveyIntelligence)
        {
            var cell = actor.HexPosition!.Value;
            var field = Enum.Parse<IntelligenceField>(intent.ResourceId);
            var threats = field == IntelligenceField.Wildlife
                ? world.Characters.Where(person => person.MonsterKind != MonsterKind.None && person.Health > 0 && person.HexPosition == cell).ToArray()
                : [];
            int amount = field switch
            {
                IntelligenceField.Food => DemoForageActions.Available(world, actor.Id, cell) ?? 0,
                IntelligenceField.Herbs => HerbsAt(world, cell),
                IntelligenceField.Spirit => DemoSpiritField.AtCurrentPosition(world, actor)?.EffectiveLevel ?? 0,
                IntelligenceField.Ore => OreStock(world, actor) ?? 0,
                _ => threats.Length
            };
            var fact = Add(state, new(state.Observations.Count + 1, cell, field, now, actor.Id, Amount: amount)
            {
                SmallGame = field == IntelligenceField.Wildlife ? DemoWildHuntingActions.Abundance(world, actor.Id, cell) ?? 0 : null,
                Wolves = field == IntelligenceField.Wildlife ? threats.Count(person => person.MonsterKind == MonsterKind.Wolf) : null,
                Bandits = field == IntelligenceField.Wildlife ? threats.Count(person => person.MonsterKind == MonsterKind.Bandit) : null,
                SurveyActionId = intent.Id
            });
            Remember(state, actor.Id, fact, now, IntelligenceSource.Direct);
            ObserveArrival(world, actor);
            ActionExecutor.Emit(world, intent.Id, "IntelligenceSurveyed", $"{actor.Id}:{cell}:{field}:{amount}");
            EventDecisions.Request(world, actor.Id, DecisionTrigger.StateChanged);
            return;
        }

        var center = world.Settlements.Single(item => item.Id == intent.TargetId);
        if (intent.Kind == ActionKind.AcceptExplorationCommission)
        {
            var path = CommissionPath(world, center.Id);
            state.Commissions[actor.Id] = new(center.Id, path[^1], now);
            GrantPublicRoute(world, state, actor.Id, center.Id, path);
            ActionExecutor.Emit(world, intent.Id, "ExplorationCommissionAccepted", $"{actor.Id}:{center.Id}");
            EventDecisions.Request(world, actor.Id, DecisionTrigger.StateChanged);
            return;
        }

        var observation = state.Observations[int.Parse(intent.ResourceId, CultureInfo.InvariantCulture) - 1];
        bool report = intent.Kind == ActionKind.ReportIntelligence;
        bool commission = report && state.Commissions.TryGetValue(actor.Id, out var assignment) && assignment.CenterId == center.Id &&
            assignment.Target == observation.Cell && CommissionField(observation.Field) && observation.ObservedAt >= assignment.AcceptedAt;
        int amountPaid = report ? state.Policy.ReportReward : Price(state, observation);
        if (amountPaid > 0)
            ActionExecutor.Transfer(world, intent with { ResourceId = "spirit-stone", Quantity = amountPaid },
                report ? center.OrganizationId : actor.Id, report ? actor.Id : center.OrganizationId,
                report ? ReportPayment : PurchasePayment);
        if (report)
        {
            Archive(state, center.Id)[Key(observation.Cell, observation.Field)] = observation.Id;
            if (commission) state.Commissions.Remove(actor.Id);
        }
        else
        {
            Remember(state, actor.Id, observation, now, amountPaid > 0 ? IntelligenceSource.Purchased : IntelligenceSource.Public, center.Id);
            if (amountPaid > 0 && actor.HexPosition is { } at)
            {
                var passable = state.Centers[center.Id].Values.Select(id => state.Observations[id - 1])
                    .Where(fact => CanWalk(fact.Geography)).Select(fact => fact.Cell).ToHashSet();
                GrantPublicRoute(world, state, actor.Id, center.Id, Path(at, observation.Cell, RouteTree(at, passable)));
            }
        }

        state.Receipts.Add(new(intent.Id, actor.Id, center.Id, observation.Id, now, amountPaid, report, commission));
        ActionExecutor.Emit(world, intent.Id, report ? "IntelligenceReported" : "IntelligenceAcquired", $"{actor.Id}:{center.Id}:{observation.Id}:{amountPaid}");
        EventDecisions.Request(world, actor.Id, DecisionTrigger.StateChanged);
    }

    private static int HerbsAt(WorldState world, HexCoord cell) => world.HexMap is { } map &&
        RegionGeometry.At(map, cell) is { } region && region.Resource == cell
            ? (int)Math.Clamp(Inventory.Balance(world, region.ResourceOwner, "herb"), 0, int.MaxValue) : 0;

    private static int? OreStock(WorldState world, CharacterState actor)
    {
        if (LocalCenter(world, actor) is not { } center ||
            world.SettlementRules?.Prices.Any(price => price.Item == "mineral") != true)
            return null;
        var quote = Intent(world, actor, DecisionSource.Npc, ActionKind.SettlementBuy, center.Id, "mineral");
        if (SettlementOperations.Shop(world, center, quote) is not { } shop) return null;
        string owner = SettlementOperations.Owner(world, center, shop);
        return (int)Math.Clamp(SettlementDailyEconomy.Available(world, center, owner, "mineral"), 0, int.MaxValue);
    }
}
