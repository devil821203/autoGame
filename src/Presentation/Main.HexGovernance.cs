using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private async void CheckW9Layout()
    {
        try
        {
            const string flag = "--w9-layout-output=";
            string output = OS.GetCmdlineUserArgs().Single(arg => arg.StartsWith(flag, StringComparison.Ordinal))[flag.Length..];
            OpenConstructionScenario(false);
            var world = engine.Snapshot();
            var map = world.HexMap!;
            var site = map.Sites.Single(s => s.Id == siteScene.ActiveSiteId);
            var scroll = GetChildren().OfType<ScrollContainer>().Single();
            var tabs = (TabContainer)hexMap.GetParent();
            async Task Capture(Control panel, string file)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                scroll.ScrollVertical += (int)panel.GetGlobalRect().Position.Y;
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (GetViewport().GetTexture().GetImage().SavePng(System.IO.Path.Combine(output, file)) != Error.Ok)
                    throw new InvalidOperationException("Cannot save layout screenshot.");
            }
            string size = $"{GetWindow().Size.X}x{GetWindow().Size.Y}";
            string initial = WorldCodec.Digest(world);
            await Capture(siteScene, $"site-{size}.png");
            var primary = siteScene.FindChildren("*", "Button", true, false).OfType<Button>()
                .Single(button => button.Text == "提交藍圖");
            if (!primary.IsVisibleInTree() || primary.Disabled || !GetViewport().GetVisibleRect().Encloses(primary.GetGlobalRect()))
                throw new InvalidOperationException("The construction action is outside the visible viewport.");
            tabs.CurrentTab = tabs.GetTabIdxFromControl(hexMap);
            var unknown = map.Tiles.First(t => t.Coord != site.Anchor &&
                t.Coord.DistanceTo(site.Anchor) > 1).Coord;
            hexMap.ReadKnownCells = w => HexTravelKnowledge.Observe(w, w.ControlledCharacterId);
            hexMap.Select(unknown);
            await Capture(hexMap, $"map-{size}.png");
            if (hexMap.Canvas.KnownCells?.Contains(unknown) != false ||
                !hexMap.FindChildren("*", "Label", true, false).OfType<Label>().Any(label => label.Text.EndsWith("未知")) ||
                WorldCodec.Digest(engine.Snapshot()) != initial)
                throw new InvalidOperationException("Map mask or scene switch mutated the world.");
            GD.Print("W9_LAYOUT_SMOKE_PASS: operable construction button, masked cell, scene switch, viewport captures " + size);
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr("W9_LAYOUT_SMOKE_FAIL: " + error);
            GetTree().Quit(1);
        }
    }
    private async void CheckTransferUi()
    {
        try
        {
            var world = LifeEventScenario.Create();
            var other = world.Time!.PlayerControl!.Rules.InitialCharacters.Single(id => id != world.ControlledCharacterId);
            int index = world.Characters.FindIndex(c => c.Id == other);
            world.Characters[index] = world.Characters[index] with { OrganizationId = "gang", Position = OrganizationPosition.Leader };
            world.MemberDuties.RemoveAll(duty => duty.ActorId == other);
            int gang = world.Organizations.FindIndex(o => o.Id == "gang");
            world.Organizations[gang] = world.Organizations[gang] with { LeaderId = other };
            var tile = world.HexMap!.Tiles.First(t => t.LocalOrganizationId == "sect" && t.PlaceId is null &&
                t.Settlement is null && !world.HexMap.Sites.Any(s => s.Anchor == t.Coord) &&
                !world.HexMap.Buildings.Any(b => b.Coord == t.Coord));
            engine = new SimulationEngine(world);
            paused = true;
            var tabs = (TabContainer)hexMap.GetParent();
            tabs.CurrentTab = tabs.GetTabIdxFromControl(hexMap);
            hexMap.Select(tile.Coord);
            Render();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

            Button Find(string label) => hexMap.FindChildren("*", "Button", true, false).OfType<Button>()
                .Single(button => button.Text == label);
            async Task Press(string label)
            {
                var button = Find(label);
                var scroll = GetChildren().OfType<ScrollContainer>().Single();
                scroll.EnsureControlVisible(button);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (!button.IsVisibleInTree() || button.Disabled ||
                    !GetViewport().GetVisibleRect().Grow(1).Encloses(button.GetGlobalRect()))
                    throw new InvalidOperationException($"Transfer control is not operable: {label}, visible={button.IsVisibleInTree()}, disabled={button.Disabled}, bounds={button.GetGlobalRect()}, viewport={GetViewport().GetVisibleRect()}");
                button.EmitSignal(BaseButton.SignalName.Pressed);
            }
            void Switch(string actorId)
            {
                if (!engine.SwitchControlledCharacter(actorId, true).Accepted)
                    throw new InvalidOperationException("Could not switch to the authorized leader.");
                Render();
            }
            string residents = System.Text.Json.JsonSerializer.Serialize(world.Characters);
            var ledger = world.Ledger.ToArray();
            await Press("提出移交");
            if (Find("確認移交").IsVisibleInTree() || SimulationEngine.PendingHexTransfer(engine.Snapshot(), tile.Coord) is null)
                throw new InvalidOperationException("Source can self-approve or offer is missing.");
            Switch(other);
            GetChildren().OfType<ScrollContainer>().Single().EnsureControlVisible(Find("拒絕移交"));
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            string? capture = OS.GetCmdlineUserArgs().SingleOrDefault(arg => arg.StartsWith("--w9-capture=", StringComparison.Ordinal));
            if (capture is not null && GetViewport().GetTexture().GetImage().SavePng(capture["--w9-capture=".Length..]) != Error.Ok)
                throw new InvalidOperationException("Could not save the W9 viewport screenshot.");
            await Press("拒絕移交");
            var rejected = engine.Snapshot();
            if (rejected.Events.Count(e => e.Kind == "HexControlDeclined") != 1 ||
                HexTerritoryState.ReadControl(rejected, tile.Coord)?.OrganizationId != "sect")
                throw new InvalidOperationException("Refusing a transfer changed control.");
            Switch("player");
            await Press("提出移交");
            Switch(other);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await Press("確認移交");
            var accepted = engine.Snapshot();
            string displayedOwner = accepted.Organizations.Single(o => o.Id == "gang").Name;
            if (HexTerritoryState.ReadControl(accepted, tile.Coord)?.OrganizationId != "gang" ||
                accepted.Events.Count(e => e.Kind == "HexControlTransferred") != 1 ||
                residents != System.Text.Json.JsonSerializer.Serialize(accepted.Characters) ||
                !ledger.SequenceEqual(accepted.Ledger) ||
                !hexMap.FindChildren("*", "Label", true, false).OfType<Label>()
                    .Any(label => label.Text.Contains("組織領地：" + displayedOwner, StringComparison.Ordinal)))
                throw new InvalidOperationException("Transfer changed ownership outside the map or failed to settle.");
            string path = ProjectSettings.GlobalizePath("user://w9-transfer-" + Guid.NewGuid().ToString("N") + ".sqlite");
            var store = new Cultivation.Persistence.SqliteWorldStore();
            store.Save(path, accepted);
            if (WorldCodec.Digest(store.Load(path)) != WorldCodec.Digest(accepted))
                throw new InvalidOperationException("Transfer record did not survive SQLite.");
            GD.Print("W9_TRANSFER_SMOKE_PASS: two leaders, rejection, confirmation, viewport buttons, residents, assets and SQLite");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr("W9_TRANSFER_SMOKE_FAIL: " + error);
            GetTree().Quit(1);
        }
    }
    private void EstablishSelectedHexSite(HexCoord cell)
    {
        var world = engine.Snapshot();
        var actor = world.Characters.Single(c => c.Id == world.ControlledCharacterId);
        var template = world.HexMap?.Sites.FirstOrDefault(s => s.OrganizationId == actor.OrganizationId && s.OrganizationId is not null);
        string id = "outpost:" + actor.OrganizationId + ":" + cell + ":" + world.NextSequence;
        bool established = template is not null && engine.EstablishHexSite(
            template with { Id = id, Name = template.Name + "分處", Anchor = cell },
            "establish:" + id, actor.Id);
        notice.Text = established ? "據點已建立。" : "無法在此建立據點。";
        Render();
    }

    private void CloseSelectedHexSite(string siteId)
    {
        var world = engine.Snapshot();
        var error = engine.CloseHexSite(siteId, "close:" + siteId, world.ControlledCharacterId);
        notice.Text = error ?? "據點已關閉。";
        Render();
    }

    private void CheckSiteGovernanceUi()
    {
        try
        {
            OpenConstructionScenario(false);
            var world = engine.Snapshot();
            var map = world.HexMap!;
            var actor = world.Characters.Single(c => c.Id == world.ControlledCharacterId);
            var origin = HexNavigation.Position(map, actor);
            var target = map.Tiles.First(tile => tile.Coord.IsAdjacentTo(origin) &&
                tile.LocalOrganizationId == actor.OrganizationId && HexNavigation.Passable(tile) &&
                !map.Sites.Any(s => s.Anchor == tile.Coord));
            if (!engine.ExecutePlayerActivity(new("w9-site-outbound", actor.Id, target.Coord.ToString(), "travel",
                1, 0, DecisionSource.Player, ActionKind.Travel)).Accepted)
                throw new InvalidOperationException("Could not travel to the site.");
            hexMap.Select(target.Coord);
            hexMap.EstablishSelectedSite();
            var established = engine.Snapshot();
            var site = established.HexMap!.Sites.Single(s => s.Anchor == target.Coord && s.OrganizationId == actor.OrganizationId);
            hexMap.ChooseSite(site.Id);
            hexMap.CloseSelectedSite();
            if (!engine.Snapshot().HexMap!.Sites.Any(s => s.Id == site.Id))
                throw new InvalidOperationException("Occupied site was closed.");
            if (!engine.ExecutePlayerActivity(new("w9-site-return", actor.Id, origin.ToString(), "travel",
                1, 0, DecisionSource.Player, ActionKind.Travel)).Accepted)
                throw new InvalidOperationException("Could not evacuate the site.");
            long balance = Inventory.Balance(engine.Snapshot(), actor.OrganizationId!, "spirit-stone");
            hexMap.ChooseSite(site.Id);
            hexMap.CloseSelectedSite();
            var closed = engine.Snapshot();
            if (closed.HexMap!.Sites.Any(s => s.Id == site.Id) ||
                !closed.HexMap.NodeHistory!.Any(node => node.Id == site.Id && node.ClosedAt is not null) ||
                Inventory.Balance(closed, actor.OrganizationId!, "spirit-stone") != balance)
                throw new InvalidOperationException("Site closure lost history or stock.");
            GD.Print("W9_GOVERNANCE_SMOKE_PASS: site establishment, occupied closure rejection, evacuation and closure");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr("W9_GOVERNANCE_SMOKE_FAIL: " + error);
            GetTree().Quit(1);
        }
    }
}
