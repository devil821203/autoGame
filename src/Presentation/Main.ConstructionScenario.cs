using Cultivation.Domain;
using Cultivation.Persistence;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private void VerifyConstructionCountdown(WorldState original, ActionIntent intent)
    {
        var probe = new SimulationEngine(original);
        probe.Submit(intent);
        probe.AdvanceTo(probe.WorldTimeSeconds!.Value);
        var started = probe.Snapshot();
        var task = started.Scheduled.Single(item => item.Intent.Id == intent.Id);
        var status = (Label)siteScene.FindChild("ConstructionStatus", true, false);
        string digest = WorldCodec.Digest(started);
        siteScene.Refresh(started);
        if (!status.Text.StartsWith("施工中｜預定剩餘 ", StringComparison.Ordinal) || WorldCodec.Digest(started) != digest)
            throw new InvalidOperationException("The scheduled construction countdown was missing or affected the world.");
        string initial = status.Text;
        long duration = task.DueAtSeconds is { } deadline
            ? deadline - probe.WorldTimeSeconds.Value
            : (task.DueTick - started.Clock.Tick) * DiscreteTime.SecondsPerStep(started);
        probe.AdvanceTo(probe.WorldTimeSeconds.Value + duration / 2);
        siteScene.Refresh(probe.Snapshot());
        if (!status.Text.StartsWith("施工中｜預定剩餘 ", StringComparison.Ordinal) || status.Text == initial)
            throw new InvalidOperationException("The countdown did not refresh as construction advanced.");
        GD.Print("CONSTRUCTION_COUNTDOWN_PASS real_schedule=true refresh=true unchanged_world=true");
    }

    private List<double>? renderSamples;
    private List<double>? renderSnapshotSamples;

    private WorldState RenderSnapshot()
    {
        if (renderSnapshotSamples is not { } samples) return engine.Snapshot();
        ulong start = Time.GetTicksUsec();
        var snapshot = engine.Snapshot();
        samples.Add((Time.GetTicksUsec() - start) / 1000d);
        return snapshot;
    }

    private async void OpenConstructionScenario(bool smoke)
    {
        try
        {
            if (smoke)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                playableDemoMenu?.Hide();
            }
            var world = LifeEventScenario.Create();
            var map = world.HexMap!;
            var site = map.Sites.First(s => s.OrganizationId == "sect");
            var tile = map.Tiles.First(t => t.LocalOrganizationId == "sect" && HexNavigation.Passable(t) &&
                !map.Buildings.Any(b => b.Coord == t.Coord));
            var config = GameConfiguration.Find();
            var definition = config.Read<BuildingDefinition>("buildings/w8-construction-test.json");
            foreach (var item in config.Read<List<ItemDefinition>>("settlements/items.json"))
                if (definition.Materials!.ContainsKey(item.Id) && !world.Items.Any(existing => existing.Id == item.Id))
                    world.Items.Add(item);
            foreach (var (resource, count) in definition.Materials!)
                world.Ledger.Add(new(world.NextSequence++, 0, "w8-ui-materials", "$genesis", "sect", resource, count, "Genesis"));
            map.BuildingDefinitions.Add(definition);
            world.Time!.Costs[ActionKind.ConstructBuilding] = checked((int)definition.Ticks);
            int player = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            world.Characters[player] = world.Characters[player] with { HexPosition = site.Anchor, DemoLocationId = "sect" };
            var entrance = new LocalCell(0, 0);
            var planner = new LocalConstruction(site.Id, [entrance, new(1, 0), new(2, 0)], entrance);
            var blueprint = new LocalBlueprint("w8-ui-workshop", definition.Id, tile.Coord, new(1, 0), [new(2, 0)]);
            engine = new SimulationEngine(world);
            engine.SaveLocalConstruction(planner.Snapshot());
            pump = new(engine, TimeSpan.FromMilliseconds(250), autonomous: true);
            paused = true;
            developer.ResetHistory();
            actors.Clear();
            foreach (var actor in world.Characters) actors.AddItem(actor.Name);
            siteScene.BindConstruction(site.Id, planner, [blueprint]);
            string before = WorldCodec.Digest(engine.Snapshot());
            if (!siteScene.Enter(site.Id)) throw new InvalidOperationException("Cannot enter the construction scenario.");
            var tabs = (TabContainer)siteScene.GetParent();
            tabs.CurrentTab = tabs.GetTabIdxFromControl(siteScene);
            Render();
            if (!smoke) return;
            if (WorldCodec.Digest(engine.Snapshot()) != before)
                throw new InvalidOperationException("Blueprint preview changed the world.");
            var previewStatus = (Label)siteScene.FindChild("ConstructionStatus", true, false);
            if (!previewStatus.Text.Contains("工期 " + GameTimeDisplay.Duration(world, definition.Ticks), StringComparison.Ordinal))
                throw new InvalidOperationException("Blueprint preview did not show the configured construction duration.");
            if (!siteScene.PublishSelectedBlueprint(definition.Ticks) ||
                siteScene.PublishSelectedBlueprint(definition.Ticks) ||
                engine.Snapshot().HexMap!.ConstructionOffers?.Count != 1)
                throw new InvalidOperationException("The scene did not publish exactly one construction offer.");
            var beforeSubmit = engine.Snapshot();
            ActionIntent? requestedConstruction = null;
            void CaptureRequest(ActionIntent intent) => requestedConstruction = intent;
            siteScene.ConstructionRequested += CaptureRequest;
            try { siteScene.SubmitBlueprint(); }
            finally { siteScene.ConstructionRequested -= CaptureRequest; }
            if (requestedConstruction is null) throw new InvalidOperationException("No request from the selected blueprint.");
            VerifyConstructionCountdown(beforeSubmit, requestedConstruction);
            var after = engine.Snapshot();
            if (after.Scheduled.SingleOrDefault(t => t.Intent.Id == blueprint.Id)?.DueAtSeconds is { } due)
                engine.AdvanceTo(due);
            Render();
            after = engine.Snapshot();
            if ((!planner.CanUse(after, blueprint.Id) &&
                 !new LocalConstruction(after, after.HexMap!.LocalSites!.Single()).CanUse(after, blueprint.Id)) ||
                after.HexMap!.ConstructionOffers?.Count != 0 ||
                after.Ledger.Count(entry => entry.ActionId == blueprint.Id && entry.Reason == "BuildingConsumed") != definition.Materials.Count + 1)
                throw new InvalidOperationException("The scene did not submit or show completed construction.");
            if (DisplayServer.GetName() != "headless")
            {
                var previewViewport = new SubViewport { Size=new(60,20), RenderTargetUpdateMode=SubViewport.UpdateMode.Always };
                AddChild(previewViewport);
                var scaffold = new CourtyardPlacementGrid { Size=new(60,20) };
                previewViewport.AddChild(scaffold);
                var cell = new LocalCell(1,0);
                var roomEntry = new LocalCell(2,0);
                var visualRoom = new LocalBlueprint("visual-room", blueprint.DefinitionId, blueprint.Worksite, roomEntry, [cell, roomEntry]);
                scaffold.Bind(new("visual-check",new(0,0),[new(0,0),cell,roomEntry],[]));
                async Task<byte[]> Pixels(BuildingStatus status,long tick)
                {
                    scaffold.UpdateOccupancy([(visualRoom,status)],[],tick);
                    await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
                    using var image=previewViewport.GetTexture().GetImage();
                    using var area=image.GetRegion(new Rect2I(20,0,19,19));
                    return area.GetData();
                }
                var working=await Pixels(BuildingStatus.Constructing,0);
                var advancing=await Pixels(BuildingStatus.Constructing,2);
                var halted=await Pixels(BuildingStatus.Suspended,2);
                var finished=await Pixels(BuildingStatus.Complete,2);
                if (working.SequenceEqual(advancing) || halted.SequenceEqual(advancing) || halted.SequenceEqual(finished) ||
                    !halted.SequenceEqual(await Pixels(BuildingStatus.Suspended,3)) || finished.SequenceEqual(await Pixels(BuildingStatus.Cancelled,2)))
                    throw new InvalidOperationException("Construction scaffold status or animation mismatch");
                GD.Print("D09_SCAFFOLD_PASS active, suspended, completed, cancelled");
                string constructionDigest = WorldCodec.Digest(engine.Snapshot());
                scaffold.SetBuildingLayers(false,true);
                var floorWithWalls = await Pixels(BuildingStatus.Complete,2);
                scaffold.SetBuildingLayers(false,false);
                var floor = await Pixels(BuildingStatus.Complete,2);
                scaffold.SetBuildingLayers(true,true);
                if (finished.SequenceEqual(floorWithWalls) || floorWithWalls.SequenceEqual(floor) ||
                    !finished.SequenceEqual(await Pixels(BuildingStatus.Complete,2)) ||
                    constructionDigest != WorldCodec.Digest(engine.Snapshot()))
                    throw new InvalidOperationException("Building view layers update failed");
                GD.Print("D09_BUILDING_LAYERS_PASS roof=true walls=true interior=true unchanged_world=true");
                previewViewport.QueueFree();
            }
            GD.Print("W8_CONSTRUCTION_UI_SMOKE_PASS: preview, publish once, submit, materials and completion");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr("W8_CONSTRUCTION_UI_FAIL: " + error);
            if (smoke) GetTree().Quit(1);
        }
    }

    private async void CompareVisibleConstruction()
    {
        try
        {
            OpenConstructionScenario(false);
            var checkpoint = engine.Snapshot();
            if (siteScene.ActiveSiteId is null) throw new InvalidOperationException("Construction scene is not visible.");
            var offscreen = new SimulationEngine(checkpoint);
            ActionIntent? selected = null;
            siteScene.ConstructionRequested += Capture;
            try { siteScene.SubmitBlueprint(); }
            finally { siteScene.ConstructionRequested -= Capture; }
            if (selected is null) throw new InvalidOperationException("No visible construction command.");
            var result = offscreen.ExecutePlayerActivity(selected);
            var visible = engine.Snapshot();
            if (!result.Accepted || visible.HexMap!.LocalSites?.SingleOrDefault() is not { } layout)
                throw new InvalidOperationException("The visible blueprint was not persisted.");
            offscreen.SaveLocalConstruction(layout);
            Render();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (WorldCodec.Digest(engine.Snapshot()) != WorldCodec.Digest(offscreen.Snapshot()))
                throw new InvalidOperationException("Visible and offscreen construction diverged.");
            GD.Print("W9_VISIBLE_SMOKE_PASS: visible and offscreen blueprint execution produce the same world");
            GetTree().Quit();

            void Capture(ActionIntent intent) => selected = intent;
        }
        catch (Exception error)
        {
            GD.PrintErr("W9_VISIBLE_SMOKE_FAIL: " + error);
            GetTree().Quit(1);
        }
    }

    private async void MeasureRunningConstruction()
    {
        try
        {
            if (DisplayServer.GetName() == "headless")
                throw new InvalidOperationException("Running FPS requires a rendering display driver.");
            const string fixtureFlag = "--w9-render-fixture=";
            string? fixture = OS.GetCmdlineUserArgs().SingleOrDefault(arg => arg.StartsWith(fixtureFlag, StringComparison.Ordinal));
            if (fixture is null) OpenConstructionScenario(false);
            else
            {
                var loaded = new SqliteWorldStore().Load(fixture[fixtureFlag.Length..]);
                engine = new SimulationEngine(loaded);
                paused = true;
                var tabs = (TabContainer)hexMap.GetParent();
                tabs.CurrentTab = tabs.GetTabIdxFromControl(hexMap);
                Render();
            }
            var initial = engine.Snapshot();
            if (fixture is null && siteScene.ActiveSiteId is null) throw new InvalidOperationException("Construction scene is not visible.");
            // Spread simulation work over the same frame window as the paused rendering sample.
            const int sampleFrames = 360;
            const int scheduledSteps = 5;
            var frameMs = new List<double>(sampleFrames);
            var simulationMs = new List<double>(scheduledSteps);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var refreshMs = renderSamples = [];
            var snapshotMs = renderSnapshotSamples = [];
            ulong previous = Time.GetTicksUsec();
            for (int frame = 1; frame <= sampleFrames; frame++)
            {
                if (frame % (sampleFrames / scheduledSteps) == 0)
                {
                    ulong start = Time.GetTicksUsec();
                    engine.Step(autonomous: true);
                    simulationMs.Add((Time.GetTicksUsec() - start) / 1000d);
                }
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                ulong now = Time.GetTicksUsec();
                frameMs.Add((now - previous) / 1000d);
                previous = now;
            }
            renderSamples = null;
            renderSnapshotSamples = null;
            var final = engine.Snapshot();
            WorldIntegrity.Validate(final);
            if (final.Clock.Tick <= initial.Clock.Tick ||
                final.Time!.DiscreteEvents!.ConsumedEventIds.Count <= initial.Time!.DiscreteEvents!.ConsumedEventIds.Count)
                throw new InvalidOperationException("The simulation did not advance during rendering.");
            if (fixture is not null && final.Events.Count(e => e.Kind == "EcologyMigrated") != 1)
                throw new InvalidOperationException("The rendered fixture did not settle its migration exactly once.");
            double[] ordered = frameMs.Order().ToArray();
            int p95 = (int)Math.Ceiling(ordered.Length * 0.95) - 1;
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            GD.Print("W9_RUNNING_FPS_PASS " + System.Text.Json.JsonSerializer.Serialize(new
            {
                Window = GetWindow().Size.ToString(),
                Frames = frameMs.Count,
                Steps = simulationMs.Count,
                Ticks = final.Clock.Tick - initial.Clock.Tick,
                Events = final.Time.DiscreteEvents.ConsumedEventIds.Count - initial.Time.DiscreteEvents.ConsumedEventIds.Count,
                Npcs = initial.Characters.Count(actor => actor.Id != initial.ControlledCharacterId && actor.MonsterKind == MonsterKind.None),
                Cells = initial.HexMap!.Tiles.Count,
                Seed = initial.HexMap.Regional?.Seed,
                AverageFps = 1000 / frameMs.Average(),
                LowOnePercentFps = 1000 / ordered.TakeLast((int)Math.Ceiling(ordered.Length / 100d)).Average(),
                WorkingSetMiB = process.WorkingSet64 / 1048576d,
                P95FrameMs = ordered[p95],
                MaximumFrameMs = ordered[^1],
                MeanStepMs = simulationMs.Average(),
                MaximumStepMs = simulationMs.Max(),
                RefreshCalls = refreshMs.Count,
                RefreshMs = refreshMs.Sum(),
                ExplicitSnapshotCalls = snapshotMs.Count,
                ExplicitSnapshotMs = snapshotMs.Sum()
            }));
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr("W9_RUNNING_FPS_FAIL: " + error);
            GetTree().Quit(1);
        }
    }
}
