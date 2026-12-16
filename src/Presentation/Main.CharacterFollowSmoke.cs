using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
	private void CharacterFollowSmokeTest()
	{
		try
		{
			CreateTimeWorld(); var w = engine.Snapshot(); w.PlayerAutoSchedule = false;
			w.Characters = w.Characters.Select(c => c.Id == w.ControlledCharacterId ? c with { Health = 70 } : c).ToList();
			engine = new(w); Render(); characterJournal.PopupCentered();
			SubmitTracked(new("journal-buy", "player", "market", "herb", 1, 0, DecisionSource.Player, ActionKind.Buy));
			if (!engine.Step().Single().Accepted) throw new InvalidOperationException("Buy rejected"); Render();
			if (!characterJournal.DisplayText.Contains("物品｜") || !characterJournal.DisplayText.Contains("Trade") || !characterJournal.DisplayText.Contains("行動｜")) throw new InvalidOperationException("Action/inventory journal missing");
			SubmitTracked(new("journal-rest", "player", "player", "stamina", 1, 0, DecisionSource.Player, ActionKind.Rest));
			if (!engine.Step().Single().Accepted) throw new InvalidOperationException("Rest rejected"); Render();
			if (!characterJournal.DisplayText.Contains("生命 70 → 80") || !characterJournal.DisplayText.Contains("AP 29 → 28")) throw new InvalidOperationException("State journal missing");
			string before = characterJournal.DisplayText; Render(); Render();
			if (characterJournal.DisplayText != before) throw new InvalidOperationException("Rendering duplicated records");
			characterJournal.Hide(); engine.Step(); Render();
			if (!characterJournal.DisplayText.Contains("生命 80 → 90")) throw new InvalidOperationException("Hidden window stopped recording");
			actors.Select(2); Render();
			if (!characterJournal.Title.EndsWith(engine.Snapshot().Characters.Single(c => c.Id == "player").Name)) throw new InvalidOperationException("Observation selector changed journal actor");
			engine.Step(); Render();
			SubmitTracked(new("journal-travel", "player", "grove", "travel", 1, 0, DecisionSource.Player, ActionKind.Travel));
			if (!engine.Step().Single().Accepted) throw new InvalidOperationException("Travel rejected"); Render();
			var canvas = hexMap.Canvas; canvas.Size = new(850,430); hexMap.Refresh(engine.Snapshot());
			var layers = hexMap.FindChildren("*","CheckBox",true,false).OfType<CheckBox>().ToDictionary(box => box.Text);
			foreach (string label in new[]{"地形","資源","怪物","領地","路線"}) layers[label].ButtonPressed = false;
			if (canvas.ShowTerrain || canvas.ShowResources || canvas.ShowMonsters || canvas.ShowControl || canvas.ShowRoutes)
				throw new InvalidOperationException("Map layers did not turn off");
			foreach (string label in new[]{"地形","資源","怪物","領地","路線"}) layers[label].ButtonPressed = true;
			if (!canvas.ShowTerrain || !canvas.ShowResources || !canvas.ShowMonsters || !canvas.ShowControl || !canvas.ShowRoutes)
				throw new InvalidOperationException("Map layers did not turn on");
			if (canvas.PlayerScreenPosition.DistanceTo(canvas.Size/2) > .1f) throw new InvalidOperationException("Camera does not center player");
			var destination = engine.Snapshot().HexMap!.Tiles.Single(t => t.PlaceId == "dungeon").Coord;
			hexMap.Select(destination);
			if (hexMap.Selection != destination || canvas.PlayerScreenPosition.DistanceTo(canvas.Size/2) > .1f) throw new InvalidOperationException("Selection changed follow target");
			using var click = new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Left,
				Position = canvas.PlayerScreenPosition };
			canvas._GuiInput(click);
			var current = engine.Snapshot();
			if (hexMap.Selection != HexNavigation.Position(current.HexMap!, current.Characters.Single(c => c.Id == current.ControlledCharacterId)))
				throw new InvalidOperationException("Map click at the followed character selected a different hex");
			for (int n=0; n<15 && engine.Snapshot().Scheduled.Count>0; n++) { engine.Step(); Render(); }
			if (engine.Snapshot().Characters.Single(c=>c.Id=="player").DemoLocationId!="grove" || canvas.PlayerScreenPosition.DistanceTo(canvas.Size/2)>.1f) throw new InvalidOperationException("Camera did not follow travel");
			string digest=WorldCodec.Digest(engine.Snapshot()); Render();
			if (WorldCodec.Digest(engine.Snapshot())!=digest) throw new InvalidOperationException("Journal or camera changed simulation");
			VerifyJournalHistoryRefresh();
			VerifyJournalFullPageRefresh();
			CreateTimeWorld();
			if (characterJournal.DisplayText.Contains("journal-buy") || characterJournal.DisplayText.Contains("生命 70 → 80")) throw new InvalidOperationException("New world retained old journal");
			GD.Print("CHARACTER_FOLLOW_UI_SMOKE_PASS: follow travel, selection independence, action/item/state journal, no duplicates, hidden recording, actor authority, reset, read-only");
			GetTree().Quit();
		}
		catch (Exception e) { GD.PrintErr("CHARACTER_FOLLOW_UI_SMOKE_FAIL: " + e); GetTree().Quit(1); }
	}

	private void VerifyJournalHistoryRefresh()
	{
		var history = engine.Snapshot();
		string actor = history.ControlledCharacterId;
		string other = history.Characters.First(person => person.Id != actor).Id;
		const int historySize = 120000;
		for (int index = 0; index < historySize; index++)
		{
			history.Events.Add(new(history.NextSequence++, 0, "history-fixture", "Historical", actor + ":old-fixture"));
			history.Ledger.Add(new(history.NextSequence++, 0, "history-fixture", "$genesis", actor, "herb", 1, "old-fixture"));
			history.Time!.Charges.Add(new("old-charge", other, 0, 0, 1));
		}
		history.Time!.Charges.Add(new("initial-personal-charge", actor, 0, 0, 1));
		history.Events.Reverse();
		history.Ledger.Reverse();
		var identity = new object();
		characterJournal.Observe(history, identity);
		if (characterJournal.DisplayText.Contains("old-fixture")) throw new InvalidOperationException("Historical state was replayed on opening");

		history.Events.Add(new(history.NextSequence++, history.Clock.Tick, "unrelated-action", "ForeignMarker", other));
		history.Events.Add(new(history.NextSequence++, history.Clock.Tick, "initial-personal-charge", "InitialChargeSettled", "settled"));
		history.Time.Charges.Add(new("new-personal-charge", actor, history.Clock.Tick, 0, 1));
		history.Events.Add(new(history.NextSequence++, history.Clock.Tick, "new-personal-charge", "NewChargeSettled", "settled"));
		history.Events.Add(new(history.NextSequence++, history.Clock.Tick, "own-history-probe", "FirstMarker", actor));
		history.Ledger.Add(new(history.NextSequence++, history.Clock.Tick, "own-history-probe", "$genesis", actor, "herb", 1, "follow-window-probe"));
		history.Events.Add(new(history.NextSequence++, history.Clock.Tick, "own-history-probe", "SecondMarker", actor));
		characterJournal.Observe(history, identity);
		string expected = characterJournal.DisplayText;
		int first = expected.IndexOf("FirstMarker", StringComparison.Ordinal);
		if (first < 0 || expected.IndexOf("SecondMarker", StringComparison.Ordinal) <= first ||
			!expected.Contains("InitialChargeSettled") || !expected.Contains("NewChargeSettled") ||
			!expected.Contains("follow-window-probe") || expected.Contains("ForeignMarker") || expected.Contains("old-fixture"))
			throw new InvalidOperationException("Ordered personal events or ledger entries were lost");

		const int repetitions = 24;
		var stopwatch = System.Diagnostics.Stopwatch.StartNew();
		for (int index = 0; index < repetitions; index++) characterJournal.Observe(history, identity);
		stopwatch.Stop();
		if (characterJournal.DisplayText != expected) throw new InvalidOperationException("Unchanged refresh duplicated history");
		history.Events.RemoveAt(0);
		history.Events.Add(new(history.NextSequence++, history.Clock.Tick, "own-history-probe", "AfterPruneMarker", actor));
		characterJournal.Observe(history, identity);
		if (!characterJournal.DisplayText.StartsWith(expected, StringComparison.Ordinal) ||
			!characterJournal.DisplayText.EndsWith("AfterPruneMarker｜" + actor, StringComparison.Ordinal))
			throw new InvalidOperationException("Pruning and appending caused a missed or repeated event");
		GD.Print(FormattableString.Invariant($"CHARACTER_JOURNAL_HISTORY_REFRESH_PASS historical_rows={historySize * 2} charges={history.Time.Charges.Count} refreshes={repetitions} ms={stopwatch.Elapsed.TotalMilliseconds:F2}"));
	}

	private void VerifyJournalFullPageRefresh()
	{
		var world = engine.Snapshot();
		string actor = world.ControlledCharacterId;
		var session = new object();
		characterJournal.Observe(world, session);
		for (int index = 0; index <= 310; index++)
			world.Events.Add(new(world.NextSequence++, world.Clock.Tick, $"ai:{actor}:page:{index}", "JournalPage",
				$"page-{index:D3} Resident action detail."));
		characterJournal.Observe(world, session);
		string expected = characterJournal.DisplayText;
		if (expected.Count(character => character == '\n') != 299 || expected.Contains("page-010") ||
			!expected.Contains("page-011") || !expected.Contains("page-310"))
			throw new InvalidOperationException("The character journal did not retain the most recent 300 visible entries");

		const int repetitions = 120;
		long before = GC.GetAllocatedBytesForCurrentThread();
		long start = System.Diagnostics.Stopwatch.GetTimestamp();
		for (int index = 0; index < repetitions; index++) characterJournal.Observe(world, session);
		double elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
		long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
		if (characterJournal.DisplayText != expected)
			throw new InvalidOperationException("Unchanged refresh altered the complete journal page");
		GD.Print(FormattableString.Invariant($"CHARACTER_JOURNAL_PAGE_PASS rows=300 refreshes={repetitions} bytes={allocated} ms={elapsed:F2}"));
	}
}
