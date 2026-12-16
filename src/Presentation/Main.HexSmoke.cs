using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private async void HexWorldSmokeTest()
    {
        try
        {
            CreateHexWorld();
            if (engine.Snapshot().HexMap is null) throw new InvalidOperationException("Hex scenario failed to create");
            var tabs = (TabContainer)hexMap.GetParent(); tabs.CurrentTab = tabs.GetTabIdxFromControl(hexMap);
            hexMap.Select(new(4, 2)); hexMap.Travel();
            if (!engine.Step().Single().Accepted) throw new InvalidOperationException("UI hex travel rejected");
            Render();
            string digest = WorldCodec.Digest(engine.Snapshot()); Save(); Load(); Render();
            if (WorldCodec.Digest(engine.Snapshot()) != digest) throw new InvalidOperationException("Hex travel save changed state");
            for (int n = 0; n < 20; n++) engine.Step();
            Render();
            if (!sectScene.Courtyard.PlayerPresent) throw new InvalidOperationException("Sect scene did not synchronize with hex arrival");
            await VerifySiteViewport(tabs);
            hexMap.Select(new(4, 3)); hexMap.Build();
            if (!engine.Step().Single().Accepted) throw new InvalidOperationException("UI construction rejected");
            Render(); hexMap.Cancel();
            if (!engine.Step().Single().Accepted) throw new InvalidOperationException("UI construction cancellation rejected");
            Render();
            // Permit actual canvas draw callbacks before quitting; no gameplay state advances here.
            digest = WorldCodec.Digest(engine.Snapshot());
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (WorldCodec.Digest(engine.Snapshot()) != digest) throw new InvalidOperationException("Drawing advanced simulation");
            await VerifyVisibleTravelRisk();
            await VerifyIndependentOrganizationFounding(tabs, OrganizationKind.MerchantGuild, "商會", "青溪商會");
            await VerifyIndependentOrganizationFounding(tabs, OrganizationKind.School, "門派", "青溪門派");
            await VerifyIndependentOrganizationFounding(tabs, OrganizationKind.Clan, "世家", "清河世家", "林");
            GD.Print("HEX_WORLD_UI_SMOKE_PASS: map, tile selection, travel, internal scene, construction/refund, save/load, draw without Tick advancement");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PrintErr("HEX_WORLD_UI_SMOKE_FAIL: " + error); GetTree().Quit(1); }
    }

    private async Task VerifyIndependentOrganizationFounding(TabContainer tabs, OrganizationKind kind, string label,
        string organizationName, string? clanSurname = null)
    {
        var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
            .Single(item => item.Id == "wanderer");
        var world = PlayableDemoScenario.Create("獨立創立視窗驗收", 73419, role);
        var map = world.HexMap!;
        string founder = world.ControlledCharacterId;
        int index = world.Characters.FindIndex(actor => actor.Id == founder);
        var local = map.Regional!.Regions[0];
        var cell = map.Tiles.First(tile => tile.PlaceId is null && tile.Settlement is null &&
            tile.LocalOrganizationId is null && HexNavigation.Passable(tile) && RegionGeometry.At(map, tile.Coord)?.Id == local.Id &&
            !world.Settlements.Any(settlement => settlement.Territory.Contains(tile.Coord)) &&
            !map.Buildings.Any(item => item.Coord == tile.Coord) &&
            SceneSites.AllowsIndependentCenter(tile.Coord, map.Sites.Select(site => site.Anchor))).Coord;
        var costs = world.OrganizationSiteRules!;
        world.Characters[index] = world.Characters[index] with { HexPosition = cell, RegionId = local.Id, DemoLocationId = cell.ToString() };
        world.Ledger.Add(new(world.NextSequence++, 0, "ui-founding-money", "$genesis", founder, "spirit-stone", costs.ConstructionStones, "Genesis"));
        world.Ledger.Add(new(world.NextSequence++, 0, "ui-founding-wood", "$genesis", founder, "wood", costs.ConstructionWood, "Genesis"));
        engine = new(world);
        tabs.CurrentTab = tabs.GetTabIdxFromControl(hexMap);
        hexMap.Select(cell);
        var type = (OptionButton)hexMap.FindChild("FoundingOrganizationType", true, false);
        var name = (LineEdit)hexMap.FindChild("FoundingOrganizationName", true, false);
        var surname = (LineEdit)hexMap.FindChild("FoundingClanSurname", true, false);
        var creed = (OptionButton)hexMap.FindChild("FoundingCreed", true, false);
        var submit = (Button)hexMap.FindChild("FoundIndependentOrganization", true, false);
        name.Text = string.Empty;
        surname.Text = string.Empty;
        int selected = Enumerable.Range(0, type.ItemCount).Single(choice => type.GetItemText(choice) == label);
        type.Select(selected);
        type.EmitSignal(OptionButton.SignalName.ItemSelected, selected);
        if (!submit.IsVisibleInTree() || !submit.Disabled)
            throw new InvalidOperationException("A valid home cell did not expose founding with a name requirement.");
        name.Text = organizationName;
        name.EmitSignal(LineEdit.SignalName.TextChanged, name.Text);
        if (surname.IsVisibleInTree() != (clanSurname is not null))
            throw new InvalidOperationException("The surname field did not follow organization template selection.");
        if (clanSurname is not null)
        {
            if (!submit.Disabled) throw new InvalidOperationException("The clan allowed founding with an empty surname.");
            surname.Text = clanSurname;
            surname.EmitSignal(LineEdit.SignalName.TextChanged, surname.Text);
            if (!creed.IsVisibleInTree()) throw new InvalidOperationException("The allowed fixed creed was absent at clan founding.");
            int bloodline = Enumerable.Range(1, creed.ItemCount - 1).Single(index => creed.GetItemText(index) == "血脈傳承");
            creed.Select(bloodline);
            creed.EmitSignal(OptionButton.SignalName.ItemSelected, bloodline);
        }
        if (submit.Disabled) throw new InvalidOperationException("The funded independent organization could not be founded.");
        submit.EmitSignal(Button.SignalName.Pressed);
        var created = engine.Snapshot();
        var organization = created.Organizations.Single(item => item.Founding is not null);
        if (organization.Kind != kind || organization.LeaderId != founder ||
            SceneSites.PlayerManagedSite(created)?.Anchor != cell || submit.IsVisibleInTree() ||
            Inventory.Balance(created, founder, "spirit-stone") != Inventory.Balance(world, founder, "spirit-stone") - costs.ConstructionStones ||
            Inventory.Balance(created, founder, "wood") != Inventory.Balance(world, founder, "wood") - costs.ConstructionWood)
            throw new InvalidOperationException("The map foundation did not establish the chosen organization or disable repeat founding.");
        if (clanSurname is not null)
        {
            Save();
            Load();
            var restored = engine.Snapshot();
            var lineage = restored.ClanPeople?.Single();
            var restoredClan = restored.Organizations.Single(item => item.Id == organization.Id);
            if (restoredClan.ClanIdentity?.Surname != clanSurname || restoredClan.CreedIds?.Single() != "bloodline-tradition" ||
                lineage?.Surname != clanSurname || lineage.CharacterId != founder)
                throw new InvalidOperationException("The clan surname and founder's lineage did not survive a save round trip.");
            GD.Print("HEX_FOUND_CLAN_PASS paid=true lineage_roundtrip=true");
        }
        var site = SceneSites.PlayerManagedSite(engine.Snapshot())!;
        hexMap.Select(cell);
        hexMap.EnterSelectedSite();
        var entered = engine.Snapshot();
        if (siteScene.ActiveSiteId != site.Id || tabs.CurrentTab != tabs.GetTabIdxFromControl(siteScene) ||
            entered.HexMap!.LocalSites?.Count(layout => layout.SiteId == site.Id) != 1)
            throw new InvalidOperationException("The regular map entrance did not prepare the founded organization's fixed courtyard.");
        string courtyardDigest = WorldCodec.Digest(entered);
        Save();
        Load();
        hexMap.Select(cell);
        hexMap.EnterSelectedSite();
        if (siteScene.ActiveSiteId != site.Id || courtyardDigest != WorldCodec.Digest(engine.Snapshot()))
            throw new InvalidOperationException("Loading and re-entering the founded courtyard changed its world or layout.");
        GD.Print($"HEX_FOUNDED_COURTYARD_PASS kind={kind} layout_roundtrip=true");
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        var roster = (Button)siteScene.FindChild("ClanRoster", true, false);
        if (roster.IsVisibleInTree() != (clanSurname is not null))
            throw new InvalidOperationException("The clan roster appeared at the wrong site.");
        if (clanSurname is not null)
        {
            string digest = WorldCodec.Digest(engine.Snapshot());
            roster.EmitSignal(Button.SignalName.Pressed);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var window = (Window)siteScene.FindChild("ClanRosterWindow", true, false);
            var contents = (RichTextLabel)window.FindChild("ClanRosterText", true, false);
            string founderName = engine.Snapshot().Characters.Single(actor => actor.Id == founder).Name;
            if (!window.Visible || !contents.Text.Contains("家姓 " + clanSurname, StringComparison.Ordinal) ||
                !contents.Text.Contains(founderName, StringComparison.Ordinal) || !contents.Text.Contains("血脈傳承", StringComparison.Ordinal) ||
                digest != WorldCodec.Digest(engine.Snapshot()))
                throw new InvalidOperationException("The clan roster did not show the recorded founder without changing the world.");
            window.Hide();
            GD.Print("HEX_CLAN_ROSTER_PASS opened=true read_only=true");
        }
        GD.Print($"HEX_FOUND_INDEPENDENT_PASS kind={kind} real_site=true paid=true");
    }

    private async Task VerifyVisibleTravelRisk()
    {
        var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
            .Single(item => item.Id == "wanderer");
        var world = PlayableDemoScenario.Create("旅行風險驗收", 73419, role);
        var map = world.HexMap!;
        map.DemoWildlifeDanger = map.DemoWildlifeDanger! with
        {
            Plains = 100,
            HuntEncounter = new(1, 100, 30, 4, 1, TravelMaximumChancePercent: 100)
        };
        var traveler = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
        var home = HexNavigation.Position(map, traveler);
        var wild = map.Tiles.First(tile => tile.Coord.IsAdjacentTo(home) && tile.Terrain == HexTerrain.Plains &&
            HexNavigation.Passable(tile) && !map.Sites.Any(site => site.Anchor == tile.Coord));
        var distant = map.Tiles.First(tile => tile.Coord.DistanceTo(home) > 1 && HexNavigation.Passable(tile));
        var tabs = (TabContainer)hexMap.GetParent();
        var panel = new HexMapPanel
        {
            ReadWorld = () => world,
            ReadKnownCells = snapshot => HexTravelKnowledge.Observe(snapshot, traveler.Id)
        };
        tabs.AddChild(panel);
        tabs.CurrentTab = tabs.GetTabIdxFromControl(panel);
        string digest = WorldCodec.Digest(world);
        panel.Select(wild.Coord);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        bool ShowsRisk() => panel.FindChildren("*", "Label", true, false).OfType<Label>()
            .Any(label => label.IsVisibleInTree() && label.Text.Contains("沿途單格最高狼襲機率 100%", StringComparison.Ordinal));
        if (!ShowsRisk()) throw new InvalidOperationException("Visible travel did not show the configured wolf encounter chance");
        panel.Select(distant.Coord);
        if (ShowsRisk() || WorldCodec.Digest(world) != digest)
            throw new InvalidOperationException("Travel preview exposed distant danger or advanced simulation");
        GD.Print("TRAVEL_RISK_UI_PASS nearby=true unseen_hidden=true unchanged_world=true");
        panel.QueueFree();
    }

    private async Task VerifySiteViewport(TabContainer tabs)
    {
        hexMap.ChooseSite("organization:sect");
        hexMap.EnterSelectedSite();
        if (tabs.CurrentTab != tabs.GetTabIdxFromControl(siteScene) || siteScene.ActiveSiteId != "organization:sect")
            throw new InvalidOperationException("Map entrance did not open the independent sect site");

        var state = engine.Snapshot();
        string digest = WorldCodec.Digest(state);
        var viewport = (ScrollContainer)siteScene.FindChild("CourtyardViewport", true, false);
        var zoom = (OptionButton)siteScene.FindChild("CourtyardZoom", true, false);
        var mainBuilding = viewport.FindChildren("*", "Button", true, false).OfType<Button>()
            .Single(button => button.Text.StartsWith("宗門大殿 ", StringComparison.Ordinal));
        zoom.Select(zoom.ItemCount - 1);
        zoom.EmitSignal(OptionButton.SignalName.ItemSelected, (long)zoom.Selected);
        await SettleSceneViewport();
        RevealSceneViewport(viewport);
        viewport.GetHScrollBar().Value = 150;
        viewport.EnsureControlVisible(mainBuilding);
        await SettleSceneViewport();
        var position = mainBuilding.GetGlobalRect().GetCenter();
        if (viewport.ScrollHorizontal <= 0 || !viewport.GetGlobalRect().HasPoint(position) ||
            !GetViewport().GetVisibleRect().HasPoint(position))
            throw new InvalidOperationException("Zoomed site building was not in the panned view");
        GetViewport().PushInput(new InputEventMouseMotion { Position = position });
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = position });
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = position });
        if (!siteScene.FindChildren("*", "Label", true, false).OfType<Label>()
                .Any(label => label.Text.Contains("此主建築只控制本場景建築格", StringComparison.Ordinal)))
            throw new InvalidOperationException("The zoomed site building stopped receiving click input");

        var actorIndex = state.Characters.FindIndex(actor => actor.Id == state.ControlledCharacterId);
        state.Characters[actorIndex] = state.Characters[actorIndex] with { HexPosition = new(3, 2) };
        siteScene.Refresh(state);
        if (siteScene.ActiveSiteId is not null || viewport.IsVisibleInTree() ||
            WorldCodec.Digest(engine.Snapshot()) != digest)
            throw new InvalidOperationException("The site view remained accessible after departure or affected the world");
        tabs.CurrentTab = tabs.GetTabIdxFromControl(hexMap);
        GD.Print("SITE_CAMERA_PASS normal_map_entrance=true zoom=true pan=true rendered_hotspot=true departure_hidden=true unchanged_world=true");
    }
}
