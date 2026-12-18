using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;
using System.Globalization;

internal static class ExplorationIntelligenceTests
{
    internal static readonly (string Name, Action Body)[] Cases =
    [
        ("INT normal commission discovers, reports, and sells without exposing its location before purchase", CommissionAndTrade),
        ("INT free public map acquisition changes one character without currency or resource knowledge", PublicAccess),
        ("INT observation and catalog references survive JSON and SQLite without exposing live values", SnapshotAndPersistence)
    ];

    private static WorldState Opening()
    {
        var config = GameConfiguration.Find();
        var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
        var world = PlayableDemoScenario.Create("行者", 12345, role, config);
        ExplorationIntelligence.Enable(world, config);
        return world;
    }

    private static void CommissionAndTrade()
    {
        var world = Opening();
        var actor = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        var center = ExplorationIntelligence.LocalCenter(world, actor) ?? throw new InvalidOperationException("Expected a normal town start");
        var target = ExplorationIntelligence.CommissionTarget(world, center.Id) ?? throw new InvalidOperationException("Missing commission");
        Require(ExplorationIntelligence.Known(world, actor.Id, target, IntelligenceField.Food) is null &&
            ExplorationIntelligence.Known(world, actor.Id, actor.HexPosition!.Value, IntelligenceField.Geography) is not null,
            "Initial sight failed to distinguish geography from unobserved food");

        var engine = new SimulationEngine(world);
        var request = ExplorationIntelligence.Intent(world, actor, DecisionSource.Player, ActionKind.AcceptExplorationCommission,
            center.Id, "intelligence");
        var acceptance = engine.ExecutePlayerActivity(request);
        Require(acceptance.Accepted, "Commission acceptance rejected: " + acceptance.Reason);
        engine.SetPlayerAutonomy(true);
        WorldState after = world;
        for (int step = 0; step < 96; step++)
        {
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value + 1800, autonomous: true);
            after = engine.Snapshot();
            if (after.ExplorationIntelligence!.Receipts.Any(receipt => receipt.Commission)) break;
            if (after.BoardBattle is { Phase: BoardBattlePhase.Active }) engine.Step(autonomous: true);
        }
        var receipt = after.ExplorationIntelligence!.Receipts.SingleOrDefault(item => item.Commission);
        if (receipt is null)
        {
            var trace = after.Time!.EventDecisions!.Traces.GetValueOrDefault(actor.Id);
            string choices = string.Join(" / ", trace?.Candidates.Select(item => $"{item.Kind}:{item.TargetId}:{item.Rejected}").Take(12) ?? []);
            var person = after.Characters.Single(candidate => candidate.Id == actor.Id);
            var budget = after.Time.Budgets.Single(item => item.ActorId == actor.Id);
            var queued = after.Time.EventDecisions.Ready.GetValueOrDefault(actor.Id);
            var delayed = after.Time.Deferred.Where(item => item.Intent.ActorId == actor.Id).Select(item => $"{item.Intent.Kind}/{item.DueAtSeconds}");
            throw new InvalidOperationException($"The autonomous commission did not complete at {engine.WorldTimeSeconds}: {trace?.Detail} {choices}; " +
                $"control={after.ControlledCharacterId} auto={after.PlayerAutoSchedule} position={person.HexPosition} tick={after.Clock.Tick} budget={budget} ready={queued} " +
                $"rest={person.Stamina?.Resting} board={after.BoardBattle?.Phase} last={engine.LastAdvance?.Reason} delayed={string.Join(',', delayed)}; " +
                string.Join(" / ", after.Events.Where(item => item.Detail.StartsWith(actor.Id + ":", StringComparison.Ordinal))
                    .TakeLast(14).Select(item => item.Kind + "=" + item.Detail)));
        }
        Require(after.Ledger.Count(entry => entry.ActionId == receipt.ActionId && entry.Reason == "IntelligenceReportReward" &&
            entry.From == center.OrganizationId && entry.To == actor.Id) == 1, "Report was not paid from the actual treasury");
        Require(after.ExplorationIntelligence.Centers.Where(pair => pair.Key != center.Id).All(pair =>
            !pair.Value.ContainsValue(receipt.ObservationId)), "A report was copied to another town");
        var reported = after.ExplorationIntelligence.Observations[receipt.ObservationId - 1];
        var field = reported.Field;

