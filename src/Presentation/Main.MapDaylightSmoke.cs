using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private async void VerifyMapDaylight()
    {
        try
        {
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).First();
            var sample=PlayableDemoScenario.Create("日夜驗收",73420,role);
            var viewport=new SubViewport { Size=new(900,480), RenderTargetUpdateMode=SubViewport.UpdateMode.Always };
            AddChild(viewport);
            var canvas=new HexMapCanvas { Size=viewport.Size, ShowRoutes=false, ShowControl=false };
            viewport.AddChild(canvas);
            var map=sample.HexMap!;
            var player=sample.Characters.Single(c=>c.Id==sample.ControlledCharacterId);
            var at=HexNavigation.Position(map,player);
            var visible = new HashSet<HexCoord> { at };
            var waterInspector = new HexMapPanel { ReadWorld = () => sample, ReadKnownCells = _ => visible };
            AddChild(waterInspector);
            bool ShowsTerrainInfo(string value) => waterInspector.FindChildren("*", "Label", recursive: true, owned: false)
                .OfType<Label>().Any(label => label.Text.Contains(value));
            string waterDigest = WorldCodec.Digest(sample);
            waterInspector.Select(at);
            if (!ShowsTerrainInfo("淡水：") || !ShowsTerrainInfo("地區危險度："))
                throw new InvalidOperationException("Visible tile omitted freshwater or danger");
            var previewCell = at.Neighbors().First(cell => HexNavigation.Path(map, at, cell)?.Count == 1);
            visible.Add(previewCell);
            waterInspector.Select(previewCell);
            if (!ShowsTerrainInfo("旅行：預計") || !ShowsTerrainInfo(" AP") || !ShowsTerrainInfo("體力 "))
                throw new InvalidOperationException("Visible route omitted its execution costs");
            waterInspector.Select(map.Tiles.First(tile => tile.Coord.DistanceTo(at) > 2).Coord);
            if (ShowsTerrainInfo("淡水：") || ShowsTerrainInfo("地區危險度：") || ShowsTerrainInfo("旅行：預計") ||
                WorldCodec.Digest(sample) != waterDigest)
                throw new InvalidOperationException("Terrain details disclosed hidden information or changed the world");
            waterInspector.QueueFree();
            GD.Print("MAP_FRESHWATER_PASS observed=true unknown_hidden=true readonly=true");
            GD.Print("MAP_DANGER_PASS observed=true unknown_hidden=true readonly=true");
            GD.Print("MAP_TRAVEL_ESTIMATE_PASS observed=true ap=true stamina=true unknown_hidden=true");
            await VerifySpiritFieldOverlay(sample);
            VerifyHuntMapEntry(sample);
            VerifyShoreForageMapEntry(sample);
            VerifyTravelWeightEntry(sample);
            VerifyTravelRationsEntry(sample);
            canvas.KnownCells=new HashSet<HexCoord>{at};
            await VerifyMapAvatarPause(canvas, sample, at);
            VerifyMapAvatarCatchup(canvas, sample, at);
            await VerifyMapAvatarFallback(viewport, canvas, sample);
            await VerifyMapAccessoryLayers(viewport, canvas, sample);
            foreach (string appearance in new[] { "wanderer_male", "wanderer_female" })
            {
                var activitySample = WorldCodec.Clone(sample);
                int appearanceIndex = activitySample.Characters.FindIndex(a => a.Id == sample.ControlledCharacterId);
                activitySample.Characters[appearanceIndex] = activitySample.Characters[appearanceIndex] with { DemoAppearanceId = appearance };
                await VerifyMapRest(viewport, canvas, activitySample);
                await VerifyMapMealPose(canvas, activitySample, at);
            }
            canvas.Refresh(sample, null);
            VerifyMapActivityPoses(canvas, sample);
            await VerifyMapDeliveryPose(canvas, sample);
            await VerifyMapDeliveryPose(canvas, sample, "wanderer_female");
            async Task<(Color Visible,Color Fog)> RenderAt(WorldState frame)
            {
                canvas.Refresh(frame,null);
                await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
                using var image=viewport.GetTexture().GetImage();
                var center=(Vector2I)canvas.PlayerScreenPosition;
                return (image.GetPixel(center.X+13,center.Y+8),image.GetPixel(center.X+45,center.Y+8));
            }
            long daySeconds=sample.Time!.ActionDriven!.MinutesPerDay!.Value*60L;
            async Task<byte[]> AvatarPixels()
            {
                await RenderAt(sample);
                using var image = viewport.GetTexture().GetImage();
                var center = (Vector2I)canvas.PlayerScreenPosition;
                using var patch = image.GetRegion(new Rect2I(center.X - 22, center.Y - 22, 44, 44));
                return patch.GetData();
            }
            var idle = await AvatarPixels();
            var meditation = new ActionIntent("visible-meditation", player.Id, player.Id, "qi", 1, 0,
                DecisionSource.Player, ActionKind.MeditateQi);
            var training = new MortalTrainingWork(meditation, sample.Clock.Tick + 1);
            sample.MortalTrainingWork.Add(training);
            if (idle.SequenceEqual(await AvatarPixels())) throw new InvalidOperationException("Active meditation missing from map");
            sample.MortalTrainingWork.Remove(training);
            var other = sample.Characters.First(character => character.Id != player.Id);
            sample.MortalTrainingWork.Add(training with { Intent = meditation with { ActorId = other.Id } });
            if (!idle.SequenceEqual(await AvatarPixels())) throw new InvalidOperationException("Other actor's meditation marked the player");
            sample.MortalTrainingWork.Clear();
            if (!idle.SequenceEqual(await AvatarPixels())) throw new InvalidOperationException("Completed meditation remained visible");
            GD.Print("MAP_TRAINING_AURA_PASS active=true other=false completed=false");
            var trainingEngine = new SimulationEngine(sample);
            trainingEngine.Submit(meditation);
            var accepted = trainingEngine.AdvanceTo(trainingEngine.WorldTimeSeconds!.Value);
            var running = trainingEngine.Snapshot();
            var work = running.MortalTrainingWork.SingleOrDefault(item => item.Intent.Id == meditation.Id)
                ?? throw new InvalidOperationException("Meditation did not start: " + accepted);
            var original = sample;
            sample = WorldCodec.Deserialize(WorldCodec.Serialize(running));
            if (idle.SequenceEqual(await AvatarPixels()) ||
                canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar").Animation.ToString() != "activity_cultivate")
                throw new InvalidOperationException("Restored running meditation is missing its map pose");
            foreach (string appearance in new[] { "wanderer_male", "wanderer_female" })
            {
                var meditationSample = WorldCodec.Clone(sample);
                int appearanceIndex = meditationSample.Characters.FindIndex(a => a.Id == sample.ControlledCharacterId);
                meditationSample.Characters[appearanceIndex] =
                    meditationSample.Characters[appearanceIndex] with { DemoAppearanceId = appearance };
                string digest = WorldCodec.Digest(meditationSample);
                canvas.SetWorldPaused(true);
                canvas.Refresh(meditationSample, null);
                var sprite = canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar");
                VerifyPairedActivityFrames(sprite, "cultivate", appearance);
                await VerifyMapWorkCycle(canvas, sprite, "activity_cultivate");
                if (WorldCodec.Digest(meditationSample) != digest)
                    throw new InvalidOperationException("The meditation cycle modified the restored work");
                GD.Print($"MAP_MEDITATION_CYCLE_PASS appearance={appearance} frames=2 restored=true unchanged_world=true");
            }
            canvas.Refresh(sample, null);
            canvas.SetWorldPaused(false);
            using (var capture = viewport.GetTexture().GetImage())
            {
                var path = ProjectSettings.GlobalizePath("user://restored-training.png");
                if (capture.SavePng(path) != Error.Ok) throw new IOException("Unable to save restored meditation screenshot");
            }
            var resumed = new SimulationEngine(sample);
            resumed.AdvanceTo(work.DueAtSeconds!.Value);
            sample = resumed.Snapshot();
            if (sample.MortalTrainingWork.Any(item => item.Intent.Id == meditation.Id))
                throw new InvalidOperationException("Restored meditation did not settle");
            var completed = await AvatarPixels();
            var dueContext = sample;
            sample = WorldCodec.Clone(dueContext);
            sample.MortalTrainingWork.Add(work);
            if (completed.SequenceEqual(await AvatarPixels())) throw new InvalidOperationException("Completion did not clear the visible training ring");
            sample = original;
            GD.Print($"MAP_TRAINING_RESTORE_PASS settled={work.DueAtSeconds} pixels={completed.Length}");
            var gatherWorld = WorldCodec.Clone(original);
            var region = gatherWorld.HexMap!.Regional!.Regions[1];
            int actorIndex = gatherWorld.Characters.FindIndex(actor => actor.Id == player.Id);
            gatherWorld.Characters[actorIndex] = player with { RegionId = region.Id, DemoLocationId = "grove", HexPosition = region.Resource };
            canvas.KnownCells = new HashSet<HexCoord> { region.Resource };
            var gatherEngine = new SimulationEngine(gatherWorld);
            var gather = new ActionIntent("visible-gather", player.Id, "grove", "herb", 1, 0, DecisionSource.Player, ActionKind.Gather);
            if (ActionValidator.Validate(gatherWorld, gather) is { } gatherError) throw new InvalidOperationException(gatherError);
            gatherEngine.Submit(gather);
            gatherEngine.AdvanceTo(0);
            var activeGather = gatherEngine.Snapshot();
            if (activeGather.Scheduled.SingleOrDefault(work => work.Intent.Id == gather.Id) is not { } gatherAction)
                throw new InvalidOperationException("Gather activity did not enter running state: " + string.Join(", ", activeGather.Events.TakeLast(6).Select(item => item.Kind + " " + item.Detail)));
            async Task<int> WorkPixels(WorldState frame, string color = "c9e79bff")
            {
                await RenderAt(frame);
                using var picture = viewport.GetTexture().GetImage();
                var center = (Vector2I)canvas.PlayerScreenPosition;
                return Enumerable.Range(-13, 26).Count(x => picture.GetPixel(center.X + x, center.Y + 18).ToHtml() == color);
            }
            if (await WorkPixels(activeGather) != 0) throw new InvalidOperationException("New gather action was already advanced");
            long dueAt = gatherAction.DueAtSeconds ?? checked(gatherAction.DueTick * DiscreteTime.SecondsPerStep(activeGather));
            long midpoint = dueAt / 2;
            gatherEngine.AdvanceTo(midpoint);
            var halfway = gatherEngine.Snapshot();
            int fill = await WorkPixels(halfway);
            if (fill is < 11 or > 15 || fill != await WorkPixels(WorldCodec.Clone(halfway)))
                throw new InvalidOperationException($"Gather progress did not reflect elapsed time or replay: {fill}");
            if (canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar").Animation.ToString() != "activity_gather")
                throw new InvalidOperationException("Running gathering is missing its map pose");
            await VerifyFieldWorkCycles(canvas, halfway, "gather");
            using (var capture = viewport.GetTexture().GetImage())
                if (capture.SavePng(ProjectSettings.GlobalizePath("user://gather-halfway.png")) != Error.Ok)
                    throw new IOException("Unable to capture gather progress");
            gatherEngine.AdvanceTo(dueAt);
            var gathered = gatherEngine.Snapshot();
            if (gathered.Scheduled.Any(work => work.Intent.Id == gather.Id) || !gathered.Ledger.Any(row => row.ActionId == gather.Id && row.Reason == "Gathered") || await WorkPixels(gathered) != 0)
                throw new InvalidOperationException("Settled gather still appeared on the map");
            canvas.KnownCells = new HashSet<HexCoord> { at };
            sample = original;
            GD.Print($"MAP_GATHER_PROGRESS_PASS halfway_pixels={fill} replay=true cleared=true due={dueAt}");
            await VerifyInteractiveWorkFeedback(gatherWorld, gather, "gather");
            await VerifyCropSettlementFeedback();
            var productionRoles = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath);
            foreach (var (roleId, recipe, appearance, motion) in new[]
            {
                ("pharmacist", "ointment", "wanderer_male", "activity_pharmacy"),
                ("smith", "iron-sword", "wanderer_male", "activity_smith"),
                ("pharmacist", "ointment", "wanderer_female", "activity_pharmacy"),
                ("smith", "iron-sword", "wanderer_female", "activity_smith")
            })
            {
                var producerRole = productionRoles.Single(candidate => candidate.Id == roleId);
                var producerWorld = PlayableDemoScenario.Create("生產驗收", 73420, producerRole, appearanceId: appearance);
                string producer = producerWorld.ControlledCharacterId;
                var origin = HexNavigation.Position(producerWorld.HexMap!, producerWorld.Characters.Single(actor => actor.Id == producer));
                canvas.KnownCells = new HashSet<HexCoord> { origin };
                var craftEngine = new SimulationEngine(producerWorld);
                var craft = new ActionIntent("visible-craft-" + recipe, producer, producer, recipe, 1, 0, DecisionSource.Player, ActionKind.CraftLifeItem);
                if (ActionValidator.Validate(producerWorld, craft) is { } reason) throw new InvalidOperationException(reason);
                craftEngine.Submit(craft);
                craftEngine.AdvanceTo(0);
                var started = craftEngine.Snapshot();
                var production = started.LifeSystem!.Work.Single(task => task.Intent.Id == craft.Id);
                long due = production.DueAtSeconds ?? checked(production.DueTick * DiscreteTime.SecondsPerStep(started));
                craftEngine.AdvanceTo(due / 2);
                var halfwayCraft = craftEngine.Snapshot();
                int width = await WorkPixels(halfwayCraft, "efbf73ff");
                var restoredCraft = WorldCodec.Deserialize(WorldCodec.Serialize(halfwayCraft));
                var actorSprite = canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar");
                string expectedAtlas = appearance == "wanderer_male"
                    ? "wanderer_activities_placeholder_v06.png" : "wanderer_female_activities_placeholder_v06.png";
                bool ShowsProduction() => actorSprite.Animation.ToString() == motion &&
                    actorSprite.SpriteFrames.GetFrameCount(motion) == 2 &&
                    actorSprite.SpriteFrames.GetAnimationLoopMode(motion) == SpriteFrames.LoopMode.Linear &&
                    actorSprite.SpriteFrames.GetFrameTexture(motion, 0) is AtlasTexture frame &&
                    actorSprite.SpriteFrames.GetFrameTexture(motion, 1) is AtlasTexture alternate &&
                    frame.Atlas.ResourcePath.EndsWith("/" + expectedAtlas, StringComparison.Ordinal) &&
                    alternate.Atlas == frame.Atlas &&
                    frame.Region.Position == new Vector2(motion == "activity_smith" ? 128 : 0, 256) &&
                    alternate.Region.Position == frame.Region.Position + new Vector2(0, 128);
                if (!ShowsProduction() || width is < 11 or > 15 || width != await WorkPixels(restoredCraft, "efbf73ff") ||
                    !ShowsProduction())
                    throw new InvalidOperationException($"Production progress mismatch for {recipe}: {width}");
                string restoredDigest = WorldCodec.Digest(restoredCraft);
                await VerifyMapWorkCycle(canvas, actorSprite, motion);
                if (WorldCodec.Digest(restoredCraft) != restoredDigest)
                    throw new InvalidOperationException($"The production sprite altered the actual work for {recipe}");
                actorSprite.SetFrameAndProgress(1, 0);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using (var capture = viewport.GetTexture().GetImage())
                    if (capture.SavePng(ProjectSettings.GlobalizePath($"user://craft-{recipe}-{appearance}-halfway.png")) != Error.Ok)
                        throw new IOException("Unable to capture production progress");
                canvas.SetWorldPaused(false);
                var resumedCraft = new SimulationEngine(restoredCraft);
                resumedCraft.AdvanceTo(due);
                var finished = resumedCraft.Snapshot();
                if (finished.LifeSystem!.Receipts.Count(receipt => receipt.ActionId == craft.Id) != 1 ||
                    await WorkPixels(finished, "efbf73ff") != 0 ||
                    !actorSprite.Animation.ToString().StartsWith("idle_", StringComparison.Ordinal))
                    throw new InvalidOperationException($"Production failed or progress did not clear for {recipe}");
                GD.Print($"MAP_PRODUCTION_PROGRESS_PASS recipe={recipe} halfway_pixels={width} restored=true cleared=true");
                GD.Print($"MAP_CRAFT_POSE_PASS appearance={appearance} pose={motion} restored=true idle_after=true frames=2 pause=true");
                if (appearance == "wanderer_male")
                    await VerifyInteractiveWorkFeedback(producerWorld, craft, motion["activity_".Length..]);
            }
            canvas.KnownCells = new HashSet<HexCoord> { at };
            var night=await RenderAt(sample);
            sample.Time.DiscreteEvents!.WorldTime=daySeconds/2;
            var noon=await RenderAt(sample);
            var nextSnapshot = WorldCodec.Clone(sample);
            if (await RenderAt(nextSnapshot) != noon)
                throw new InvalidOperationException("An unchanged tile rendered differently in a detached snapshot");
            var nextTiles = nextSnapshot.HexMap!.Tiles;
            int tileIndex = nextTiles.FindIndex(tile => tile.Coord == at);
            var tile = nextTiles[tileIndex];
            var changed = WorldCodec.Clone(nextSnapshot);
            changed.HexMap!.Tiles[tileIndex] = tile with
            {
                Terrain = tile.Terrain == HexTerrain.Desert ? HexTerrain.Plains : HexTerrain.Desert,
                Forest = false,
                Mountain = false
            };
            var changedFrame = await RenderAt(changed);
            if (changedFrame.Visible == noon.Visible || changedFrame.Fog != noon.Fog || await RenderAt(nextSnapshot) != noon)
                throw new InvalidOperationException("A changed tile did not refresh the map index or was retained after rewind");
            GD.Print("MAP_TILE_INDEX_PASS detached=true changed_terrain=true return_to_original=true");
            var saved=WorldCodec.Deserialize(WorldCodec.Serialize(sample));
            var restored=await RenderAt(saved);
            sample.Time.DiscreteEvents.WorldTime=daySeconds;
            var nextNight=await RenderAt(sample);
            if (noon.Visible.Luminance<=night.Visible.Luminance || night.Fog!=noon.Fog ||
                noon!=restored || night!=nextNight) throw new InvalidOperationException($"Inconsistent daylight: {night} / {noon} / {restored} / {nextNight}");
            sample.Time.DiscreteEvents.WorldTime = daySeconds * 23 / 100;
            async Task<byte[]> WeatherFrame(WorldState frame, bool enabled)
            {
                canvas.ShowWeather = enabled;
                await RenderAt(frame);
                using var image = viewport.GetTexture().GetImage();
                return image.GetData();
            }
            string morningDigest = WorldCodec.Digest(sample);
            var clear = await WeatherFrame(sample, false);
            var mist = await WeatherFrame(sample, true);
            var restoredMorning = WorldCodec.Deserialize(WorldCodec.Serialize(sample));
            if (clear.SequenceEqual(mist) || !mist.SequenceEqual(await WeatherFrame(restoredMorning, true)) ||
                morningDigest != WorldCodec.Digest(sample))
                throw new InvalidOperationException("Visible mist did not render, was unstable after load or changed the world");
            canvas.KnownCells = at.Neighbors().Append(at).ToHashSet();
            await WeatherFrame(sample, true);
            using (var weather = viewport.GetTexture().GetImage())
            {
                if (weather.SavePng(ProjectSettings.GlobalizePath("user://weather-morning-mist.png")) != Error.Ok)
                    throw new IOException("Unable to capture morning mist");
            }
            canvas.KnownCells = new HashSet<HexCoord>();
            var unknown = await WeatherFrame(sample, false);
            if (!unknown.SequenceEqual(await WeatherFrame(sample, true)))
                throw new InvalidOperationException("Weather overlay exposed unknown terrain");
            GD.Print("MAP_WEATHER_PASS visible_mist=true layer_toggle=true unknown_hidden=true restored=true unchanged_world=true");
            canvas.KnownCells=null;
            foreach (var (label,seconds) in new[]{("noon",daySeconds/2),("midnight",0L)})
            {
                sample.Time.DiscreteEvents.WorldTime=seconds;
                await RenderAt(sample);
                using var capture=viewport.GetTexture().GetImage();
                string path=ProjectSettings.GlobalizePath($"user://daylight-{label}.png");
                if (capture.SavePng(path)!=Error.Ok) throw new IOException($"Unable to save {path}");
                GD.Print($"MAP_DAYLIGHT_CAPTURE {path}");
            }
            var lake = map.Tiles.First(tile => tile.Terrain == HexTerrain.Lake);
            canvas.FollowPlayer = false;
            canvas.CenterOn(lake.Coord);
            async Task<byte[]> TerrainPixels(long seconds)
            {
                sample.Time.DiscreteEvents.WorldTime = seconds;
                canvas.Refresh(sample, null);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var image = viewport.GetTexture().GetImage();
                using var patch = image.GetRegion(new Rect2I(434, 229, 32, 6));
                return patch.GetData();
            }
            long midday = daySeconds / 2;
            var first = await TerrainPixels(midday);
            var moved = await TerrainPixels(midday + 13);
            var repeated = await TerrainPixels(midday);
            if (first.SequenceEqual(moved) || !first.SequenceEqual(repeated))
                throw new InvalidOperationException("Visible lake ripple did not advance and replay");
            canvas.KnownCells = new HashSet<HexCoord> { at };
            var hidden = await TerrainPixels(midday);
            if (!hidden.SequenceEqual(await TerrainPixels(midday + 13)))
                throw new InvalidOperationException("Fog revealed water movement");
            GD.Print($"MAP_LAKE_RIPPLE_PASS cell={lake.Coord} replay=true fog=true");
            var forest = map.Tiles.First(tile => tile.Forest && tile.Terrain != HexTerrain.Lake && tile.Coord.DistanceTo(at) > 1);
            canvas.CenterOn(forest.Coord);
            canvas.KnownCells = null;
            var canopy = await TerrainPixels(midday);
            if (canopy.SequenceEqual(await TerrainPixels(midday + 13)) || !canopy.SequenceEqual(await TerrainPixels(midday)))
                throw new InvalidOperationException("Visible forest failed movement or replay check");
            using (var forestCapture = viewport.GetTexture().GetImage())
            {
                string path = ProjectSettings.GlobalizePath("user://forest-noon.png");
                if (forestCapture.SavePng(path) != Error.Ok) throw new IOException("Forest screenshot save failed");
                GD.Print($"MAP_FOREST_CAPTURE {path}");
            }
            canvas.ShowTerrain = false;
            var layerOff = await TerrainPixels(midday);
            if (!layerOff.SequenceEqual(await TerrainPixels(midday + 13))) throw new InvalidOperationException("Hidden terrain layer exposed forest movement");
            canvas.ShowTerrain = true;
            canvas.KnownCells = new HashSet<HexCoord> { at, forest.Coord };
            var lastSeen = await TerrainPixels(midday);
            if (!lastSeen.SequenceEqual(await TerrainPixels(midday + 13))) throw new InvalidOperationException("Out-of-sight forest exposed movement");
            GD.Print($"MAP_FOREST_PASS cell={forest.Coord} replay=true layer=true sight=true");
            var wolf = map.Ecology!.Populations.Single(group => group.Species == "wolf" && group.Count > 0);
            if (wolf.Cell.DistanceTo(at) <= 1) throw new InvalidOperationException("Wolf fixture must begin outside immediate sight");
            var nearby = WorldCodec.Clone(sample);
            int observer = nearby.Characters.FindIndex(actor => actor.Id == nearby.ControlledCharacterId);
            var neighbor = wolf.Cell.Neighbors().First(cell => map.Tiles.Any(tile => tile.Coord == cell && HexNavigation.Passable(tile)));
            nearby.Characters[observer] = nearby.Characters[observer] with { HexPosition = neighbor };
            canvas.KnownCells = new HashSet<HexCoord> { wolf.Cell, neighbor };
            canvas.CenterOn(wolf.Cell);
            async Task<byte[]> WolfPixels(WorldState frame, bool layer, bool capture = false)
            {
                canvas.ShowMonsters = layer;
                await RenderAt(frame);
                using var image = viewport.GetTexture().GetImage();
                using var patch = image.GetRegion(new Rect2I(viewport.Size.X / 2 + 1, viewport.Size.Y / 2 - 22, 25, 25));
                if (capture && patch.SavePng(ProjectSettings.GlobalizePath("user://wolf-map-icon.png")) != Error.Ok)
                    throw new IOException("Unable to capture wolf icon");
                return patch.GetData();
            }
            var iconPixels = await WolfPixels(nearby, true, capture: true);
            var noMonsterLayer = await WolfPixels(nearby, false);
            if (iconPixels.SequenceEqual(noMonsterLayer) || !(await WolfPixels(sample, true)).SequenceEqual(await WolfPixels(sample, false)))
                throw new InvalidOperationException("Wolf icon ignored the monster layer or observation range");
            nearby.HexMap!.Ecology = nearby.HexMap.Ecology! with
            {
                Populations = nearby.HexMap.Ecology.Populations.Select(group => group.Id == wolf.Id ? group with { Count = 0 } : group).ToArray()
            };
            if (!(await WolfPixels(nearby, true)).SequenceEqual(noMonsterLayer))
                throw new InvalidOperationException("A cleared population still drew a wolf icon");
            GD.Print("MAP_WOLF_ICON_PASS in_sight=true layer=true out_of_sight_hidden=true depleted_hidden=true");
            GD.Print($"MAP_DAYLIGHT_PASS midnight={night.Visible.ToHtml()} noon={noon.Visible.ToHtml()} fog={noon.Fog.ToHtml()} restored=true");
            GetTree().Quit();
        }
        catch(Exception error){ GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    private async Task VerifyMapAccessoryLayers(SubViewport viewport, HexMapCanvas canvas, WorldState sample)
    {
        const string variant = "wanderer_male_herbalist_pouch";
        if (DemoAppearanceCatalog.BaseId(variant) != "wanderer_male" ||
            !DemoAppearanceCatalog.Options.Any(appearance => appearance.Id == variant))
            throw new InvalidOperationException("The composited character variant cannot be selected.");
        var world = WorldCodec.Clone(sample);
        int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
        world.Characters[index] = world.Characters[index] with { DemoAppearanceId = variant };
        world = WorldCodec.Deserialize(WorldCodec.Serialize(world));
        string before = WorldCodec.Digest(world);
        canvas.Refresh(world, null);
        var avatar = canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar");
        var part = avatar.GetNode<Sprite2D>("WaistPart");
        var poses = new[] { Vector2.Down, Vector2.Left, Vector2.Right, Vector2.Up };
        var crops = new HashSet<Rect2>();
        foreach (Vector2 direction in poses)
        {
            avatar.Call("update_motion", direction * 100, false);
            if (!part.Visible || part.Texture is not AtlasTexture atlas || !crops.Add(atlas.Region) ||
                (part.ZIndex < 0) != (direction == Vector2.Up))
                throw new InvalidOperationException("The waist asset lost a directional texture or its occlusion order.");
        }
        avatar.Call("update_activity", "gather", false);
        if (part.Visible || WorldCodec.Digest(world) != before)
            throw new InvalidOperationException("An incompatible pose drew the part or changed the simulated world.");
        canvas.Refresh(sample, null);
        if (canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar").HasNode("WaistPart"))
            throw new InvalidOperationException("A plain base character retained a stale waist part.");
        GD.Print("MAP_WAIST_PART_PASS directions=4 occlusion=true saved_variant=true");

        const string travelOutfit = "wanderer_female_bamboo_hat_and_pouch";
        if (DemoAppearanceCatalog.BaseId(travelOutfit) != "wanderer_female")
            throw new InvalidOperationException("The two-slot outfit lost its base appearance.");
        world.Characters[index] = world.Characters[index] with { DemoAppearanceId = travelOutfit };
        world = WorldCodec.Deserialize(WorldCodec.Serialize(world));
        before = WorldCodec.Digest(world);
        canvas.Refresh(world, null);
        avatar = canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar");
        part = avatar.GetNode<Sprite2D>("WaistPart");
        var hat = avatar.GetNode<Sprite2D>("HeadPart");
        crops.Clear();
        foreach (Vector2 direction in poses)
        {
            avatar.Call("update_motion", direction * 100, false);
            if (!hat.Visible || !part.Visible || hat.Texture is not AtlasTexture atlas || !crops.Add(atlas.Region) ||
                hat.ZIndex <= part.ZIndex || hat.Position.Y >= part.Position.Y)
                throw new InvalidOperationException("Head and waist layers did not draw independently in four directions.");
        }
        avatar.Call("update_motion", Vector2.Down * 100, false);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using (var image = viewport.GetTexture().GetImage())
        {
            string path = ProjectSettings.GlobalizePath("user://bamboo-hat-and-pouch.png");
            if (image.SavePng(path) != Error.Ok) throw new IOException("Unable to save the accessory layer screenshot.");
            GD.Print("MAP_ACCESSORY_CAPTURE " + path);
        }
        avatar.Call("update_activity", "gather", false);
        if (hat.Visible || part.Visible || WorldCodec.Digest(world) != before)
            throw new InvalidOperationException("The accessory layers leaked into a full-body activity or changed game state.");
        world.Characters[index] = world.Characters[index] with { DemoAppearanceId = "wanderer_female_bamboo_hat" };
        canvas.Refresh(world, null);
        avatar = canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar");
        if (!avatar.HasNode("HeadPart") || avatar.HasNode("WaistPart"))
            throw new InvalidOperationException("The shared waist part was retained when changing to a head-only appearance.");
        GD.Print("MAP_ACCESSORY_LAYERS_PASS directions=4 slots=2 saved_variant=true");
        world.Characters[index] = DemoNpcAppearance.WithAppearance(world, world.Characters[index], "wanderer_female_travel_outfit");
        world = WorldCodec.Deserialize(WorldCodec.Serialize(world));
        if (world.Characters[index].DemoAppearanceParts is not { Version: 1 } loadout ||
            !loadout.PartIds.SequenceEqual(["traveler_shoulder_mantle_v01", "traveler_bamboo_hat_v01", "herbalist_sash_pouch_v01"]))
            throw new InvalidOperationException("A saved travel outfit lost its original exact part IDs or version.");
        before = WorldCodec.Digest(world);
        canvas.Refresh(world, null);
        avatar = canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar");
        var mantle = avatar.GetNode<Sprite2D>("OuterPart");
        hat = avatar.GetNode<Sprite2D>("HeadPart");
        part = avatar.GetNode<Sprite2D>("WaistPart");
        crops.Clear();
        foreach (Vector2 direction in poses)
        {
            avatar.Call("update_motion", direction * 100, false);
            if (!mantle.Visible || !hat.Visible || !part.Visible ||
                mantle.Texture is not AtlasTexture atlas || !crops.Add(atlas.Region) ||
                mantle.Position.Y <= hat.Position.Y || mantle.Position.Y >= part.Position.Y)
                throw new InvalidOperationException("The outer garment did not align with the other parts in four directions.");
        }
        foreach (var (direction, view) in new[] { (Vector2.Down, "front"), (Vector2.Up, "back") })
        {
            avatar.Call("update_motion", direction * 100, false);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = viewport.GetTexture().GetImage();
            string path = ProjectSettings.GlobalizePath($"user://traveler-mantle-{view}.png");
            if (image.SavePng(path) != Error.Ok) throw new IOException("Unable to save the outer garment screenshot.");
            GD.Print("MAP_OUTER_PART_CAPTURE " + path);
        }
        avatar.Call("update_activity", "gather", false);
        if (mantle.Visible || WorldCodec.Digest(world) != before)
            throw new InvalidOperationException("The outer garment leaked into an incompatible activity or changed the world.");
        canvas.Refresh(sample, null);
        GD.Print("MAP_OUTER_PART_PASS directions=4 slots=3 saved_variant=true");
    }

    private void VerifyShoreForageMapEntry(WorldState sample)
    {
        var world = WorldCodec.Clone(sample);
        var map = world.HexMap!;
        var lake = map.Tiles.Where(tile => tile.Terrain == HexTerrain.Lake).Select(tile => tile.Coord).ToHashSet();
        int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
        var actor = world.Characters[index];
        var bank = map.Tiles.First(tile => !tile.Forest && HexNavigation.Passable(tile) && tile.PlaceId is null &&
            tile.Settlement is null && !map.Sites.Any(site => site.Anchor == tile.Coord) &&
            tile.Coord.Neighbors().Any(lake.Contains) && RegionGeometry.At(map, tile.Coord) is not null).Coord;
        world.Characters[index] = actor with
        {
            HexPosition = bank, RegionId = RegionGeometry.At(map, bank)!.Id, DemoLocationId = bank.ToString()
        };
        var simulator = new SimulationEngine(world);
        var panel = new HexMapPanel { ReadWorld = simulator.Snapshot, ReadKnownCells = _ => new HashSet<HexCoord> { bank } };
        AddChild(panel);
        try
        {
            panel.Requested += simulator.Submit;
            panel.Select(bank);
            var action = panel.FindChildren("*", "Button", true, false).OfType<Button>()
                .Single(button => button.Text == "採集岸邊食物");
            if (!action.Visible || action.Disabled)
                throw new InvalidOperationException("The known lake bank did not expose its available provisions");
            var selectedWater = bank.Neighbors().First(lake.Contains);
            panel.Select(selectedWater);
            if (action.Visible) throw new InvalidOperationException("The lake itself exposed an unavailable shore action");
            panel.Select(bank);
            var before = Inventory.Balance(world, actor.Id, "food");
            action.EmitSignal(Button.SignalName.Pressed);
            simulator.AdvanceTo(DiscreteTime.SecondsPerStep(world));
            var supplied = simulator.Snapshot();
            if (Inventory.Balance(supplied, actor.Id, "food") != before + 1 ||
                supplied.HexMap!.DemoForage!.Harvests.Single().Site != bank)
                throw new InvalidOperationException("The map action did not settle one local shore provision");
            GD.Print("MAP_SHORE_FORAGE_PASS visible_bank=true unseen_water_hidden=true real_food=true");
        }
        finally { panel.QueueFree(); }
    }

    private void VerifyHuntMapEntry(WorldState sample)
    {
        var world = WorldCodec.Clone(sample);
        var map = world.HexMap!;
        int actorIndex = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
        var actor = world.Characters[actorIndex];
        var cell = map.Tiles.First(tile => tile.Forest && !tile.Mountain && HexNavigation.Passable(tile) && tile.PlaceId is null &&
            tile.Settlement is null && !map.Sites.Any(site => site.Anchor == tile.Coord) &&
            RegionGeometry.At(map, tile.Coord)?.Id == actor.RegionId).Coord;
        world.Characters[actorIndex] = actor with { HexPosition = cell, DemoLocationId = cell.ToString() };
        var simulator = new SimulationEngine(world);
        var panel = new HexMapPanel { ReadWorld = simulator.Snapshot, ReadKnownCells = _ => new HashSet<HexCoord> { cell } };
        AddChild(panel);
        panel.Requested += simulator.Submit;
        var hunt = panel.FindChildren("*", "Button", recursive: true, owned: false).OfType<Button>()
            .Single(button => button.Text == "狩獵小型獵物");
        var forage = panel.FindChildren("*", "Button", recursive: true, owned: false).OfType<Button>()
            .Single(button => button.Text == "採集野生食物");
        bool ShowsAbundance() => panel.FindChildren("*", "Label", recursive: true, owned: false).OfType<Label>()
            .Any(label => label.Text.Contains("小型獵物豐富度"));
        bool ShowsForage() => panel.FindChildren("*", "Label", recursive: true, owned: false).OfType<Label>()
            .Any(label => label.Text.Contains("今日可採食物"));
        panel.Select(map.Tiles.First(tile => tile.Coord.DistanceTo(cell) > 2).Coord);
        if (hunt.Visible || ShowsAbundance() || forage.Visible || ShowsForage())
            throw new InvalidOperationException("Food supply information escaped the map fog");
        panel.Select(cell);
        if (!hunt.Visible || hunt.Disabled || !ShowsAbundance()) throw new InvalidOperationException("Local hunting entry unavailable");
        hunt.EmitSignal(Button.SignalName.Pressed);
        simulator.AdvanceTo(DiscreteTime.SecondsPerStep(world));
        if (simulator.Snapshot().HexMap?.DemoWildHunting?.Hunts.Single().Site != cell)
            throw new InvalidOperationException("Map hunting action did not settle at the selected tile");
        panel.Select(cell);
        if (!forage.Visible || forage.Disabled || !ShowsForage()) throw new InvalidOperationException("Local forage entry unavailable");
        forage.EmitSignal(Button.SignalName.Pressed);
        simulator.AdvanceTo(2 * DiscreteTime.SecondsPerStep(world));
        if (simulator.Snapshot().HexMap?.DemoForage?.Harvests.Single().Site != cell)
            throw new InvalidOperationException("Map forage did not settle at the selected tile");
        panel.QueueFree();
        GD.Print("MAP_WILD_HUNT_ENTRY_PASS local=true unknown_hidden=true action_settled=true");
        GD.Print("MAP_FORAGE_ENTRY_PASS local=true unknown_hidden=true action_settled=true");
    }

    private void VerifyTravelWeightEntry(WorldState sample)
    {
        var world = WorldCodec.Clone(sample);
        var map = world.HexMap!;
        var actor = world.Characters.Single(character => character.Id == world.ControlledCharacterId);
        var from = HexNavigation.Position(map, actor);
        var to = from.Neighbors().First(cell => HexNavigation.Path(map, from, cell)?.Count == 1);
        var rules = map.TravelLoadRules!;
        world.Ledger.Add(new(world.NextSequence++, 0, "travel-weight-smoke", "$genesis", actor.Id, "wood",
            (rules.MaximumWeight / rules.ItemWeight["wood"]) + 1, "Genesis"));
        var panel = new HexMapPanel { ReadWorld = () => world, ReadKnownCells = _ => new HashSet<HexCoord> { from, to } };
        AddChild(panel);
        panel.Select(to);
        var travel = panel.FindChildren("*", "Button", recursive: true, owned: false).OfType<Button>()
            .Single(button => button.Text.StartsWith("旅行至選取地塊", StringComparison.Ordinal));
        if (!travel.Disabled || !panel.FindChildren("*", "Label", recursive: true, owned: false).OfType<Label>()
                .Any(label => label.Text.Contains("超出旅行上限", StringComparison.Ordinal)))
            throw new InvalidOperationException("Map accepted an overloaded departure or omitted the current carry limit");
        panel.QueueFree();
        GD.Print("MAP_TRAVEL_WEIGHT_PASS overload_blocked=true status_visible=true");
    }

    private void VerifyTravelRationsEntry(WorldState sample)
    {
        var world = WorldCodec.Clone(sample);
        var map = world.HexMap!;
        var rules = world.Time!.TravelRations!.Rules;
        world.Time.TravelRations = new() { Rules = rules with { StepsPerRation = 1 } };
        var actor = world.Characters.Single(character => character.Id == world.ControlledCharacterId);
        var from = HexNavigation.Position(map, actor);
        var to = from.Neighbors().First(cell => HexNavigation.Path(map, from, cell)?.Count == 1);
        var panel = new HexMapPanel { ReadWorld = () => world, ReadKnownCells = _ => new HashSet<HexCoord> { from, to } };
        AddChild(panel);
        bool ShowsRations() => panel.FindChildren("*", "Label", recursive: true, owned: false).OfType<Label>()
            .Any(label => label.Text.Contains("口糧 ", StringComparison.Ordinal) && label.Text.Contains("/1", StringComparison.Ordinal));
        bool ShowsShortage() => panel.FindChildren("*", "Label", recursive: true, owned: false).OfType<Label>()
            .Any(label => label.Text.Contains("口糧不足（0/1）", StringComparison.Ordinal));
        var policy = (CheckBox)panel.FindChild("RequireTravelRations", true, false);
        var travel = panel.FindChildren("*", "Button", true, false).OfType<Button>()
            .Single(button => button.Text == "旅行至選取地塊");
        var dispatched = new List<ActionIntent>();
        panel.Requested += dispatched.Add;
        var digest = WorldCodec.Digest(world);
        panel.Select(to);
        if (!ShowsRations() || !policy.Visible || policy.ButtonPressed || travel.Disabled)
            throw new InvalidOperationException("The visible route omitted the ration estimate or changed the default policy");
        panel.Travel();
        if (dispatched.Count != 1) throw new InvalidOperationException("Default policy did not dispatch the known route");
        policy.ButtonPressed = true;
        panel.Travel();
        if (!travel.Disabled || !ShowsShortage() || dispatched.Count != 1 || WorldCodec.Digest(world) != digest)
            throw new InvalidOperationException("The configured departure check accepted an under-supplied trip");
        panel.Select(map.Tiles.First(tile => tile.Coord.DistanceTo(from) > 2).Coord);
        if (ShowsRations() || ShowsShortage() || WorldCodec.Digest(world) != digest)
            throw new InvalidOperationException("Ration preview escaped the map fog or changed the world");
        world.Ledger.Add(new(world.NextSequence++, 0, "travel-policy-probe", "$genesis", actor.Id, "food", 1, "Genesis"));
        var supplied = WorldCodec.Digest(world);
        panel.Select(to);
        panel.Travel();
        if (travel.Disabled || ShowsShortage() || dispatched.Count != 2 || dispatched[0].TargetId != dispatched[1].TargetId ||
            WorldCodec.Digest(world) != supplied)
            throw new InvalidOperationException("The configured departure check failed to re-enable the same route after supplying food");
        panel.QueueFree();
        GD.Print("MAP_TRAVEL_RATIONS_PASS visible=true unknown_hidden=true readonly=true");
        GD.Print("MAP_TRAVEL_POLICY_PASS default_available=true insufficient_blocked=true supplied_available=true readonly=true");
    }

    private async Task VerifyMapRest(SubViewport viewport, HexMapCanvas canvas, WorldState original)
    {
        var world = WorldCodec.Clone(original);
        var player = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
        var budget = world.Time!.Budgets.FindIndex(item => item.ActorId == player.Id);
        world.Time.Budgets[budget] = world.Time.Budgets[budget] with { Remaining = world.Time.Rules.DailyActionPoints - 2 };
        var simulation = new SimulationEngine(world);
        var rest = new ActionIntent("map-rest-probe", player.Id, player.Id, "stamina", 1, 0, DecisionSource.Player, ActionKind.Rest);
        simulation.Submit(rest);
        simulation.AdvanceTo(simulation.WorldTimeSeconds!.Value);
        var resting = simulation.Snapshot();
        bool IsResting(WorldState snapshot) =>
            snapshot.Characters.Single(actor => actor.Id == player.Id).Stamina?.Resting == true ||
            snapshot.Time?.ApRestingActors.Contains(player.Id) == true;
        if (!resting.Events.Any(item => item.ActionId == rest.Id && item.Kind == "RestStarted") || !IsResting(resting))
            throw new InvalidOperationException("Rest did not start through the simulation");

        async Task<int> MarkerPixels(WorldState snapshot)
        {
            canvas.Refresh(snapshot, null);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = viewport.GetTexture().GetImage();
            var center = (Vector2I)canvas.PlayerScreenPosition;
            int count = 0;
            for (int y = center.Y - 75; y <= center.Y - 54; y++)
                for (int x = center.X - 17; x <= center.X + 17; x++)
                {
                    Color pixel = image.GetPixel(x, y);
                    if (pixel.R > 0.70f && pixel.R < 0.75f && pixel.G > 0.78f && pixel.G < 0.82f && pixel.B > 0.98f)
                        count++;
                }
            return count;
        }

        string digest = WorldCodec.Digest(resting);
        int shown = await MarkerPixels(resting);
        var avatar = canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar");
        if (avatar.Animation.ToString() != "activity_rest")
            throw new InvalidOperationException("Real rest did not select the resting pose");
        var restored = WorldCodec.Deserialize(WorldCodec.Serialize(resting));
        if (shown == 0 || await MarkerPixels(restored) != shown || WorldCodec.Digest(resting) != digest ||
            avatar.Animation.ToString() != "activity_rest")
            throw new InvalidOperationException("Rest did not render consistently across refresh and save/load");
        VerifyPairedActivityFrames(avatar, "rest", player.DemoAppearanceId!);
        await VerifyMapWorkCycle(canvas, avatar, "activity_rest");
        avatar.SetFrameAndProgress(1, 0);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using (var image = viewport.GetTexture().GetImage())
            if (image.SavePng(ProjectSettings.GlobalizePath($"user://world-avatar-rest-{player.DemoAppearanceId}.png")) != Error.Ok)
                throw new IOException("Unable to capture the resting map avatar");
        var resumed = new SimulationEngine(restored);
        for (int pulse = 0; pulse < 10 && IsResting(resumed.Snapshot()); pulse++)
            resumed.AdvanceTo(resumed.WorldTimeSeconds!.Value + DiscreteTime.SecondsPerStep(restored));
        var settled = resumed.Snapshot();
        if (IsResting(settled) || await MarkerPixels(settled) != 0 ||
            !avatar.Animation.ToString().StartsWith("idle_", StringComparison.Ordinal))
            throw new InvalidOperationException("Rest marker remained after the actual recovery resolved");
        canvas.Refresh(original, null);
        canvas.SetWorldPaused(false);
        GD.Print($"MAP_REST_PASS real_start=true pixels={shown} restored=true settled=true unchanged_world=true appearance={player.DemoAppearanceId} frames=2");
    }

    private async Task VerifyCropSettlementFeedback()
    {
        var config = GameConfiguration.Find();
        var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "sect-leader");
        var (opening, site, tile) = Enumerable.Range(73419, 12).Select(seed =>
        {
            var world = PlayableDemoScenario.Create("種植動作驗收", (ulong)seed, role, config);
            var map = world.HexMap!;
            var rules = map.DemoCrops!.Rules;
            var home = SceneSites.PlayerManagedSite(world)!;
            var field = map.Tiles.Where(candidate => candidate.Terrain == HexTerrain.Plains && !candidate.Mountain &&
                    (candidate.LocalOrganizationId is null || candidate.LocalOrganizationId == home.OrganizationId) &&
                    candidate.Coord.DistanceTo(home.Anchor) <= HexTerritoryState.MaximumDistanceFromOriginalCenter &&
                    candidate.PlaceId is null && candidate.Settlement is null && !map.Sites.Any(item => item.Anchor == candidate.Coord) &&
                    !map.Buildings.Any(item => item.Coord == candidate.Coord) &&
                    FreshWater.At(map, candidate.Coord) >= rules.MinimumWater &&
                    DemoSpiritField.At(world, candidate.Coord)?.Available >= rules.MinimumSpirit)
                .MinBy(candidate => candidate.Coord.DistanceTo(home.Anchor));
            return (world, home, field);
        }).First(candidate => candidate.field is not null);
        var land = opening.HexMap!;
        var crop = land.DemoCrops!.Rules;
        string owner = site.OrganizationId!, player = opening.ControlledCharacterId;
        land.Tiles[land.Tiles.IndexOf(tile!)] = tile! with { LocalOrganizationId = owner };
        void SeedStock(string account, string resource, long quantity) => opening.Ledger.Add(new(opening.NextSequence++, 0,
            $"crop-visual-opening:{account}:{resource}", "$genesis", account, resource, quantity, "Genesis"));
        SeedStock(owner, "wood", 10);
        SeedStock(owner, "spirit-stone", 100);
        SeedStock(player, crop.Seed.Id, crop.SeedCost);
        var layout = land.LocalSites!.Single(item => item.SiteId == site.Id);
        var planner = new LocalConstruction(opening, layout);
        var blueprint = (from cell in layout.Walkable from entry in layout.Walkable
            select new LocalBlueprint("crop-visual-plot", crop.Plot.Id, tile!.Coord, entry, [cell]))
            .First(candidate => planner.Preview(opening, candidate) is null);
        var farm = new SimulationEngine(opening);
        if (!farm.PublishConstructionOffer(site.Id, player, new(blueprint, 100)))
            throw new InvalidOperationException("Crop visual fixture could not publish the work order.");
        farm.Submit(new(blueprint.Id, player, tile!.Coord.ToString(), "spirit-stone", crop.Plot.Cost, 0,
            DecisionSource.Player, ActionKind.ConstructBuilding, MissionId: crop.Plot.Id, OrganizationId: owner));
        long step = DiscreteTime.SecondsPerStep(opening);
        farm.AdvanceTo(opening.Time!.Rules.TicksPerDay * step);
        var ready = farm.Snapshot();
        int playerIndex = ready.Characters.FindIndex(actor => actor.Id == player);
        ready.Characters[playerIndex] = ready.Characters[playerIndex] with
        {
            HexPosition = tile.Coord, DemoLocationId = RegionGeometry.LocalPlace(ready.HexMap!, tile.Coord)
        };
        var planting = new ActionIntent("crop-visual-plant", player, blueprint.Id, crop.Seed.Id, crop.SeedCost, 0,
            DecisionSource.Player, ActionKind.PlantDemoCrop);
        await VerifyInteractiveWorkFeedback(ready, planting, "gather");
        var planted = engine.Snapshot();
        var cycle = planted.HexMap!.DemoCrops!.Cycles.Single(item => item.PlantId == planting.Id);
        farm = new SimulationEngine(planted);
        long maturity = cycle.MatureAt * step;
        for (int attempt = 0; attempt < 20 && farm.WorldTimeSeconds < maturity; attempt++) farm.AdvanceTo(maturity);
        var harvest = new ActionIntent("crop-visual-harvest", player, blueprint.Id, crop.CropItem, crop.Yield, 0,
            DecisionSource.Player, ActionKind.HarvestDemoCrop);
        await VerifyInteractiveWorkFeedback(farm.Snapshot(), harvest, "gather");
        if (!engine.Snapshot().HexMap!.DemoCrops!.Cycles.Any(item => item.HarvestId == harvest.Id && item.HarvesterId == player))
            throw new InvalidOperationException("Crop visual feedback lacked a confirmed harvest.");
        GD.Print("MAP_CROP_FEEDBACK_PASS planted=true harvested=true duplicate_rejected=true readonly=true");
    }

    private async Task VerifyInteractiveWorkFeedback(WorldState opening, ActionIntent intent, string activity)
    {
        engine = new SimulationEngine(opening);
        playableDemoMenu?.Hide();
        hexMap.Canvas.ResetAvatarPosition();
        Render();
        SubmitTracked(intent);
        await VerifySettledWorkFeedback(intent, activity);
    }

    private async Task VerifySettledWorkFeedback(ActionIntent intent, string activity)
    {
        var tabs = (TabContainer)hexMap.GetParent();
        int previousTab = tabs.CurrentTab;
        string digest = WorldCodec.Digest(engine.Snapshot());
        tabs.CurrentTab = tabs.GetTabIdxFromControl(hexMap);
        try
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var sprite = hexMap.Canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar");
            if (!paused || sprite.Animation.ToString() != "activity_" + activity || !sprite.IsPlaying())
                throw new InvalidOperationException($"The completed {activity} did not show feedback on the world map");
            await ToSignal(GetTree().CreateTimer(0.75), SceneTreeTimer.SignalName.Timeout);
            if (!sprite.Animation.ToString().StartsWith("idle_", StringComparison.Ordinal) ||
                WorldCodec.Digest(engine.Snapshot()) != digest)
                throw new InvalidOperationException($"The {activity} feedback did not clear independently of world time");
            SubmitTracked(intent);
            if (!sprite.Animation.ToString().StartsWith("idle_", StringComparison.Ordinal) ||
                WorldCodec.Digest(engine.Snapshot()) != digest)
                throw new InvalidOperationException($"Rejecting duplicate {activity} replayed the completed feedback");
            hexMap.Canvas.ShowSettledWork(activity);
            hexMap.Canvas.ResetAvatarPosition();
            hexMap.Refresh(engine.Snapshot());
            if (!sprite.Animation.ToString().StartsWith("idle_", StringComparison.Ordinal))
                throw new InvalidOperationException($"The {activity} feedback survived resetting the map avatar");
            GD.Print($"MAP_WORK_SETTLEMENT_PASS activity={activity} feedback=true clock_unchanged=true duplicate_rejected=true reset_cleared=true");
        }
        finally { tabs.CurrentTab = previousTab; }
    }

    private async Task VerifyMapWorkCycle(HexMapCanvas canvas, AnimatedSprite2D sprite, string animation)
    {
        var seen = new HashSet<int> { sprite.Frame };
        void RecordFrame() => seen.Add(sprite.Frame);
        sprite.FrameChanged += RecordFrame;
        canvas.SetWorldPaused(false);
        await ToSignal(GetTree().CreateTimer(0.55), SceneTreeTimer.SignalName.Timeout);
        sprite.FrameChanged -= RecordFrame;
        canvas.SetWorldPaused(true);
        int pausedFrame = sprite.Frame;
        await ToSignal(GetTree().CreateTimer(0.35), SceneTreeTimer.SignalName.Timeout);
        if (!seen.SetEquals([0, 1]) || sprite.IsPlaying() || sprite.Frame != pausedFrame || sprite.Animation.ToString() != animation)
            throw new InvalidOperationException($"The work cycle did not advance and pause for {animation}");
    }

    private async Task VerifyFieldWorkCycles(HexMapCanvas canvas, WorldState work, string activity)
    {
        string animation = "activity_" + activity;
        foreach (var appearance in new[] { "wanderer_male", "wanderer_female" })
        {
            var sample = WorldCodec.Clone(work);
            int player = sample.Characters.FindIndex(actor => actor.Id == sample.ControlledCharacterId);
            sample.Characters[player] = sample.Characters[player] with { DemoAppearanceId = appearance };
            string digest = WorldCodec.Digest(sample);
            canvas.SetWorldPaused(true);
            canvas.Refresh(sample, null);
            var sprite = canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar");
            var expectedFirst = new Vector2(activity == "build" ? 128 : 0, 0);
            if (sprite.Animation.ToString() != animation || sprite.SpriteFrames.GetFrameCount(animation) != 2 ||
                sprite.SpriteFrames.GetFrameTexture(animation, 0) is not AtlasTexture first ||
                sprite.SpriteFrames.GetFrameTexture(animation, 1) is not AtlasTexture second ||
                first.Region.Position != expectedFirst || second.Region.Position != expectedFirst + new Vector2(0, 512) ||
                first.Atlas != second.Atlas || !first.Atlas.ResourcePath.EndsWith("_v06.png", StringComparison.Ordinal))
                throw new InvalidOperationException($"The active {activity} did not select its assigned field-work frames");
            await VerifyMapWorkCycle(canvas, sprite, animation);
            if (WorldCodec.Digest(sample) != digest)
                throw new InvalidOperationException($"The {activity} animation altered the work snapshot");
            sprite.SetFrameAndProgress(1, 0);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = canvas.GetViewport().GetTexture().GetImage();
            if (image.SavePng(ProjectSettings.GlobalizePath($"user://field-{activity}-{appearance}.png")) != Error.Ok)
                throw new IOException($"Unable to capture the {activity} animation");
            GD.Print($"MAP_FIELD_WORK_PASS activity={activity} appearance={appearance} frames=2 pause=true unchanged_world=true");
        }
        canvas.Refresh(work, null);
        canvas.SetWorldPaused(false);
    }

    private static void VerifyMapActivityPoses(HexMapCanvas canvas, WorldState original)
    {
        var avatar = canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar");
        var probes = new (ActionKind Kind, string Pose)[]
        {
            (ActionKind.Gather, "gather"), (ActionKind.ConstructBuilding, "build"), (ActionKind.Cultivate, "cultivate")
        };
        foreach (var (kind, pose) in probes)
        {
            var fixture = WorldCodec.Clone(original);
            var action = new ActionIntent($"activity-visual:{pose}", fixture.ControlledCharacterId, fixture.ControlledCharacterId,
                "fixture", 1, 0, DecisionSource.Player, kind);
            fixture.Scheduled.Add(new(fixture.NextSequence++, fixture.Clock.Tick + 1, action));
            string digest = WorldCodec.Digest(fixture);
            canvas.Refresh(fixture, null);
            var name = "activity_" + pose;
            if (avatar.Animation.ToString() != name || avatar.SpriteFrames.GetFrameTexture(name, 0) is not AtlasTexture ||
                WorldCodec.Digest(fixture) != digest)
                throw new InvalidOperationException($"Visible scheduled {pose} did not use its atlas pose independently of the world");
        }
        canvas.Refresh(original, null);
        GD.Print("MAP_ACTIVITY_POSES_PASS gather=true build=true cultivate=true unchanged_world=true");
    }

    private async Task VerifySpiritFieldOverlay(WorldState original)
    {
        var sample = WorldCodec.Clone(original);
        var map = sample.HexMap!;
        var anchor = map.DemoSpiritField!.Veins[0].Center;
        var outside = map.Tiles.First(tile => tile.Coord.DistanceTo(anchor) == 2).Coord;
        var unknown = anchor.Neighbors().First(cell => map.Tiles.Any(tile => tile.Coord == cell));
        int player = sample.Characters.FindIndex(actor => actor.Id == sample.ControlledCharacterId);
        sample.Characters[player] = sample.Characters[player] with
        {
            HexPosition = anchor, RegionId = RegionGeometry.At(map, anchor)!.Id,
            DemoLocationId = RegionGeometry.LocalPlace(map, anchor)
        };
        var known = new HashSet<HexCoord> { anchor, outside };
        var viewport = new SubViewport { Size = new(960, 740), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(viewport);
        var panel = new HexMapPanel { Size = viewport.Size, ReadWorld = () => sample, ReadKnownCells = _ => known };
        viewport.AddChild(panel);
        try
        {
            var canvas = panel.Canvas;
            canvas.ShowWeather = canvas.ShowRoutes = false;
            canvas.FollowPlayer = false;
            var check = (CheckBox)panel.FindChild("SpiritFieldLayer", true, false);
            var waterLayer = (CheckBox)panel.FindChild("FreshWaterLayer", true, false);
            var field = DemoSpiritField.At(sample, anchor) ?? throw new InvalidOperationException("Missing spirit field");
            string digest = WorldCodec.Digest(sample);
            bool HasDetails(string fragment) => panel.FindChildren("*", "Label", true, false).OfType<Label>()
                .Any(label => label.Text.Contains(fragment, StringComparison.Ordinal));
            panel.Select(anchor);
            if (!check.Visible || check.ButtonPressed || field.EffectiveLevel <= 0 ||
                !HasDetails($"靈氣：有效 {field.EffectiveLevel} 階｜存量 {field.Available}/{field.Capacity}"))
                throw new InvalidOperationException("The live field or the default overlay state was not shown correctly");
            panel.Select(outside);
            if (HasDetails("靈氣：有效")) throw new InvalidOperationException("A familiar tile outside sight revealed live spirit stock");
            panel.Select(unknown);
            if (HasDetails("靈氣：有效")) throw new InvalidOperationException("Unknown terrain revealed live spirit stock");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            async Task<Color> Sample(CheckBox layer, HexCoord cell, bool enabled, Vector2 offset)
            {
                layer.ButtonPressed = enabled;
                canvas.CenterOn(cell);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                Vector2 target = canvas.GetGlobalRect().Position + canvas.Size / 2 + offset;
                using var image = viewport.GetTexture().GetImage();
                return image.GetPixel((int)target.X, (int)target.Y);
            }
            var spiritOffset = new Vector2(12, 8);
            if (await Sample(check, anchor, false, spiritOffset) == await Sample(check, anchor, true, spiritOffset) ||
                await Sample(check, outside, false, spiritOffset) != await Sample(check, outside, true, spiritOffset) ||
                await Sample(check, unknown, false, spiritOffset) != await Sample(check, unknown, true, spiritOffset) ||
                WorldCodec.Digest(sample) != digest)
                throw new InvalidOperationException("The spirit layer failed to distinguish observed cells or changed the world");
            GD.Print("MAP_SPIRIT_FIELD_PASS live_stock=true toggle=true known_remote_hidden=true unknown_hidden=true unchanged_world=true");
            check.ButtonPressed = false;
            if (!waterLayer.Visible || waterLayer.ButtonPressed)
                throw new InvalidOperationException("The freshwater layer is unavailable or enabled by default");
            var waterOffset = new Vector2(14, 13);
            string expectedWaterColor = FreshWater.At(map, anchor) switch
            {
                FreshWaterLevel.Abundant => "77d9f2",
                FreshWaterLevel.Ordinary => "a39ce9",
                _ => "9d897b"
            };
            var withoutWater = await Sample(waterLayer, anchor, false, waterOffset);
            var withWater = await Sample(waterLayer, anchor, true, waterOffset);
            if (withWater == withoutWater || withWater.ToHtml(false) != expectedWaterColor ||
                await Sample(waterLayer, outside, false, waterOffset) != await Sample(waterLayer, outside, true, waterOffset) ||
                await Sample(waterLayer, unknown, false, waterOffset) != await Sample(waterLayer, unknown, true, waterOffset) ||
                WorldCodec.Digest(sample) != digest)
                throw new InvalidOperationException("The freshwater layer showed the wrong grade, revealed hidden terrain, or changed the world");
            GD.Print("MAP_FRESHWATER_LAYER_PASS grade=true toggle=true known_remote_hidden=true unknown_hidden=true unchanged_world=true");
        }
        finally { viewport.QueueFree(); }
    }

    private async Task VerifyMapMealPose(HexMapCanvas canvas, WorldState original, HexCoord at)
    {
        var start = WorldCodec.Clone(original);
        var actor = start.Characters.Single(character => character.Id == start.ControlledCharacterId);
        var map = start.HexMap!;
        var destination = at.Neighbors().First(cell => HexNavigation.Path(map, at, cell)?.Count == 1 &&
            !HexNavigation.IsUnbridgedRiverCrossing(map, at, cell));
        if (Inventory.Balance(start, actor.Id, "food") == 0)
            start.Ledger.Add(new(start.NextSequence++, start.Clock.Tick, "map-meal-seed", "$genesis", actor.Id, "food", 1, "Genesis"));
        start.Time!.TravelRations = new() { Rules = start.Time.TravelRations!.Rules with { StepsPerRation = 1 } };
        canvas.ResetAvatarPosition();
        canvas.SetWorldPaused(true);
        canvas.Refresh(start, null);
        var simulation = new SimulationEngine(start);
        var trip = new ActionIntent("map-meal-trip", actor.Id, destination.ToString(), "travel", 1, 0,
            DecisionSource.Player, ActionKind.Travel);
        simulation.Submit(trip);
        long arrival = simulation.WorldTimeSeconds!.Value +
            HexNavigation.Duration(start, actor, trip.TargetId) * DiscreteTime.SecondsPerStep(start);
        simulation.AdvanceTo(arrival);
        var settled = simulation.Snapshot();
        if (!settled.Ledger.Any(row => row.ActionId == trip.Id && row.Reason == "TravelRationConsumed" && row.From == actor.Id))
            throw new InvalidOperationException("The map meal probe never consumed a real ration");
        var avatar = canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar");
        string digest = WorldCodec.Digest(settled);
        canvas.Refresh(settled, null);
        if (avatar.Animation.ToString() != "activity_eat" || avatar.IsPlaying())
            throw new InvalidOperationException("The real travel meal did not set a frozen meal pose while paused");
        VerifyPairedActivityFrames(avatar, "eat", actor.DemoAppearanceId!);
        int pausedFrame = avatar.Frame;
        await ToSignal(GetTree().CreateTimer(0.30), SceneTreeTimer.SignalName.Timeout);
        if (avatar.Frame != pausedFrame) throw new InvalidOperationException("A paused meal changed frame");
        canvas.SetWorldPaused(false);
        bool alternatePlayed = false;
        void RecordMealFrame()
        {
            if (avatar.Animation.ToString() == "activity_eat" && avatar.Frame == 1) alternatePlayed = true;
        }
        avatar.FrameChanged += RecordMealFrame;
        await ToSignal(GetTree().CreateTimer(0.65), SceneTreeTimer.SignalName.Timeout);
        avatar.FrameChanged -= RecordMealFrame;
        if (!alternatePlayed) throw new InvalidOperationException("Consuming the ration never played the alternate meal frame");
        canvas._Process(1);
        canvas.Refresh(settled, null);
        if (!avatar.Animation.ToString().StartsWith("idle_", StringComparison.Ordinal))
            throw new InvalidOperationException("Refreshing the settled meal replayed its pose");
        canvas.ResetAvatarPosition();
        canvas.Refresh(WorldCodec.Clone(settled), null);
        if (!avatar.Animation.ToString().StartsWith("idle_", StringComparison.Ordinal) || WorldCodec.Digest(settled) != digest)
            throw new InvalidOperationException("Restoring an already consumed ration replayed it or changed the game");
        canvas.ResetAvatarPosition();
        canvas.Refresh(original, null);
        GD.Print($"MAP_MEAL_POSE_PASS actual_ration=true paused=true expires=true same_snapshot_replay=false restored_replay=false appearance={actor.DemoAppearanceId} frames=2");
    }

    private static void VerifyPairedActivityFrames(AnimatedSprite2D avatar, string activity, string appearance)
    {
        string animation = "activity_" + activity;
        string atlas = appearance == "wanderer_male"
            ? "wanderer_activities_placeholder_v06.png" : "wanderer_female_activities_placeholder_v06.png";
        (Vector2 original, Vector2 alternate) = activity switch
        {
            "rest" => (new Vector2(0, 128), new Vector2(0, 640)),
            "eat" => (new Vector2(128, 128), new Vector2(128, 640)),
            "carry" => (new Vector2(256, 128), new Vector2(0, 768)),
            "cultivate" => (new Vector2(256, 0), new Vector2(128, 768)),
            _ => throw new ArgumentOutOfRangeException(nameof(activity))
        };
        if (avatar.SpriteFrames.GetFrameCount(animation) != 2 ||
            avatar.SpriteFrames.GetFrameTexture(animation, 0) is not AtlasTexture first ||
            avatar.SpriteFrames.GetFrameTexture(animation, 1) is not AtlasTexture second ||
            first.Region.Position != original || second.Region.Position != alternate ||
            first.Atlas != second.Atlas || !first.Atlas.ResourcePath.EndsWith("/" + atlas, StringComparison.Ordinal))
            throw new InvalidOperationException($"Wrong {activity} frames for {appearance}");
    }

    private async Task VerifyMapDeliveryPose(HexMapCanvas canvas, WorldState original, string? appearanceId = null)
    {
        var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
            .Single(item => item.Id == "sect-leader");
        var start = PlayableDemoScenario.Create("搬運視窗驗收", 73420, role, appearanceId: appearanceId);
        var actor = start.Characters.Single(character => character.Id == start.ControlledCharacterId);
        var sect = start.Organizations.Single(organization => organization.Id == actor.OrganizationId);
        if (Inventory.Balance(start, actor.Id, "herb") == 0)
            start.Ledger.Add(new(start.NextSequence++, start.Clock.Tick, "map-carry-goods", "$genesis", actor.Id, "herb", 1, "Genesis"));
        var simulation = new SimulationEngine(start);
        const string mission = "map-carry-mission";
        ActionIntent Command(ActionKind kind, string id) =>
            new(id, actor.Id, sect.Id, "herb", 1, 0, DecisionSource.Player, kind, MissionId: mission);
        simulation.Submit(Command(ActionKind.PublishMission, "map-carry-publish") with
        {
            MissionId = null, Offer = new(mission, 1, 1, start.Clock.Tick + 100, 1)
        });
        simulation.Step();
        simulation.Submit(Command(ActionKind.AcceptMission, "map-carry-accept"));
        simulation.Step();
        var delivery = Command(ActionKind.DeliverMission, "map-carry-deliver");
        simulation.Submit(delivery);
        simulation.AdvanceTo(simulation.WorldTimeSeconds!.Value);
        var pending = simulation.Snapshot();
        var task = pending.Time!.Deferred.Single(item => item.Intent.Id == delivery.Id);
        string digest = WorldCodec.Digest(pending);
        canvas.ResetAvatarPosition();
        canvas.SetWorldPaused(true);
        canvas.Refresh(pending, null);
        var avatar = canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar");
        if (avatar.Animation.ToString() != "activity_carry" || avatar.IsPlaying() ||
            avatar.SpriteFrames.GetFrameTexture("activity_carry", 0) is not AtlasTexture)
            throw new InvalidOperationException("Accepted delivery did not show the frozen cargo pose");
        string displayedAppearance = appearanceId ?? "wanderer_male";
        VerifyPairedActivityFrames(avatar, "carry", displayedAppearance);
        await VerifyMapWorkCycle(canvas, avatar, "activity_carry");
        GD.Print($"MAP_CARRY_CYCLE_PASS appearance={displayedAppearance} frames=2 real_delivery=true");
        Vector2 offset = avatar.Offset;
        Vector2 position = avatar.Position;
        avatar.Call("update_motion", Vector2.Left * 20, false);
        if (avatar.Animation.ToString() != "walk_left" || avatar.FlipH)
            throw new InvalidOperationException("The authored left walk was incorrectly mirrored");
        avatar.Call("update_activity", "carry", true);
        if (avatar.Animation.ToString() != "activity_carry" || !avatar.FlipH || avatar.IsPlaying() ||
            avatar.Offset != offset || avatar.Position != position)
            throw new InvalidOperationException("The paused left cargo pose lost its direction or foot anchor");
        avatar.Call("update_motion", Vector2.Right * 20, false);
        avatar.Call("update_activity", "carry", true);
        if (avatar.Animation.ToString() != "activity_carry" || avatar.FlipH || avatar.IsPlaying())
            throw new InvalidOperationException("Left-facing cargo mirroring persisted into a right-facing pose");
        if (appearanceId == "wanderer_female")
        {
            string[] poses = ["gather", "build", "cultivate", "rest", "eat", "carry", "pharmacy", "smith"];
            const string femaleAtlas = "res://assets/characters/animations/wanderer_female_activities_placeholder_v06.png";
            for (int index = 0; index < poses.Length; index++)
            {
                string animation = "activity_" + poses[index];
                if (!avatar.SpriteFrames.HasAnimation(animation) ||
                    avatar.SpriteFrames.GetFrameTexture(animation, 0) is not AtlasTexture tile ||
                    tile.Atlas.ResourcePath != femaleAtlas || tile.Region.Position != new Vector2(index % 3 * 128, index / 3 * 128))
                    throw new InvalidOperationException($"The female atlas omitted its expected {poses[index]} pose");
            }
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = canvas.GetViewport().GetTexture().GetImage();
            if (image.SavePng(ProjectSettings.GlobalizePath("user://world-avatar-female-delivery.png")) != Error.Ok)
                throw new IOException("Unable to capture the female delivery pose");
        }
        canvas.ResetAvatarPosition();
        var restored = WorldCodec.Deserialize(WorldCodec.Serialize(pending));
        canvas.Refresh(restored, null);
        if (avatar.Animation.ToString() != "activity_carry" || WorldCodec.Digest(restored) != digest)
            throw new InvalidOperationException("Restored delivery lost its carry pose or changed the world");
        var resumed = new SimulationEngine(restored);
        resumed.AdvanceTo(task.DueAtSeconds ?? task.DueTick * DiscreteTime.SecondsPerStep(restored));
        var settled = resumed.Snapshot();
        canvas.Refresh(settled, null);
        if (!avatar.Animation.ToString().StartsWith("idle_", StringComparison.Ordinal) ||
            settled.Deliveries.Count(receipt => receipt.ActionId == delivery.Id && receipt.Quantity == 1) != 1)
            throw new InvalidOperationException("Finished delivery did not settle once and return to the idle pose");
        canvas.ResetAvatarPosition();
        canvas.SetWorldPaused(false);
        canvas.Refresh(original, null);
        string marker = appearanceId == "wanderer_female" ? "MAP_FEMALE_ACTIVITY_POSES_PASS slots=8" : "MAP_DELIVERY_POSE_PASS";
        GD.Print($"{marker} accepted=true paused=true restored=true settled_once=true idle_after=true left_mirror=true");
    }

    private async Task VerifyMapAvatarFallback(SubViewport viewport, HexMapCanvas canvas, WorldState world)
    {
        var fallback = new HexMapCanvas { Size = viewport.Size, AvatarAppearance = "missing-demo-appearance" };
        viewport.AddChild(fallback);
        canvas.Hide();
        string digest = WorldCodec.Digest(world);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            fallback.Refresh(world, null);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = viewport.GetTexture().GetImage();
            var center = (Vector2I)fallback.PlayerScreenPosition + new Vector2I(-10, -9);
            var marker = image.GetPixel(center.X, center.Y);
            if (marker.R < 0.95f || marker.G < 0.75f || marker.B > 0.15f ||
                fallback.HasNode("WorldPlayerAvatar") || WorldCodec.Digest(world) != digest)
                throw new InvalidOperationException("Missing appearance did not use the map marker safely");
        }
        viewport.RemoveChild(fallback);
        fallback.QueueFree();
        canvas.Show();
        GD.Print("MAP_AVATAR_FALLBACK_PASS missing_appearance=true marker_visible=true repeat_refresh=true unchanged_world=true");
    }

    private static void VerifyMapAvatarCatchup(HexMapCanvas canvas, WorldState original, HexCoord origin)
    {
        var map = original.HexMap!;
        var town = map.Regional!.Regions[1].Town;
        var route = origin.Neighbors()
            .Where(cell => cell.R <= origin.R && map.Tiles.Any(tile => tile.Coord == cell && HexNavigation.Passable(tile)))
            .Select(cell => (First: cell, Tail: HexNavigation.Path(map, cell, town)))
            .First(pair => pair.Tail is { Count: >= 2 } && pair.First.DistanceTo(pair.Tail[1]) > 1);
        var simulation = new SimulationEngine(original);
        void Travel(HexCoord cell)
        {
            var world = simulation.Snapshot();
            var actor = world.Characters.Single(c => c.Id == world.ControlledCharacterId);
            var result = simulation.ExecutePlayerActivity(new($"avatar-catchup:{world.NextSequence}", actor.Id, cell.ToString(),
                "travel", 1, 0, DecisionSource.Player, ActionKind.Travel));
            if (!result.Accepted || simulation.Snapshot().Characters.Single(c => c.Id == actor.Id).HexPosition != cell)
                throw new InvalidOperationException($"Catch-up travel to {cell} failed: {result.Reason}");
        }

        Travel(route.First);
        canvas.Refresh(simulation.Snapshot(), null);
        var avatar = canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar");
        var walking = avatar.Animation.ToString();
        if (!walking.StartsWith("walk_", StringComparison.Ordinal) || walking == "walk_down")
            throw new InvalidOperationException($"Expected a visible step facing away from down, observed {walking}");
        Travel(route.Tail![0]);
        Travel(route.Tail[1]);
        var caughtUp = simulation.Snapshot();
        var digest = WorldCodec.Digest(caughtUp);
        canvas.Refresh(caughtUp, null);
        if (!avatar.Position.IsEqualApprox(canvas.PlayerScreenPosition) ||
            avatar.Animation.ToString() != "idle_" + walking[5..] || digest != WorldCodec.Digest(simulation.Snapshot()))
            throw new InvalidOperationException("A skipped walk reset its facing, lagged behind, or affected the world");
        canvas.ResetAvatarPosition();
        canvas.Refresh(original, null);
        GD.Print("MAP_AVATAR_CATCHUP_PASS batched_arrivals=true destination_aligned=true facing_retained=true unchanged_world=true");
    }

    private async Task VerifyMapAvatarPause(HexMapCanvas canvas, WorldState original, HexCoord at)
    {
        var moved = WorldCodec.Clone(original);
        var map = moved.HexMap!;
        var next = map.Tiles.First(tile => tile.Coord.IsAdjacentTo(at) && HexNavigation.Passable(tile)).Coord;
        int playerIndex = moved.Characters.FindIndex(character => character.Id == moved.ControlledCharacterId);
        moved.Characters[playerIndex] = moved.Characters[playerIndex] with
        {
            HexPosition = next,
            RegionId = RegionGeometry.At(map, next)!.Id,
            DemoLocationId = RegionGeometry.LocalPlace(map, next)
        };

        canvas.FollowPlayer = false;
        canvas.Refresh(original, null);
        var avatar = canvas.GetNode<AnimatedSprite2D>("WorldPlayerAvatar");
        canvas.Refresh(moved, null);
        canvas._Process(0.12);
        if (!avatar.IsPlaying() || !avatar.Animation.ToString().StartsWith("walk_", StringComparison.Ordinal) ||
            avatar.Position.IsEqualApprox(canvas.PlayerScreenPosition))
            throw new InvalidOperationException("Avatar did not begin an interpolated walk");

        canvas.SetWorldPaused(true);
        var frozen = (avatar.Position, avatar.Animation, avatar.Frame, avatar.FrameProgress);
        await ToSignal(GetTree().CreateTimer(0.16), SceneTreeTimer.SignalName.Timeout);
        if (avatar.IsPlaying() || frozen != (avatar.Position, avatar.Animation, avatar.Frame, avatar.FrameProgress))
            throw new InvalidOperationException("World pause did not freeze both animation and movement");

        canvas.SetWorldPaused(false);
        if (!avatar.IsPlaying() || frozen != (avatar.Position, avatar.Animation, avatar.Frame, avatar.FrameProgress))
            throw new InvalidOperationException("World resume restarted the walk");
        canvas._Process(1);
        if (!avatar.Position.IsEqualApprox(canvas.PlayerScreenPosition) ||
            !avatar.Animation.ToString().StartsWith("idle_", StringComparison.Ordinal))
            throw new InvalidOperationException("Resumed avatar did not finish walking");

        canvas.SetWorldPaused(true);
        canvas.Refresh(original, null);
        if (avatar.IsPlaying() || !avatar.Position.IsEqualApprox(canvas.PlayerScreenPosition))
            throw new InvalidOperationException("Manual step while paused left the avatar between cells");
        canvas.ResetAvatarPosition();
        canvas.Refresh(WorldCodec.Deserialize(WorldCodec.Serialize(moved)), null);
        if (avatar.IsPlaying() || !avatar.Position.IsEqualApprox(canvas.PlayerScreenPosition) ||
            !avatar.Animation.ToString().StartsWith("idle_", StringComparison.Ordinal))
            throw new InvalidOperationException("Restored paused avatar did not settle at its saved position");

        canvas.FollowPlayer = true;
        canvas.ResetAvatarPosition();
        canvas.SetWorldPaused(false);
        canvas.Refresh(original, null);
        GD.Print("MAP_AVATAR_PAUSE_PASS frozen_pose=true resumed_walk=true manual_step=true restored_pause=true");
    }
}
