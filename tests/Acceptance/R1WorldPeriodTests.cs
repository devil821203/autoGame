using Cultivation.Domain;
using Cultivation.Simulation;

internal static class R1WorldPeriodTests
{
    internal static IEnumerable<(string Name, Action Body)> Cases =>
    [
        ("R1 independent same-second phases survive budget interruption", VerifyPhases),
        ("R1 independent daily events resume from a blocked snapshot without compatibility ticks", VerifyDayResume),
        ("R1 settlement daily boundary posts consumption once across a snapshot", VerifySettlementDay),
        ("R1 validation requires one current event at each exact period, invitation and release deadline", VerifyExactDeadlines)
    ];

    private static void VerifyPhases()
    {
        var state = new DiscreteEventState
        {
            IndependentWorldEvents = true,
            Rules = new("Seconds", 50, 3)
        };
        SimulationEventKind[] expected =
        [
            SimulationEventKind.CalendarDay, SimulationEventKind.MissionExpiry, SimulationEventKind.ResourceRegeneration,
            SimulationEventKind.LifeWork, SimulationEventKind.SettlementSettlement, SimulationEventKind.ProcurementPurchase,
            SimulationEventKind.ProcurementReview, SimulationEventKind.MemberReview, SimulationEventKind.SectPublication,
            SimulationEventKind.SectPayroll, SimulationEventKind.DecisionRetry, SimulationEventKind.DecisionDrain
        ];
        var scheduler = new EventScheduler(state);
        foreach (var kind in expected.Reverse()) scheduler.Schedule(17, kind, kind.ToString());
        var actual = new List<SimulationEventKind>();
        var first = scheduler.AdvanceTo(18, item => actual.Add(item.Kind));
        Check(first.Reason == AdvanceStopReason.SameTimeBudget && first.WorldTime == 17 && actual.Count == 3,
            "Same-second budget did not preserve remaining work");
        while (actual.Count < expected.Length)
        {
            int previousCount = actual.Count;
            new EventScheduler(state).AdvanceTo(18, item => actual.Add(item.Kind));
            Check(actual.Count > previousCount, "Restored queue made no progress");
        }
        Check(actual.SequenceEqual(expected) && state.ConsumedEventIds.Count == expected.Length && state.Pending.Count == 0,
            "Same-second ordering changed or work executed twice");
    }

    private static void VerifyDayResume()
    {
        var world = LifeEventScenario.Create();
        long step = DiscreteTime.SecondsPerStep(world);
        long day = checked(world.Time!.Rules.TicksPerDay * step);
        var engine = new SimulationEngine(world);
        engine.ScheduleWorldSignal(day, "r1-day-stop", "same-day checkpoint", blocking: true);
        var stop = engine.AdvanceTo(day + step);
        var checkpoint = engine.Snapshot();
        var events = checkpoint.Time!.DiscreteEvents!;
        Check(stop.Reason == AdvanceStopReason.ImportantEvent && stop.WorldTime == day &&
            checkpoint.Events.Count(e => e.Kind == "DayStarted") == 1 &&
            events.Pending.Any(e => e.Kind == SimulationEventKind.SettlementSettlement && e.DueAt == day),
            "Day boundary or pending settlement was lost on the important stop");
        var restored = new SimulationEngine(WorldCodec.Clone(checkpoint));
        engine.AdvanceTo(day + step);
        restored.AdvanceTo(day + step);
        var finished = restored.Snapshot();
        Check(WorldCodec.Digest(engine.Snapshot()) == WorldCodec.Digest(finished), "Day continuation diverged");
        Check(finished.Events.Count(e => e.Kind == "DayStarted") == 1 &&
            finished.Time!.DiscreteEvents!.PeriodicDeadlines["$settlement-day"] == 2 * day &&
            !finished.Time.DiscreteEvents.Pending.Any(e => e.Kind == SimulationEventKind.CompatibilityStep),
            "Independent day duplicated, failed to reschedule, or queued a compatibility step");
    }