        for (int step = 0; step < 24; step++)
        {
            after = engine.Snapshot();
            foreach (var buyer in after.Characters.Where(person => person.Id != actor.Id && person.MonsterKind == MonsterKind.None &&
                         person.HexPosition == actor.HexPosition && person.Health > 0))
            {
                var quote = ExplorationIntelligence.Catalog(after, buyer, center.Id)
                    .SingleOrDefault(item => item.Version == receipt.ObservationId);
                if (quote is null || quote.AlreadyKnown || quote.Price <= 0) continue;
                Require(quote.PublicDetails is null && ExplorationIntelligence.Known(after, buyer.Id, target, field) is null,
                    "Another actor learned facts from the paid catalog preview");
                var buy = ExplorationIntelligence.PurchaseCandidate(after, buyer, DecisionSource.Npc, field,
                    "依本鎮任務中心目錄查詢此類情報。");
                if (buy is null || buy.ResourceId != quote.Version.ToString(CultureInfo.InvariantCulture)) continue;
                if (ActionValidator.Validate(after, buy) is not null) continue;
                engine.Submit(buy);
                engine.AdvanceTo(engine.WorldTimeSeconds!.Value + 600, autonomous: true);
                var purchased = engine.Snapshot();
                Require(ExplorationIntelligence.Known(purchased, buyer.Id, target, field)?.Id == quote.Version,
                    "A valid purchase did not grant the observed version");
                Require(purchased.Ledger.Count(row => row.ActionId == buy.Id && row.From == buyer.Id && row.To == center.OrganizationId &&
                    row.Quantity == quote.Price && row.Reason == "IntelligencePurchase") == 1, "Purchase was not charged exactly once");
                Require(ExplorationIntelligence.Validate(purchased, buyer, buy) is not null, "Duplicate purchase was allowed");
                var resale = buy with { Kind = ActionKind.ReportIntelligence, LimitPrice = receipt.Amount };
                Require(ExplorationIntelligence.Validate(purchased, buyer, resale) is not null, "Purchased report could be resold");
                var purchaser = purchased.Characters.Single(person => person.Id == buyer.Id);
                Require(ExplorationIntelligence.Travel(purchased, purchaser, DecisionSource.Npc, reported.Cell,
                    "沿已合法取得的路線前往調查地點。") is { } nextStep &&
                    ActionValidator.Validate(purchased, nextStep) is null, "The acquired observation had no usable route");
                Console.WriteLine($"INT_COMMISSION_PASS seed=12345 source={actor.Id} buyer={buyer.Id} center={center.Id} version={quote.Version} field={field} amount={reported.Amount} paid={quote.Price} reward={receipt.Amount}");
                return;
            }
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value + 600, autonomous: true);
        }
        throw new InvalidOperationException("Could not find a locally available ordinary buyer");
    }

    private static void PublicAccess()
    {
        var world = Opening();
        var player = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        var center = ExplorationIntelligence.LocalCenter(world, player)!;
        var offer = ExplorationIntelligence.Catalog(world, player, center.Id).First(item => item.Price == 0 && !item.AlreadyKnown);
        var fact = offer.PublicDetails!;
        var engine = new SimulationEngine(world);
        var buy = ExplorationIntelligence.Intent(world, player, DecisionSource.Player, ActionKind.AcquireIntelligence,
            center.Id, offer.Version.ToString(CultureInfo.InvariantCulture), 0);
        Require(!engine.ExecutePlayerActivity(buy with { LimitPrice = 1 }).Accepted, "An unconfirmed price was accepted");
        Require(engine.ExecutePlayerActivity(buy).Accepted, "Explicit free acquisition failed");
        var after = engine.Snapshot();
        Require(after.Ledger.All(row => row.ActionId != buy.Id || row.ResourceId != "spirit-stone") &&
            ExplorationIntelligence.Known(after, player.Id, fact.Cell, IntelligenceField.Geography)?.Id == fact.Id &&
            ExplorationIntelligence.Known(after, player.Id, fact.Cell, IntelligenceField.Food) is null &&
            after.ExplorationIntelligence!.Receipts.Count(receipt => receipt.ActionId == buy.Id && receipt.Amount == 0) == 1,
            "A free offer either charged money or granted the wrong fields");
        Require(!engine.ExecutePlayerActivity(buy).Accepted, "Replayed free acquisition was accepted");
    }

    private static void SnapshotAndPersistence()
    {
        var world = Opening();
        var actor = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        var engine = new SimulationEngine(world);
        var cell = actor.HexPosition!.Value;
        Require(engine.ExecutePlayerActivity(ExplorationIntelligence.Intent(world, actor, DecisionSource.Player,
            ActionKind.SurveyIntelligence, cell.ToString(), nameof(IntelligenceField.Food))).Accepted, "Local survey rejected");
        var observed = engine.Snapshot();
        var known = ExplorationIntelligence.Known(observed, actor.Id, cell, IntelligenceField.Food);
        Require(known is { Amount: 0, SmallGame: null } &&
            ExplorationIntelligence.Known(observed, actor.Id, cell, IntelligenceField.Wildlife) is null,
            "A negative food result discarded the distinction from an unobserved field");
        var detached = engine.Snapshot();
        detached.ExplorationIntelligence!.People.Clear();
        Require(ExplorationIntelligence.Known(engine.Snapshot(), actor.Id, cell, IntelligenceField.Food)?.Id == known!.Id,
            "Detached knowledge mutated the active simulation");
        Require(engine.ExecutePlayerActivity(ExplorationIntelligence.Intent(observed, actor, DecisionSource.Player,
            ActionKind.SurveyIntelligence, cell.ToString(), nameof(IntelligenceField.Wildlife))).Accepted, "Wildlife survey rejected");
        var surveyed = engine.Snapshot();
        Require(ExplorationIntelligence.Known(surveyed, actor.Id, cell, IntelligenceField.Wildlife) is
                { Amount: >= 0, SmallGame: >= 0 } &&
            ExplorationIntelligence.Known(surveyed, actor.Id, cell, IntelligenceField.Food)?.Id == known!.Id,
            "Wildlife survey should update only its own field");
        foreach (string extension in new[] { ".json", ".sqlite" })
        {
            string path = Path.Combine(Path.GetTempPath(), $"int-test-{Guid.NewGuid():N}{extension}");
            var store = WorldStores.ForPath(path);
            try
            {
                store.Save(path, surveyed);
                var restored = store.Load(path);
                Require(WorldCodec.Digest(surveyed) == WorldCodec.Digest(restored), "Intelligence changed through " + extension);
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
