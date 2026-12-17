using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class SiteScenePanel : VBoxContainer
{
    public Func<WorldState> ReadWorld { get; set; } = null!;
    public bool ObservationOnly { get; init; }
    public event Action? BackToMap;
    public event Action<string>? OpenService;
    public event Action<ActionIntent>? ConstructionRequested;
    public event Action<LocalConstructionSnapshot>? ConstructionRegistered;
    public event Func<string, LocalConstructionOffer, bool>? ConstructionOfferRequested;
    public event Func<string,IReadOnlyList<LocalConstructionOffer>,bool>? ConstructionBatchRequested;
    public event Func<string,string,bool>? ConstructionWithdrawalRequested;
    private readonly List<LocalBlueprint> batchDrafts=[];
    private readonly Button publishBatch=new();
    public string? ActiveSiteId { get; private set; }
    public int UnlockedSlots { get; private set; }
    private SceneSite? bound;
    private Label summary = null!;
    private Label selection = null!;
    private LocalSceneViewport siteViewport = null!;
    private readonly Button clanRoster = new() { Name = "ClanRoster", Text = "查看族譜", Visible = false };
    private readonly Window clanRosterWindow = new() { Name = "ClanRosterWindow", Transient = true, Exclusive = true, Visible = false };
    private readonly RichTextLabel clanRosterText = new() { Name = "ClanRosterText", SelectionEnabled = true, BbcodeEnabled = false };
    private HFlowContainer services = null!;
    private HFlowContainer constructionRow = null!;
    private HFlowContainer placementRow = null!;
    private readonly OptionButton definitionChoice=new(), worksiteChoice=new(), cellChoice=new(), facingChoice=new();
    private readonly SpinBox roomWidth=new(), roomDepth=new();
    private readonly CourtyardPlacementGrid placementGrid=new();
    private string[] definitionIds=[];
    private HexCoord[] worksiteCells=[];
    private LocalCell[] localCells=[];
    private OptionButton blueprintChoices = null!;
    private Label constructionStatus = null!;
    private Button startConstruction = null!;
    private Button cancelConstruction = null!;
    private Button publishConstruction = null!;
    private SpinBox constructionBenefit = null!;
    private string? constructionSiteId;
    private LocalConstruction? construction;
    private IReadOnlyList<LocalBlueprint> blueprints = [];
    public override void _Ready()
    {
        var row = new HFlowContainer(); AddChild(row);
        Add(row, "返回六角世界", () => BackToMap?.Invoke());
        row.AddChild(clanRoster);
        AddChild(clanRosterWindow);
        clanRosterWindow.AddChild(clanRosterText);
        clanRosterText.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        clanRosterWindow.CloseRequested += clanRosterWindow.Hide;
        clanRoster.Pressed += () =>
        {
            var world = ReadWorld();
            var site = world.HexMap?.Sites.SingleOrDefault(item => item.Id == ActiveSiteId);
            if (site is null || !SceneSites.CanEnter(world, site) || ClanMemberOrganization(world, site) is not { } clan) return;
            ShowClanRoster(world, clan);
            clanRosterWindow.PopupCentered(new(570, 390));
        };
        summary = new Label { Text = "請由世界地塊選單選擇場景，抵達入口後進入。", AutowrapMode = TextServer.AutowrapMode.WordSmart }; AddChild(summary);
        selection = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart }; AddChild(selection);
        services = new HFlowContainer { Visible = !ObservationOnly }; AddChild(services);
        placementRow=new HFlowContainer { Visible=false };
        AddChild(placementRow);
        cellChoice.Name="RoomAnchor";
        definitionChoice.Name="ConstructionDefinition";
        worksiteChoice.Name="Worksite";
        facingChoice.Name="RoomFacing";
        roomWidth.Name="RoomWidth";
        roomDepth.Name="RoomDepth";
        foreach(var (label,choice) in new[]{("建築",definitionChoice),("領地工址",worksiteChoice),("室內格",cellChoice),("入口朝向",facingChoice)})
        {
            placementRow.AddChild(new Label {Text=label});
            placementRow.AddChild(choice);
            choice.ItemSelected+=_=>InvalidateDraft();
        }
        foreach(string direction in new[]{"北","東","南","西"}) facingChoice.AddItem(direction);
        foreach(var (label,size) in new[]{("房間寬",roomWidth),("房間深",roomDepth)})
        {
            placementRow.AddChild(new Label {Text=label});
            placementRow.AddChild(size);
            size.MinValue=1;
            size.Step=1;
            size.Value=1;
            size.ValueChanged+=_=>InvalidateDraft();
        }
        Add(placementRow,"預覽藍圖",()=>PreviewPlacement());
        Add(placementRow,"加入批次",QueueBlueprint);
        publishBatch.Text="發布批次 (0)";
        publishBatch.Name="PublishBatch";
        publishBatch.Disabled=true;
        placementRow.AddChild(publishBatch);
        publishBatch.Pressed+=PublishBatch;
        Add(placementRow,"清空批次",ClearBatch);
        var roofs = new CheckBox { Name = "ShowCourtyardRoofs", Text = "顯示屋頂", ButtonPressed = true };
        var walls = new CheckBox { Name = "ShowCourtyardWalls", Text = "顯示牆面", ButtonPressed = true };
        roofs.Toggled += shown => placementGrid.SetBuildingLayers(shown, walls.ButtonPressed);
        walls.Toggled += shown => placementGrid.SetBuildingLayers(roofs.ButtonPressed, shown);
        placementRow.AddChild(roofs);
        placementRow.AddChild(walls);
        placementGrid.Name="PlacementGrid";
        placementGrid.TooltipText="拖曳兩個角落預覽房間。金色為庭院入口、灰色為施工用地、紫色為待施工工單。施工架的金點表示施工中。可關閉完工房間的屋頂與牆面以查看室內，橘色為房間入口，藍色為選取範圍。";
        placementRow.AddChild(placementGrid);
        placementGrid.Dragged+=PreviewRectangle;
        constructionRow = new HFlowContainer { Visible = false }; AddChild(constructionRow);
        blueprintChoices = new OptionButton(); constructionRow.AddChild(blueprintChoices);
        blueprintChoices.ItemSelected += _ => RefreshConstruction(ReadWorld());
        startConstruction = new Button { Text = "提交藍圖" }; constructionRow.AddChild(startConstruction);
        startConstruction.Pressed += SubmitBlueprint;
        cancelConstruction = new Button { Text = "取消施工" }; constructionRow.AddChild(cancelConstruction);
        cancelConstruction.Pressed += CancelBlueprint;
        constructionBenefit = new SpinBox { AllowGreater = true, AllowLesser = false, Prefix = "預期效益" };
        constructionBenefit.Name="ConstructionBenefit";
        constructionRow.AddChild(constructionBenefit);
        publishConstruction = new Button { Text = "發布施工工單" }; constructionRow.AddChild(publishConstruction);
        publishConstruction.Pressed += PublishBlueprint;
        constructionStatus = new Label { Name = "ConstructionStatus" }; constructionRow.AddChild(constructionStatus);
        siteViewport = new LocalSceneViewport { SizeFlagsVertical = SizeFlags.ExpandFill };
        AddChild(siteViewport);
    }
    private static void Add(Container row, string name, Action action)
    { var button = new Button { Text = name }; row.AddChild(button); button.Pressed += action; }
    public bool Enter(string id)
    {
        var world = ReadWorld(); var site = world.HexMap?.Sites.SingleOrDefault(s => s.Id == id);
        if (site is null || !SceneSites.CanEnter(world, site)) return false;
        ClearBatch();
        ActiveSiteId = id;
        var saved = SceneSites.ShowsDedicatedScene(world, id)
            ? world.HexMap?.LocalSites?.SingleOrDefault(layout => layout.SiteId == id) : null;
        if(saved is not null && !ObservationOnly)
        {
            if(world.HexMap?.Regional?.Frontier is not null)
            {
                var offers=world.HexMap.ConstructionOffers?.Where(o=>o.SiteId==id).Select(o=>o.Offer.Blueprint) ?? [];
                BindConstruction(id,new LocalConstruction(world,saved),saved.Blueprints.Concat(offers).DistinctBy(b=>b.Id).ToArray());
                SetPlacementOptions(world,site,saved);
            }
            else if(constructionSiteId!=id || construction is null)
                BindConstruction(id,new LocalConstruction(world,saved),saved.Blueprints);
        }
        Refresh(world);
        return true;
    }

    private void SetPlacementOptions(WorldState world,SceneSite site,LocalConstructionSnapshot layout)
    {
        var map=world.HexMap!;
        var org=world.Organizations.Single(o=>o.Id==site.OrganizationId);
        var definitions = map.BuildingDefinitions.Where(definition => definition.AllowsOrganization(org.Kind))
            .OrderBy(definition => definition.Id is DemoAttachedVillageRules.BuildingId or DemoCropRules.PlotId or DemoClinicRules.BuildingId)
            .ThenBy(definition => definition.Id, StringComparer.Ordinal).ToArray();
        definitionIds=definitions.Select(d=>d.Id).ToArray();
        definitionChoice.Clear();
        foreach(var definition in definitions) definitionChoice.AddItem(definition.Name);
        worksiteCells=map.Tiles.Where(t=>t.LocalOrganizationId==org.Id && HexNavigation.Passable(t) &&
            !map.Buildings.Any(b=>b.Coord==t.Coord && b.Status!=BuildingStatus.Cancelled))
            .OrderBy(t=>site.Anchor.DistanceTo(t.Coord)).ThenBy(t=>t.Coord.Q).ThenBy(t=>t.Coord.R).Select(t=>t.Coord).ToArray();
        worksiteChoice.Clear();
        foreach(var cell in worksiteCells) worksiteChoice.AddItem(cell.ToString());
        localCells=layout.Walkable.Where(cell=>cell!=layout.Entrance)
            .OrderByDescending(cell=>layout.Walkable.Contains(cell with {Y=cell.Y-1})).ToArray();
        int span=Math.Max(layout.Walkable.Max(c=>c.X)-layout.Walkable.Min(c=>c.X),
            layout.Walkable.Max(c=>c.Y)-layout.Walkable.Min(c=>c.Y))+1;
        roomWidth.MaxValue=roomDepth.MaxValue=span;
        cellChoice.Clear();
        foreach(var cell in localCells) cellChoice.AddItem($"({cell.X}, {cell.Y})");
        placementGrid.Bind(layout);
    }

    private void PreviewRectangle(LocalCell first,LocalCell last)
    {
        int left=Math.Min(first.X,last.X), right=Math.Max(first.X,last.X);
        int top=Math.Min(first.Y,last.Y), bottom=Math.Max(first.Y,last.Y);
        int facing=facingChoice.Selected;
        var anchor=new LocalCell(facing is 1 or 2 ? right : left,facing is 2 or 3 ? bottom : top);
        int width=facing%2==0 ? right-left+1 : bottom-top+1;
        int depth=facing%2==0 ? bottom-top+1 : right-left+1;
        InvalidateDraft();
        int index=Array.IndexOf(localCells,anchor);
        if(index<0 || width>roomWidth.MaxValue || depth>roomDepth.MaxValue)
        {
            blueprintChoices.Select(-1);
            RefreshConstruction(ReadWorld());
            constructionStatus.Text="拖曳範圍超出可施工地格。";
            return;
        }
        cellChoice.Select(index);
        roomWidth.Value=width;
        roomDepth.Value=depth;
        PreviewPlacement();
    }

    private void InvalidateDraft()
    {
        if(ActiveSiteId is not { } siteId || !placementRow.Visible || SelectedBlueprint is not { } selected) return;
        var world=ReadWorld();
        var map=world.HexMap!;
        var layout=map.LocalSites!.Single(s=>s.SiteId==siteId);
        var offers=map.ConstructionOffers?.Where(o=>o.SiteId==siteId).Select(o=>o.Offer.Blueprint) ?? [];
        var existing=layout.Blueprints.Concat(offers).DistinctBy(b=>b.Id).ToArray();
        if(existing.Any(b=>b.Id==selected.Id)) return;
        BindConstruction(siteId,new LocalConstruction(world,layout),existing);
        blueprintChoices.Select(-1);
        RefreshConstruction(world);
    }

    public bool PreviewPlacement()
    {
        if(!placementRow.Visible || ActiveSiteId is not { } siteId || definitionChoice.Selected<0 ||
            worksiteChoice.Selected<0 || cellChoice.Selected<0) return false;
        var w=ReadWorld();
        if(w.HexMap?.LocalSites?.SingleOrDefault(s=>s.SiteId==siteId) is not { } layout) return false;
        var cell=localCells[cellChoice.Selected];
        var entry=facingChoice.Selected switch
        {
            0=>cell with {Y=cell.Y-1},1=>cell with {X=cell.X+1},2=>cell with {Y=cell.Y+1},_=>cell with {X=cell.X-1}
        };
        var definition=definitionIds[definitionChoice.Selected];
        var worksite=worksiteCells[worksiteChoice.Selected];
        int inwardX=cell.X-entry.X, inwardY=cell.Y-entry.Y;
        var footprint=new List<LocalCell>();
        for(int depth=0;depth<(int)roomDepth.Value;depth++)
            for(int width=0;width<(int)roomWidth.Value;width++)
                footprint.Add(new(cell.X+depth*inwardX+width*inwardY,cell.Y+depth*inwardY-width*inwardX));
        var proposal=new LocalBlueprint($"blueprint:{siteId}:{w.NextSequence}:{definition}:{worksite.Q}:{worksite.R}:{cell.X}:{cell.Y}:{facingChoice.Selected}:{(int)roomWidth.Value}:{(int)roomDepth.Value}",
            definition,worksite,entry,footprint);
        var planner=new LocalConstruction(w,layout);
        var offers=w.HexMap.ConstructionOffers?.Where(o=>o.SiteId==siteId).Select(o=>o.Offer.Blueprint) ?? [];
        var existing=layout.Blueprints.Concat(offers).DistinctBy(b=>b.Id).ToArray();
        if(planner.Preview(w,proposal) is { } error)
        {
            BindConstruction(siteId,planner,existing);
            blueprintChoices.Select(-1);
            RefreshConstruction(w);
            constructionStatus.Text=error;
            return false;
        }
        BindConstruction(siteId,planner,existing.Where(b=>b.Id!=proposal.Id).Append(proposal).ToArray());
        blueprintChoices.Select(blueprints.Count-1);
        RefreshConstruction(w);
        return true;
    }
    public void BindConstruction(string siteId, LocalConstruction planner, IReadOnlyList<LocalBlueprint> choices)
    {
        constructionSiteId = siteId;
        construction = planner;
        blueprints = choices.ToArray();
        blueprintChoices.Clear();
        var world = ReadWorld();
        foreach (var blueprint in blueprints)
            blueprintChoices.AddItem(world.HexMap?.BuildingDefinitions.SingleOrDefault(d => d.Id == blueprint.DefinitionId)?.Name
                ?? blueprint.Id);
        RefreshConstruction(world);
    }

    private LocalBlueprint? SelectedBlueprint =>
        blueprintChoices.Selected >= 0 && blueprintChoices.Selected < blueprints.Count
            ? blueprints[blueprintChoices.Selected] : null;

    public void SubmitBlueprint()
    {
        var world = ReadWorld();
        if (construction is null || !constructionRow.Visible || SelectedBlueprint is not { } blueprint ||
            construction.ValidateProposal(world, blueprint, world.ControlledCharacterId, DecisionSource.Player, out var intent) is not null)
            return;
        ConstructionRequested?.Invoke(intent!);
        var submitted = ReadWorld();
        if (construction.Register(submitted, blueprint))
            ConstructionRegistered?.Invoke(construction.Snapshot());
        RefreshConstruction(submitted);
    }

    public void CancelBlueprint()
    {
        if (construction is null || !constructionRow.Visible || SelectedBlueprint is not { } blueprint) return;
        var world = ReadWorld();
        try
        {
            if(ActiveSiteId is { } siteId && world.HexMap?.ConstructionOffers?.Any(o=>o.SiteId==siteId && o.Offer.Blueprint.Id==blueprint.Id)==true)
            {
                if(ConstructionWithdrawalRequested?.Invoke(siteId,blueprint.Id)==true) Enter(siteId);
                else constructionStatus.Text="工單未撤回，請確認宗門權限與施工狀態。";
                return;
            }
            var intent = construction.RequestCancellation(world, blueprint.Id, "ui-local-cancel:" + world.NextSequence,
                world.ControlledCharacterId, DecisionSource.Player);
            ConstructionRequested?.Invoke(intent);
        }
        catch (InvalidOperationException error)
        {
            constructionStatus.Text = error.Message;
            return;
        }
        RefreshConstruction(ReadWorld());
    }

    public void PublishBlueprint() => PublishSelectedBlueprint(constructionBenefit.Value);

    private void QueueBlueprint()
    {
        if(!placementRow.Visible || SelectedBlueprint is not { } blueprint || batchDrafts.Any(b=>b.Id==blueprint.Id)) return;
        batchDrafts.Add(blueprint);
        publishBatch.Text=$"發布批次 ({batchDrafts.Count})";
        publishBatch.Disabled=false;
    }

    private void ClearBatch()
    {
        batchDrafts.Clear();
        publishBatch.Text="發布批次 (0)";
        publishBatch.Disabled=true;
    }

    private void PublishBatch()
    {
        if(!placementRow.Visible || ActiveSiteId is not { } siteId || batchDrafts.Count==0) return;
        if(constructionBenefit.Value<=0)
        {
            constructionStatus.Text="請設定正數預期效益。";
            return;
        }
        var offers=batchDrafts.Select(b=>new LocalConstructionOffer(b,constructionBenefit.Value)).ToArray();
        if(ConstructionBatchRequested?.Invoke(siteId,offers)!=true)
        {
            constructionStatus.Text="批次未發布；請檢查工址、占地與入口是否衝突。";
            return;
        }
        Enter(siteId);
        constructionStatus.Text=$"已發布 {offers.Length} 張施工工單。";
    }

    public bool PublishSelectedBlueprint(double expectedBenefit)
    {
        if (construction is null || !constructionRow.Visible || ActiveSiteId is not { } siteId ||
            SelectedBlueprint is not { } blueprint || !double.IsFinite(expectedBenefit) || expectedBenefit <= 0) return false;
        if (ConstructionOfferRequested?.Invoke(siteId, new(blueprint, expectedBenefit)) != true)
        {
            constructionStatus.Text = "工單未發布，請確認權限及藍圖";
            return false;
        }
        RefreshConstruction(ReadWorld());
        return true;
    }

    private void RefreshConstruction(WorldState world)
    {
        constructionRow.Visible = construction is not null && ActiveSiteId is { } siteId && siteId == constructionSiteId &&
            SceneSites.ShowsDedicatedScene(world, siteId);
        placementRow.Visible=constructionRow.Visible && world.HexMap?.Regional?.Frontier is not null &&
            world.HexMap.Sites.Any(site=>site.Id==ActiveSiteId && world.Organizations.Any(o=>o.Id==site.OrganizationId && o.LeaderId==world.ControlledCharacterId));
        placementGrid.ShowPreview(placementRow.Visible ? SelectedBlueprint : null);
        if(placementRow.Visible && world.HexMap!.LocalSites?.SingleOrDefault(s=>s.SiteId==ActiveSiteId) is { } layout)
            placementGrid.UpdateOccupancy(layout.Blueprints.Select(b=>(b, construction!.Status(world,b.Id))),
                world.HexMap.ConstructionOffers?.Where(o=>o.SiteId==ActiveSiteId).SelectMany(o=>o.Offer.Blueprint.Footprint) ?? [],world.Clock.Tick);
        if (!constructionRow.Visible || construction is null) return;
        if(SelectedBlueprint is not { } blueprint)
        {
            startConstruction.Disabled=publishConstruction.Disabled=cancelConstruction.Disabled=true;
            constructionStatus.Text=placementRow.Visible ? "選擇工址、室內格與入口後預覽。" : "目前沒有施工藍圖。";
            return;
        }
        var status = construction.Status(world, blueprint.Id);
        if (status is BuildingStatus.Constructing or BuildingStatus.Complete or BuildingStatus.Suspended)
            construction.Register(world, blueprint);
        var error = status is null
            ? construction.ValidateProposal(world, blueprint, world.ControlledCharacterId, DecisionSource.Player, out _) : null;
        startConstruction.Disabled = status is not null || error is not null;
        bool published = world.HexMap?.ConstructionOffers?.Any(o => o.Offer.Blueprint.Id == blueprint.Id) == true;
        publishConstruction.Disabled = status is not null || published;
        cancelConstruction.Text=published ? "撤回工單" : "取消施工";
        cancelConstruction.Disabled = !published && status is not (BuildingStatus.Constructing or BuildingStatus.Suspended);
        constructionStatus.Text = status switch
        {
            BuildingStatus.Constructing => ConstructionTime(world, blueprint.Id),
            BuildingStatus.Suspended => "暫停施工｜工址暫不可用",
            BuildingStatus.Complete => "已完工，可使用",
            BuildingStatus.Cancelled => "已取消",
            _ => published ? "工單已發布" :
                error ?? $"藍圖預覽｜占地 {blueprint.Footprint.Count} 格｜入口 ({blueprint.Entry.X}, {blueprint.Entry.Y})" +
                $"｜工期 {GameTimeDisplay.Duration(world, world.HexMap!.BuildingDefinitions.Single(definition => definition.Id == blueprint.DefinitionId).Ticks)}"
        };
        if(published && placementRow.Visible && world.HexMap!.Sites.Single(s=>s.Id==ActiveSiteId).OrganizationId is { } owner &&
            world.HexMap.BuildingDefinitions.Single(d=>d.Id==blueprint.DefinitionId).Materials is {Count:>0} costs)
        {
            var missing=new List<string>();
            foreach(var (item,required) in costs.OrderBy(p=>p.Key,StringComparer.Ordinal))
            {
                long shortage=required-Inventory.Balance(world,owner,item);
                if(shortage<=0) continue;
                decimal contracted=world.Missions.Where(m=>m.OrganizationId==owner && m.ResourceId==item && m.Status==MissionStatus.Active)
                    .Sum(m=>(decimal)m.Required-m.Delivered);
                string name=world.Items.Single(i=>i.Id==item).Name;
                missing.Add($"{name}缺 {shortage}（宗門待收 {contracted}）");
            }
            if(missing.Count>0) constructionStatus.Text+="｜"+string.Join("、",missing);
        }
    }

    private static string ConstructionTime(WorldState world, string blueprintId)
    {
        var task = world.Scheduled.SingleOrDefault(item => item.Intent.Id == blueprintId && item.Intent.Kind == ActionKind.ConstructBuilding);
        if (task is null) return "施工中";
        if (task.DueAtSeconds is { } seconds && world.Time?.DiscreteEvents is { } clock)
            return $"施工中｜預定剩餘 {Math.Max(0, seconds - clock.WorldTime)} 秒";
        return $"施工中｜預定剩餘 {GameTimeDisplay.Duration(world, Math.Max(0, task.DueTick - world.Clock.Tick))}";
    }
    private bool boundDedicated;

    public void Refresh(WorldState world)
    {
        var site = world.HexMap?.Sites.SingleOrDefault(s => s.Id == ActiveSiteId);
        if (site is null || !SceneSites.CanEnter(world, site))
        {
            clanRoster.Hide();
            clanRosterWindow.Hide();
            if (bound is not null) siteViewport.SetScene(null, Vector2.Zero, reset: false);
            foreach (var child in services.GetChildren()) { services.RemoveChild(child); child.QueueFree(); }
            bound = null; ActiveSiteId = null; UnlockedSlots = 0;
            RefreshConstruction(world);
            summary.Text = "尚未進入場景，或已離開入口；請從世界地塊選單重新進入。"; selection.Text = ""; return;
        }
        bool dedicated = SceneSites.ShowsDedicatedScene(world, site.Id);
        if (bound is null || boundDedicated != dedicated || bound.Id != site.Id || bound.MainLevel != site.MainLevel || !bound.Slots.SequenceEqual(site.Slots) || bound.Name != site.Name || bound.MainBuilding != site.MainBuilding || bound.Kind != site.Kind || bound.OrganizationId != site.OrganizationId)
        {
            if (dedicated)
            {
                var courtyard = site.Kind is SiteKind.MerchantGuild or SiteKind.School or SiteKind.Clan
                    ? new SiteCourtyard()
                    : GD.Load<PackedScene>($"res://Scenes/Areas/{site.Kind}Site.tscn").Instantiate<SiteCourtyard>();
                siteViewport.SetScene(courtyard, SiteCourtyard.SceneSize, reset: bound?.Id != site.Id);
                courtyard.Bind(site);
                courtyard.Selected += id => selection.Text = id == "main"
                    ? $"{site.MainBuilding} Lv.{site.MainLevel}｜此主建築只控制本場景建築格；升級操作尚未開放。"
                    : $"{site.Name}／建築格 {id}" + (placementRow.Visible ? "｜在施工選單選擇工址、房間尺寸與入口。" : "");
                courtyard.ExitRequested += () => BackToMap?.Invoke();
            }
            else
                siteViewport.SetScene(null, Vector2.Zero, reset: false);
            foreach (var child in services.GetChildren()) { services.RemoveChild(child); child.QueueFree(); }
            if (!dedicated) Add(services, "返回世界地圖", () => BackToMap?.Invoke());
            if (site.OrganizationId == "sect")
            {
                Add(services, "宗門任務", () => OpenService?.Invoke("missions"));
                Add(services, "宗門設施與兌換", () => OpenService?.Invoke("exchange"));
            }
            if (site.Id == "settlement:qingyun") Add(services, "青雲鎮市場", () => OpenService?.Invoke("market"));
            bound = site;
            boundDedicated = dedicated;
            selection.Text = dedicated ? "點主建築查看等級，點可用空地查看建築格。" : "";
        }
        UnlockedSlots = site.Slots.Count(s => s.RequiredLevel <= site.MainLevel);
        var clan = ClanMemberOrganization(world, site);
        clanRoster.Visible = clan is not null;
        if (clan is null) clanRosterWindow.Hide();
        else if (clanRosterWindow.Visible) ShowClanRoster(world, clan);
        var owner = world.Organizations.SingleOrDefault(o => o.Id == site.OrganizationId);
        RefreshConstruction(world);
        summary.Text = $"{site.Name}｜{SiteCourtyard.KindName(site.Kind)}｜主建築 Lv.{site.MainLevel}" +
            (dedicated ? $"｜可用格 {UnlockedSlots}/{site.Slots.Count}" : "");
        if (owner is not null)
            summary.Text += dedicated
                ? $"\n組織 {owner.Name}｜錢財 {Inventory.Balance(world, owner.Id, "spirit-stone")}"
                : $"\n組織 {owner.Name}";
        else if (world.Settlements.SingleOrDefault(settlement => settlement.SiteId == site.Id) is { } settlement)
            summary.Text += $"\n居民 {settlement.Population}｜建築 {settlement.Buildings.Count}";
    }

    private static OrganizationState? ClanMemberOrganization(WorldState world, SceneSite site) =>
        site.OrganizationId is { } owner && world.Characters.Single(actor => actor.Id == world.ControlledCharacterId).OrganizationId == owner
            ? world.Organizations.SingleOrDefault(organization => organization.Id == owner && organization.ClanIdentity is not null)
            : null;

    private void ShowClanRoster(WorldState world, OrganizationState organization)
    {
        var family = organization.ClanIdentity!;
        var lineage = world.ClanPeople!.Where(person => person.FamilyId == family.FamilyId)
            .OrderBy(person => person.Generation).ThenBy(person => person.Id, StringComparer.Ordinal).ToArray();
        var relatives = lineage.ToDictionary(person => person.Id, StringComparer.Ordinal);
        var characters = world.Characters.ToDictionary(actor => actor.Id, actor => actor.Name, StringComparer.Ordinal);
        string Display(DemoClanPerson person) =>
            person.CharacterId is { } id ? characters[id] : $"抽象親屬（{person.Id}）";
        string Parent(string id) => relatives.TryGetValue(id, out var relative) ? Display(relative) : "外族親屬";

        clanRosterWindow.Title = organization.Name + "族譜";
        var rows = lineage.Select(person =>
        {
            var parents = new[] { person.FirstParentId, person.SecondParentId }.OfType<string>().Select(Parent).ToArray();
            return $"第 {person.Generation + 1L} 代｜{Display(person)}" +
                (parents.Length == 0 ? "" : $"\n　親代 {string.Join("、", parents)}");
        });
        var creeds = world.DemoCreeds?.Definitions.Where(definition =>
            organization.CreedIds?.Contains(definition.Id, StringComparer.Ordinal) == true)
            .Select(definition => $"{definition.Name}｜{definition.Description}").ToArray();
        string creedDetails = creeds is { Length: > 0 } ? $"\n{string.Join("\n", creeds)}" : "";
        string content = $"家姓 {family.Surname}{creedDetails}\n\n" + string.Join("\n\n", rows);
        if (clanRosterText.Text != content) clanRosterText.Text = content;
    }
}