    private static void Check(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }

    private static void VerifyExactDeadlines()
    {
        var world = LifeEventScenario.Create();
        var state = world.Time!.DiscreteEvents!;
        var queue = new EventScheduler(state);
        long due = state.PeriodicDeadlines["$calendar-day"];
        world.PartyInvitations.Add(new("r1-invite", "player", "npc:00", 2) { ExpiresAtSeconds = due });
        state.BattleReleaseDeadlines.Add("npc:00", due);

        const string invitation = "$party-expiry:r1-invite", release = "$battle-release:npc:00";
        queue.Schedule(due, SimulationEventKind.PartyExpiry, invitation, detail: "r1-invite");
        queue.Cancel(invitation);
        queue.Schedule(due + 1, SimulationEventKind.PartyExpiry, invitation, detail: "r1-invite");
        queue.Schedule(due, SimulationEventKind.BattleRelease, release, "npc:00");
        ExpectInvalid("Party invitation requires one exact expiry event");
        queue.Schedule(due, SimulationEventKind.PartyExpiry, invitation, detail: "r1-invite");
        WorldPeriodEvents.Validate(world);

        // Releases match actor and deadline, even when two correlation IDs differ.
        string duplicate = release + ":duplicate";
        queue.Schedule(due, SimulationEventKind.BattleRelease, duplicate, "npc:00");
        ExpectInvalid("Battle release deadline/event mismatch");
        queue.Cancel(duplicate);
        WorldPeriodEvents.Validate(world);

        queue.Schedule(due, SimulationEventKind.CalendarDay, "$calendar-day");
        ExpectInvalid("World period deadline/event mismatch");
        queue.Cancel("$calendar-day");
        ExpectInvalid("World period deadline/event mismatch");
        queue.Schedule(due, SimulationEventKind.CalendarDay, "$calendar-day");
        WorldPeriodEvents.Validate(world);

        void ExpectInvalid(string message)
        {
            try { WorldPeriodEvents.Validate(world); }
            catch (InvalidDataException error) when (error.Message.Contains(message, StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException("Expected validation error: " + message);
        }
    }

    private static void VerifySettlementDay()
    {
        var world = TestScenarioCatalog.Create("settlement");
        DiscreteTime.EnableFresh(world);
        ActionLifecycle.EnableFresh(world);
        var time = world.Time!;
        time.IndependentLifeEvents = true;
        time.IndependentScheduledEvents = true;
        time.IndependentRecoveryEvents = true;
        time.IndependentMissionExpiryEvents = true;
        time.IndependentSocialExpiryEvents = true;
        ResourceEvents.EnableFresh(world);
        PayrollEvents.EnableFresh(world);
        MissionExpiryEvents.Sync(world, new EventScheduler(time.DiscreteEvents!));
        WorldPeriodEvents.EnableFresh(world);
        var engine = new SimulationEngine(world);
        long day = checked(time.Rules.TicksPerDay * DiscreteTime.SecondsPerStep(world));
        engine.AdvanceTo(day - 1);
        var before = engine.Snapshot();
        Check(before.SettlementConsumption.Count == 0, "Settlement posted before the daily deadline");
        var restored = new SimulationEngine(WorldCodec.Clone(before));
        engine.AdvanceTo(day);
        restored.AdvanceTo(day);
        var atBoundary = restored.Snapshot();
        int expected = world.Settlements.Count * world.SettlementDailyEconomy!.Consumption.Count;
        Check(expected > 0 && atBoundary.SettlementConsumption.Count == expected &&
            atBoundary.SettlementConsumption.Select(r => r.Id).Distinct().Count() == expected,
            "Settlement daily consumption was duplicated or skipped");
        Check(WorldCodec.Digest(engine.Snapshot()) == WorldCodec.Digest(atBoundary), "Settlement replay diverged");
        restored.AdvanceTo(day);
        Check(restored.Snapshot().SettlementConsumption.Count == expected, "Repeated advance reposted consumption");
    }
}
