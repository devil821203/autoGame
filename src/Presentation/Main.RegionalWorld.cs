using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private LineEdit regionalSeed=null!;
    private void CreateRegionalWorld()
    {
        try
        {
            if(!ulong.TryParse(regionalSeed.Text,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out ulong seed))throw new ArgumentException("Seed須為非負整數");
            var fresh=RegionalWorldScenario.Create(playerName.Text,seed);var replacement=new SimulationEngine(fresh);
            engine=replacement;pump=new(engine,TimeSpan.FromMilliseconds(250),autonomous:true);paused=true;developer.ResetHistory();actors.Clear();
            foreach(var actor in fresh.Characters)actors.AddItem(actor.Name);
            var tabs=(TabContainer)hexMap.GetParent();tabs.CurrentTab=tabs.GetTabIdxFromControl(hexMap);Render();
            notice.Text=$"R6a新世界：{fresh.HexMap!.Regional!.Regions.Count}地區／{fresh.HexMap.Tiles.Count}格，Seed {seed}；由地圖選擇地區與目的地，沿用旅行AP。";
        }
        catch(Exception error){notice.Text="R6a建立失敗，保留目前世界："+error.Message;}
    }
    private void VerifyKnownTravelDetour()
    {
        var state = HexWorldScenario.Create();
        var simulator = new SimulationEngine(state);
        var destination = new HexCoord(4, 3);
        HashSet<HexCoord> known = [new(2, 3), new(2, 4), new(3, 4), destination];
        var panel = new HexMapPanel { ReadWorld = simulator.Snapshot, ReadKnownCells = _ => known };
        AddChild(panel);
        try
        {
            ActionIntent? request = null;
            panel.Requested += intent => request = intent;
            panel.Select(new(3, 3));
            panel.Travel();
            if (request is not null) throw new InvalidOperationException("Unobserved shortcut was dispatched");
            for (int leg = 0; leg < known.Count; leg++)
            {
                var snapshot = simulator.Snapshot();
                var actor = snapshot.Characters.Single(c => c.Id == snapshot.ControlledCharacterId);
                if (actor.HexPosition == destination)
                {
                    if (leg < 2) throw new InvalidOperationException("Detour skipped its waypoint");
                    GD.Print($"KNOWN_DETOUR_PASS legs={leg} destination={destination}");
                    return;
                }
                request = null;
                panel.Select(destination);
                panel.Travel();
                if (request is null) throw new InvalidOperationException("Reachable known destination was refused");
                simulator.Submit(request);
                if (!simulator.Step().Any(result => result.Accepted && result.IntentId == request.Id))
                    throw new InvalidOperationException("Known waypoint command was rejected");
                while (true)
                {
                    var step = simulator.Snapshot();
                    var traveler = step.Characters.Single(c => c.Id == actor.Id);
                    if (traveler.HexPosition is not { } cell || !known.Contains(cell))
                        throw new InvalidOperationException("Detour entered an unknown cell");
                    if (!step.HexMap!.Journeys.Any(trip => trip.ActorId == actor.Id)) break;
                    simulator.Step();
                }
            }
            throw new InvalidOperationException("Known route failed to reach its destination");
        }
        finally { panel.QueueFree(); }
    }

    private void VerifyCornerTravel()
    {
        var config = GameConfiguration.Find();
        var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).First();
        var world = PlayableDemoScenario.Create("地圖角落旅行", 73419, role);
        var map = world.HexMap!;
        var corner = new HexCoord(0, 0);
        var start = new HexCoord(1, 0);
        if (!map.Tiles.Any(tile => tile.Coord == corner && HexNavigation.Passable(tile)) ||
            !map.Tiles.Any(tile => tile.Coord == start && HexNavigation.Passable(tile)))
            throw new InvalidOperationException("The corner travel fixture needs two passable cells");
        int index = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
        world.Characters[index] = world.Characters[index] with
        {
            HexPosition = start, RegionId = RegionGeometry.At(map, start)!.Id, DemoLocationId = RegionGeometry.LocalPlace(map, start)
        };
        var simulator = new SimulationEngine(world);
        var panel = new HexMapPanel { ReadWorld = simulator.Snapshot };
        AddChild(panel);
        try
        {
            panel.Requested += simulator.Submit;
            panel.Select(corner);
            panel.Travel();
            long ticks = HexNavigation.Duration(world, world.Characters[index], corner.ToString());
            simulator.AdvanceTo(ticks * DiscreteTime.SecondsPerStep(world));
            var expanded = simulator.Snapshot();
            panel.Refresh(expanded);
            var published = expanded.HexMap!.Regional!.Frontier!.Published;
            if (expanded.Characters[index].HexPosition != corner || published.Count != 2 ||
                panel.Canvas.KnownCells?.Contains(new HexCoord(-1, 0)) != true ||
                panel.Canvas.KnownCells?.Contains(new HexCoord(0, -1)) != true ||
                panel.Canvas.KnownCells?.Contains(new HexCoord(-16, 0)) != false)
                throw new InvalidOperationException("Corner travel did not discover both borders with limited visibility");
            GD.Print($"FRONTIER_CORNER_UI_PASS chunks={published.Count} tiles={expanded.HexMap.Tiles.Count} knowledge=true");
        }
        finally { panel.QueueFree(); }
    }

    private void RegionalWorldSmokeTest()
    {
        try
        {
            VerifyKnownTravelDetour();
            VerifyCornerTravel();
            CreateRegionalWorld();var initial=engine.Snapshot();var topology=initial.HexMap?.Regional??throw new Exception("R6a world not created");
            var destination=topology.Regions[1];
            var startingPlayer = initial.Characters.Single(a => a.Id == initial.ControlledCharacterId);
            var origin = HexNavigation.Position(initial.HexMap!, startingPlayer);
            hexMap.ReadKnownCells = world => HexTravelKnowledge.Observe(world, world.ControlledCharacterId);
            hexMap.Select(origin);
            hexMap.ChooseRegion(destination.Id);
            if (hexMap.Selection != origin)
                throw new Exception("W7 region shortcut revealed an unknown town");
            hexMap.Select(destination.Town);
            hexMap.Travel();
            if (hexMap.Canvas.KnownCells?.Contains(destination.Town) != false ||
                WorldCodec.Digest(engine.Snapshot()) != WorldCodec.Digest(initial))
                throw new Exception("W7 unknown destination was disclosed or submitted");
            hexMap.ReadKnownCells = null;
            hexMap.Refresh(initial);
            hexMap.ChooseRegion(destination.Id);hexMap.Travel();Render();
            var arrived=engine.Snapshot();var player=arrived.Characters.Single(a=>a.Id==arrived.ControlledCharacterId);
            if(player.RegionId!=destination.Id||player.HexPosition!=destination.Town||!paused)throw new Exception("R6a map travel did not arrive/pause");
            hexMap.ReadKnownCells = world => HexTravelKnowledge.Observe(world, world.ControlledCharacterId);
            hexMap.Refresh(arrived);
            var known = hexMap.Canvas.KnownCells ?? throw new Exception("W7 role knowledge missing");
            if (!known.Contains(destination.Town) || !known.Overlaps(origin.Neighbors()))
                throw new Exception("W7 travel did not reveal visited cells");
            var remembered = known.First(cell => cell.DistanceTo(destination.Town) > 1);
            hexMap.Select(remembered);
            if (!hexMap.FindChildren("*","Label",true,false).OfType<Label>().Any(label =>
                label.Text.Contains("親自到訪") && label.Text.Contains("目前無法觀察當地狀態")))
                throw new Exception("Remembered land exposed live information or lost its observation source");
            OpenMarketOrderWindow();
            if (marketBuy.Disabled || !marketBook.Text.StartsWith(destination.Id + "｜", StringComparison.Ordinal))
                throw new Exception("R6a arrival did not select the destination's order book");
            marketOrderWindow!.Hide();
            hexMap.ChooseSite("region:"+destination.Id+":settlement");hexMap.EnterSelectedSite();
            SaveSqlite();string path=lastSave??throw new Exception("R6a save missing");var saved=engine.Snapshot();LoadFromPath(path);
            if(WorldCodec.Digest(saved)!=WorldCodec.Digest(engine.Snapshot()))throw new Exception("R6a UI save changed world");
            if (!known.SetEquals(HexTravelKnowledge.Observe(engine.Snapshot(), player.Id)))
                throw new Exception("W7 SQLite load changed role knowledge");
            string digest=WorldCodec.Digest(engine.Snapshot());regionalSeed.Text="invalid";CreateRegionalWorld();
            if(WorldCodec.Digest(engine.Snapshot())!=digest||!notice.Text.Contains("建立失敗"))throw new Exception("Invalid seed reset world");
            GD.Print("REGIONAL_WORLD_UI_SMOKE_PASS: role knowledge, region map selection, real action-driven travel, local scene, SQLite, invalid seed isolation");GetTree().Quit();
        }
        catch(Exception error){GD.PrintErr("REGIONAL_WORLD_UI_SMOKE_FAIL: "+error);GetTree().Quit(1);}
    }
}
