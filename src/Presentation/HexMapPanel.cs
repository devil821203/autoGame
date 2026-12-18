using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class HexMapPanel : VBoxContainer
{
    internal const int NormalSightRadius = ExplorationIntelligence.PlayerSight;
    public Func<WorldState> ReadWorld { get; set; } = null!;
    public Func<WorldState, IReadOnlySet<HexCoord>>? ReadKnownCells { get; set; }
    public event Action<ActionIntent>? Requested;
    public event Action? EnterSect;
    public event Action<string>? EnterSite;
    public event Action<HexCoord>? EstablishSiteRequested;
    public event Action<HexCoord, OrganizationKind, string, string?, IReadOnlyList<string>?>? OrganizationFoundingRequested;
    public event Action<string>? CloseSiteRequested;
    public event Action<HexCoord, string>? TransferOffered;
    public event Action<HexCoord, bool>? TransferResponded;
    private OptionButton transferRecipient = null!;
    private Button transferOffer = null!, transferAccept = null!, transferDecline = null!;
    private string[] transferIds = [];
    private OptionButton siteChoices = null!;
    private Button siteEnter = null!;
    private Button siteEstablish = null!;
    private Button siteClose = null!;
    private HFlowContainer foundingRow = null!;
    private LineEdit foundingName = null!;
    private LineEdit foundingSurname = null!;
    private OptionButton foundingCreed = null!;
    private OrganizationCreedDefinition[] foundingCreeds = [];
    private OptionButton foundingType = null!;
    private Button foundOrganization = null!;
    private readonly (OrganizationKind Kind, string Name)[] foundingTypes = DemoOrganizationFounding.Choices.ToArray();
    private List<string> siteIds = [];
    private OptionButton regions=null!;
    private List<string> regionIds=[];
    private CheckBox followBox=null!;
    private CheckBox knowledgeBox = null!;
    private CheckBox spiritLayer = null!;
    private CheckBox requireTravelRations = null!;
    public HexCoord? Selection { get; private set; }
    private HexMapCanvas canvas = null!;
    private Label details = null!;
    private Label reason = null!;
    private Button travel = null!;
    private Button hunt = null!;
    private Button forage = null!;
    private Button cropWork = null!;
    private Button villageResidence = null!;
    private Button openPrivateClinic = null!;
    private HFlowContainer homeStorageRow = null!;
    private OptionButton homeStorageItem = null!;
    private SpinBox homeStorageQuantity = null!;
    private Button homeStore = null!, homeTake = null!;
    private string[] storageItemIds = [];
    private Button spiritMine = null!;
    private Button enter = null!;
    private Button build = null!;
    private Button cancel = null!;
    private OptionButton definitions = null!;
    private List<string> definitionIds = [];
    private FoldableContainer? observedTile;
    private HFlowContainer layerControls = null!;
    private Button? nearestTown;
    private HexCoord? nearestTownCell;
    public HexMapCanvas Canvas => canvas;
    public override void _Ready()
    {
        AddChild(new Label { Text = ObservationOnly
            ? "區域地圖｜左鍵查看、滾輪縮放｜解除跟隨後可中鍵拖曳"
            : "六角世界｜左鍵選地塊、滾輪縮放、中鍵拖曳｜青／橙／紅：宗門／幫派／山寨" });
        if (ObservationOnly)
        {
            var orientation = new HBoxContainer();
            AddChild(orientation);
            nearestTown = Add(orientation, "附近沒有已知城鎮", () =>
            {
                if (nearestTownCell is { } cell && Locate(cell)) observedTile?.Expand();
            });
            nearestTown.Name = "NearestKnownTown";
            nearestTown.TooltipText = "選取城鎮並將地圖置中";
        }
        var transferRow = new HFlowContainer();
        AddChild(transferRow);
        var row = new HFlowContainer(); AddChild(row);
        layerControls = row;
        var follow = new CheckBox { Text = "視角跟隨主角色（關閉後可中鍵拖曳）", ButtonPressed = true }; followBox=follow;row.AddChild(follow);
        follow.Toggled += enabled => { canvas.FollowPlayer = enabled; Refresh(ReadWorld()); };
        regions=new OptionButton();row.AddChild(regions);regions.ItemSelected+=index=>ChooseRegion(regionIds[(int)index]);
        AddBookmarkControls(row);
        CheckBox AddLayer(string label, Action<bool> toggle, bool enabled = true)
        {
            var check = new CheckBox { Text = label, ButtonPressed = enabled };
            row.AddChild(check);
            check.Toggled += visible => { toggle(visible); canvas.QueueRedraw(); };
            return check;
        }
        if (!ObservationOnly) AddLayer("地形", visible => canvas.ShowTerrain = visible);
        var freshwaterLayer = AddLayer("淡水", visible => canvas.ShowFreshWater = visible, enabled: false);
        freshwaterLayer.Name = "FreshWaterLayer";
        freshwaterLayer.TooltipText = "視野內的地塊淡水等級｜亮藍：充沛　紫藍：一般　褐灰：缺乏";
        AddLayer("天氣效果", visible => canvas.ShowWeather = visible);
        AddLayer("資源", visible => canvas.ShowResources = visible);
        AddLayer("怪物", visible => canvas.ShowMonsters = visible);
        spiritLayer = AddLayer("靈氣", visible => canvas.ShowSpiritField = visible, enabled: false);
        spiritLayer.Name = "SpiritFieldLayer";
        spiritLayer.Visible = false;
        var influenceLayer = new CheckBox { Text = "影響力", ButtonPressed = true };
        row.AddChild(influenceLayer);
        influenceLayer.Toggled += visible => { canvas.ShowInfluence = visible; Refresh(ReadWorld()); };
        var controlLayer = new CheckBox { Text = "領地", ButtonPressed = true };
        var routeLayer = new CheckBox { Text = "路線", ButtonPressed = true };
        row.AddChild(controlLayer); row.AddChild(routeLayer);
        knowledgeBox = new CheckBox { Text = "角色情報" };
        row.AddChild(knowledgeBox);
        knowledgeBox.Toggled += _ => Refresh(ReadWorld());
        controlLayer.Toggled += visible => { canvas.ShowControl = visible; canvas.QueueRedraw(); };
        routeLayer.Toggled += visible => { canvas.ShowRoutes = visible; canvas.QueueRedraw(); };
        requireTravelRations = new CheckBox
        {
            Name = "RequireTravelRations", Text = "口糧足量再出發", Visible = false,
            TooltipText = "出發前核對本次已知路段的口糧。缺糧時先自行補給。"
        };
        row.AddChild(requireTravelRations);
        requireTravelRations.Toggled += _ => Refresh(ReadWorld());
        travel = Add(row, "旅行至選取地塊", Travel);
        enter = Add(row, "舊版青雲宗操作場景", () => EnterSect?.Invoke());
        hunt = Add(row, "狩獵小型獵物", HuntSmallGame);
        forage = Add(row, "採集野生食物", GatherWildFood);
        cropWork = Add(row, "播種", WorkCrop);
        cropWork.Visible = false;
        villageResidence = Add(row, "入住附屬村落", ChangeVillageResidence);
        villageResidence.Visible = false;
        openPrivateClinic = Add(row, "設立私人診間", OpenPrivateClinic);
        openPrivateClinic.Visible = false;
        homeStorageRow = new HFlowContainer { Visible = false };
        AddChild(homeStorageRow);
        homeStorageItem = new OptionButton();
        homeStorageQuantity = new SpinBox { MinValue = 1, MaxValue = 40, Value = 1, Step = 1 };
        homeStorageRow.AddChild(homeStorageItem);
        homeStorageRow.AddChild(homeStorageQuantity);
        homeStore = Add(homeStorageRow, "存放物品", () => ChangeHomeStorage(withdraw: false));
        homeTake = Add(homeStorageRow, "領回物品", () => ChangeHomeStorage(withdraw: true));
        homeStorageItem.ItemSelected += _ => Refresh(ReadWorld());
        homeStorageQuantity.ValueChanged += _ => Refresh(ReadWorld());
        spiritMine = Add(row, "開採靈石", MineSpiritStone);
        spiritMine.Name = "MineSpiritDeposit";
        siteChoices = new OptionButton(); row.AddChild(siteChoices);
        siteChoices.ItemSelected += _ => Refresh(ReadWorld());
        siteEnter = Add(row, "進入選取場景", EnterSelectedSite);
        siteEstablish = Add(row, "建立組織據點", EstablishSelectedSite);
        siteClose = Add(row, "關閉選取據點", CloseSelectedSite);
        foundingRow = new HFlowContainer { Visible = false };
        AddChild(foundingRow);
        foundingType = new OptionButton { Name = "FoundingOrganizationType" };
        foreach (var option in foundingTypes) foundingType.AddItem(option.Name);
        foundingName = new LineEdit { Name = "FoundingOrganizationName", PlaceholderText = "組織名稱", MaxLength = 32 };
        foundingName.CustomMinimumSize = new(140, 0);
        foundingSurname = new LineEdit { Name = "FoundingClanSurname", PlaceholderText = "家姓", MaxLength = 8, Visible = false };
        foundingSurname.CustomMinimumSize = new(70, 0);
        foundingCreed = new OptionButton { Name = "FoundingCreed", Visible = false };
        foundingRow.AddChild(foundingType);
        foundingRow.AddChild(foundingName);
        foundingRow.AddChild(foundingSurname);
        foundingRow.AddChild(foundingCreed);
        foundOrganization = Add(foundingRow, "創立獨立組織", () =>
        {
            if (Selection is { } cell && foundingType.Selected >= 0)
                OrganizationFoundingRequested?.Invoke(cell, foundingTypes[foundingType.Selected].Kind,
                    foundingName.Text, foundingSurname.Visible ? foundingSurname.Text : null, SelectedCreed());
        });
        foundOrganization.Name = "FoundIndependentOrganization";
        foundingType.ItemSelected += _ => RefreshFounding(ReadWorld());
        foundingName.TextChanged += _ => RefreshFounding(ReadWorld());
        foundingSurname.TextChanged += _ => RefreshFounding(ReadWorld());
        foundingCreed.ItemSelected += _ => RefreshFounding(ReadWorld());
        transferRecipient = new OptionButton(); transferRow.AddChild(transferRecipient);
        transferOffer = Add(transferRow, "提出移交", () => {
            if (Selection is { } cell && transferRecipient.Selected is var index && index >= 0 && index < transferIds.Length)
                TransferOffered?.Invoke(cell, transferIds[index]);
        });
        transferAccept = Add(transferRow, "確認移交", () => Respond(true));
        transferDecline = Add(transferRow, "拒絕移交", () => Respond(false));
        definitions = new OptionButton(); row.AddChild(definitions); definitions.ItemSelected += _ => Refresh(ReadWorld());
        build = Add(row, "宗門興建", Build); cancel = Add(row, "取消選取地塊施工", Cancel);
        details = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        reason = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        canvas = new HexMapCanvas();
        if (ObservationOnly)
        {
            canvas.SizeFlagsVertical = SizeFlags.ExpandFill;
            AddChild(canvas);
            var plot = new FoldableContainer { Title = "地塊資訊" };
            observedTile = plot;
            AddChild(plot);
            plot.AddChild(details);
            plot.Fold();
            AddChild(reason);
            reason.Hide();
        }
        else
        {
            AddChild(details);
            AddChild(reason);
            AddChild(canvas);
        }
        canvas.Selected += Select;
    }
    private static Button Add(Container row, string text, Action action)
    { var button = new Button { Text = text }; row.AddChild(button); button.Pressed += action; return button; }
    public void Select(HexCoord coord)
    {
        Selection = coord;
        observedTile?.Expand();
        Refresh(ReadWorld());
    }

    public void FocusControlledActor()
    {
        followBox.ButtonPressed = true;
        canvas.FollowPlayer = true;
        Refresh(ReadWorld());
    }

    public void AttachHudLayers(Container container) => layerControls.Reparent(container, false);

    public void ResetObservation(WorldState world)
    {
        Selection = null;
        observedTile?.Fold();
        followBox.SetPressedNoSignal(true);
        canvas.FollowPlayer = true;
        Refresh(world);
    }

    internal static string DescribePlace(WorldState world, HexCoord cell)
    {
        if (world.HexMap is not { } map) return "地點未知";
        var tile = map.Tiles.FirstOrDefault(item => item.Coord == cell);
        if (tile is null) return "地點未知";
        var site = PrimaryPlace(SceneSites.At(world, cell));
        var area = RegionGeometry.At(map, cell)?.Name;
        string terrain = tile.Terrain switch
        {
            HexTerrain.Ocean => "海洋", HexTerrain.Lake => "湖泊", HexTerrain.Desert => "沙漠",
            _ when tile.Mountain => "山地", _ when tile.Forest => "森林", _ => "平原"
        };
        var place = site is null ? "野外" : $"{site.Name}（{SiteCourtyard.KindName(site.Kind)}）";
        return $"{(area is null ? "" : area + "｜")}{place}｜{terrain}｜({cell.Q}, {cell.R})";
    }

    internal static SceneSite? PrimaryPlace(IEnumerable<SceneSite> sites) =>
        sites.OrderByDescending(site => site.Kind is SiteKind.City or SiteKind.Town or SiteKind.Village).FirstOrDefault();

    private void RefreshFounding(WorldState world)
    {
        foundingRow.Visible = Selection is { } cell && DemoOrganizationFounding.CanOffer(world, cell);
        if (!foundingRow.Visible || Selection is not { } position || foundingType.Selected < 0) return;
        var kind = foundingTypes[foundingType.Selected].Kind;
        foundingSurname.Visible = kind == OrganizationKind.Clan;
        var founder = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
        var eligible = world.DemoCreeds?.Eligible(kind, founder.Reputation).ToArray() ?? [];
        if (!foundingCreeds.Select(creed => creed.Id).SequenceEqual(eligible.Select(creed => creed.Id)))
        {
            foundingCreeds = eligible;
            foundingCreed.Clear();
            foundingCreed.AddItem("不選擇信條");
            foreach (var creed in foundingCreeds)
            {
                foundingCreed.AddItem(creed.Name);
                foundingCreed.SetItemTooltip(foundingCreed.ItemCount - 1,
                    $"{creed.Description}\n信條容量 {creed.CapacityCost}/{world.DemoCreeds!.Capacity[kind]}");
            }
            foundingCreed.Select(0);
        }
        foundingCreed.Visible = foundingCreeds.Length > 0;
        string? error = DemoOrganizationFounding.Validate(world, world.ControlledCharacterId, position,
            kind, foundingName.Text, foundingSurname.Visible ? foundingSurname.Text : null, SelectedCreed());
        foundOrganization.Disabled = error is not null;
        foundOrganization.TooltipText = error ?? "由本人支付建舵費用，僅取得當前一格作為起始據點。";
    }

    private IReadOnlyList<string>? SelectedCreed() =>
        foundingCreed.Visible && foundingCreed.Selected > 0 ? [foundingCreeds[foundingCreed.Selected - 1].Id] : null;
    private void Respond(bool accept)
    {
        if (Selection is { } cell && CanInspect(ReadWorld(), cell)) TransferResponded?.Invoke(cell, accept);
    }

    private void RefreshTransfer(WorldState world, HexTile? tile)
    {
        var actor = world.ControlledCharacterId;
        var offer = tile is null ? null : SimulationEngine.PendingHexTransfer(world, tile.Coord);
        var choices = tile?.LocalOrganizationId is { } owner &&
            world.Organizations.Any(org => org.Id == owner && org.LeaderId == actor)
            ? world.Organizations.Where(org => org.Id != owner && org.LeaderId is not null).ToArray() : [];
        if (!transferIds.SequenceEqual(choices.Select(org => org.Id)))
        {
            transferIds = choices.Select(org => org.Id).ToArray();
            transferRecipient.Clear();
            foreach (var organization in choices) transferRecipient.AddItem(organization.Name);
        }
        transferRecipient.Visible = transferOffer.Visible = choices.Length > 0;
        transferOffer.Disabled = offer is not null;
        transferAccept.Visible = offer?.ToLeaderId == actor;
        transferDecline.Visible = offer is not null && (offer.ToLeaderId == actor || offer.FromLeaderId == actor);
    }
    public void ChooseRegion(string id)
    {
        var world = ReadWorld();
        var region = world.HexMap?.Regional?.Regions.SingleOrDefault(r => r.Id == id);
        if (region is null || !Locate(world, region.Town)) return;
        regions.Select(regionIds.IndexOf(id));
    }
    internal bool Locate(HexCoord cell) => Locate(ReadWorld(), cell);
    private bool Locate(WorldState world, HexCoord cell)
    {
        if (world.HexMap?.Tiles.Any(tile => tile.Coord == cell) != true ||
            !IsKnown(world, cell) && !KnownDetails(world, cell).Any()) return false;
        followBox.SetPressedNoSignal(false);
        canvas.FollowPlayer = false;
        Selection = cell;
        Refresh(world);
        canvas.CenterOn(cell);
        return true;
    }
    public void EnterSelectedSite()
    {
        var world = ReadWorld();
        if (siteChoices.Selected < 0 || siteChoices.Selected >= siteIds.Count) return;
        var site = world.HexMap?.Sites.SingleOrDefault(s => s.Id == siteIds[siteChoices.Selected]);
        if (site is not null && CanInspect(world, site.Anchor) && SceneSites.CanEnter(world, site)) EnterSite?.Invoke(site.Id);
    }
    public void ChooseSite(string id)
    {
        var world = ReadWorld(); var site = world.HexMap?.Sites.SingleOrDefault(s => s.Id == id);
        if (site is null || !CanInspect(world, site.Anchor)) return;
        Select(site.Anchor); int index = siteIds.IndexOf(id);
        if (index >= 0) { siteChoices.Select(index); Refresh(world); }
    }

    public void EstablishSelectedSite()
    {
        var world = ReadWorld();
        if (Selection is { } cell && CanInspect(world, cell) && MayEstablish(world, cell))
            EstablishSiteRequested?.Invoke(cell);
    }

    public void CloseSelectedSite()
    {
        var world = ReadWorld();
        if (siteChoices.Selected < 0 || siteChoices.Selected >= siteIds.Count) return;
        var site = world.HexMap?.Sites.SingleOrDefault(s => s.Id == siteIds[siteChoices.Selected]);
        if (site is not null && CanInspect(world, site.Anchor) && MayClose(world, site))
            CloseSiteRequested?.Invoke(site.Id);
    }

    private static bool MayEstablish(WorldState world, HexCoord cell)
    {
        if (world.HexMap is not { } map) return false;
        var actor = world.Characters.Single(c => c.Id == world.ControlledCharacterId);
        return HexNavigation.Position(map, actor) == cell &&
            world.Organizations.Any(o => o.Id == actor.OrganizationId && o.LeaderId == actor.Id) &&
            map.Sites.Any(s => s.OrganizationId == actor.OrganizationId && s.OrganizationId is not null) &&
            !map.Sites.Any(s => s.Anchor == cell && s.OrganizationId is not null) &&
            map.Tiles.Any(t => t.Coord == cell && t.LocalOrganizationId == actor.OrganizationId && HexNavigation.Passable(t));
    }

    private static bool MayClose(WorldState world, SceneSite site) =>
        world.Organizations.Any(o => o.Id == site.OrganizationId && o.LeaderId == world.ControlledCharacterId) &&
        world.HexMap?.NodeHistory?.Any(node => node.SourceId == site.Id && node.ClosedAt is null) == true;
    private static ActionIntent Intent(WorldState w, ActionKind kind, string target, long quantity = 1, string? definition = null)
    {
        var actor = w.Characters.Single(c => c.Id == w.ControlledCharacterId);
        return new("ui-hex:" + w.NextSequence, actor.Id, target, kind == ActionKind.Travel ? "travel" : "spirit-stone", quantity, 0,
            DecisionSource.Player, kind, MissionId: definition, OrganizationId: kind == ActionKind.Travel ? null : actor.OrganizationId);
    }
    private string Target(WorldState w) => Target(w, Selection!.Value);
    private static string Target(WorldState w, HexCoord cell) => w.HexMap!.Regional is not null ? cell.ToString() : w.HexMap.Tiles.Single(t => t.Coord == cell).PlaceId ?? cell.ToString();
    private IReadOnlySet<HexCoord>? KnownCells(WorldState world) => ObservationOnly
        ? world.ExplorationIntelligence is null ? HexTravelKnowledge.Observe(world, world.ControlledCharacterId, NormalSightRadius) :
            ExplorationIntelligence.Known(world, world.ControlledCharacterId, IntelligenceField.Geography).Select(fact => fact.Cell).ToHashSet()
        : ReadKnownCells?.Invoke(world) ??
        (world.Characters.Any(actor => actor.DemoRole is not null) || knowledgeBox.ButtonPressed
            ? HexTravelKnowledge.Observe(world, world.ControlledCharacterId) : null);
    private bool IsKnown(WorldState world, HexCoord cell) => KnownCells(world)?.Contains(cell) ?? true;
    private static IEnumerable<IntelligenceObservation> KnownDetails(WorldState world, HexCoord cell)
    {
        foreach (var field in Enum.GetValues<IntelligenceField>())
            if (field != IntelligenceField.Geography &&
                ExplorationIntelligence.Known(world, world.ControlledCharacterId, cell, field) is { } observation)
                yield return observation;
    }
    private bool CanInspect(WorldState world, HexCoord cell) => CanInspect(world, cell, KnownCells(world));
    private bool CanInspect(WorldState world, HexCoord cell, IReadOnlySet<HexCoord>? known) =>
        known is null || known.Contains(cell) && world.HexMap is { } map &&
            HexNavigation.Position(map,world.Characters.Single(a => a.Id == world.ControlledCharacterId)).DistanceTo(cell)
                <= (ObservationOnly ? NormalSightRadius : 1);
    private string? KnownTravelTarget(WorldState world, HexCoord destination, IReadOnlySet<HexCoord>? known)
    {
        if (known is not null)
        {
            var map = world.HexMap!;
            var actor = world.Characters.Single(c => c.Id == world.ControlledCharacterId);
            int penalty = DemoTravelLoad.For(world, actor)?.Burden?.StepTicks ?? 0;
            if (HexTravelKnowledge.Waypoint(map, HexNavigation.Position(map, actor), destination, known, penalty) is not { } waypoint)
                return null;
            destination = waypoint;
        }
        return TravelTarget(world, destination);
    }

    public void Travel()
    {
        var world = ReadWorld();
        if (Selection is { } cell && world.HexMap is not null &&
            KnownTravelTarget(world, cell, KnownCells(world)) is { } target &&
            TravelSupplyError(world, target) is null)
            Requested?.Invoke(Intent(world, ActionKind.Travel, target));
    }

    private string? TravelSupplyError(WorldState world, string target)
    {
        if (!requireTravelRations.ButtonPressed || world.Time?.TravelRations is not { } rations ||
            world.HexMap is not { } map) return null;
        var actor = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        int burdenTicks = DemoTravelLoad.For(world, actor)?.Burden?.StepTicks ?? 0;
        if (RegionGeometry.Resolve(map, actor, target) is not { } destination ||
            HexNavigation.Path(map, HexNavigation.Position(map, actor), destination, out _, null, burdenTicks) is not { Count: > 0 } path)
            return null;
        long required = rations.Needed(actor.Id, path.Count);
        if (required == 0) return null;
        long carried = Inventory.Balance(world, actor.Id, "food");
        return carried < required ? $"口糧不足（{carried}/{required}），先補給再出發" : null;
    }

    public void HuntSmallGame()
    {
        var world = ReadWorld();
        if (Selection is { } cell && DemoWildHuntingActions.Abundance(world, world.ControlledCharacterId, cell) is > 0)
            Requested?.Invoke(HuntIntent(world, cell));
    }

    private static ActionIntent HuntIntent(WorldState world, HexCoord cell) =>
        Intent(world, ActionKind.HuntSmallGame, cell.ToString()) with { ResourceId = "food", OrganizationId = null };

    private void GatherWildFood()
    {
        var world = ReadWorld();
        if (Selection is { } cell && DemoForageActions.Available(world, world.ControlledCharacterId, cell) is > 0)
            Requested?.Invoke(ForageIntent(world, cell));
    }

    private static ActionIntent ForageIntent(WorldState world, HexCoord cell) =>
        Intent(world, ActionKind.GatherWildFood, cell.ToString()) with { ResourceId = "food", OrganizationId = null };

    private void WorkCrop()
    {
        var world = ReadWorld();
        var actor = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        if (DemoCropActions.LocalPlot(world, actor) is { } plot && plot.Coord == Selection &&
            world.HexMap?.DemoCrops is { } state)
        {
            var intent = CropIntent(world, plot, state.Rules, DemoCropActions.ActiveCrop(world, plot.Id) is not null);
            if (ActionValidator.Validate(world, intent) is null) Requested?.Invoke(intent);
        }
    }

    private static ActionIntent CropIntent(WorldState world, HexBuilding plot, DemoCropRules rules, bool harvest) =>
        Intent(world, harvest ? ActionKind.HarvestDemoCrop : ActionKind.PlantDemoCrop, plot.Id) with
        {
            ResourceId = harvest ? rules.CropItem : rules.Seed.Id,
            Quantity = harvest ? rules.Yield : rules.SeedCost,
            OrganizationId = null
        };

    private void ChangeVillageResidence()
    {
        var world = ReadWorld();
        var actor = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        if (DemoAttachedVillages.LocalVillage(world, actor) is not { } village || village.Position != Selection) return;
        var intent = ResidenceIntent(world, actor, village);
        if (ActionValidator.Validate(world, intent) is null) Requested?.Invoke(intent);
    }

    private static ActionIntent ResidenceIntent(WorldState world, CharacterState actor, DemoAttachedVillage village) =>
        Intent(world, ActionKind.ChangeAttachedResidence, village.BuildingId,
            actor.Stamina?.HomeLocationId == village.ResidenceId() ? 0 : 1) with { ResourceId = "housing", OrganizationId = null };

    private void OpenPrivateClinic()
    {
        var world = ReadWorld();
        var actor = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        if (DemoAttachedVillages.LocalVillage(world, actor) is not { } village || village.Position != Selection) return;
        var intent = PrivateClinicIntent(world, village);
        if (ActionValidator.Validate(world, intent) is null) Requested?.Invoke(intent);
    }

    private static ActionIntent PrivateClinicIntent(WorldState world, DemoAttachedVillage village) =>
        Intent(world, ActionKind.OpenPrivateClinic, village.BuildingId) with { ResourceId = "clinic", OrganizationId = null };

    private ActionIntent? HomeStorageIntent(WorldState world, DemoAttachedVillage village, bool withdraw)
    {
        int index = homeStorageItem.Selected;
        if (index < 0 || index >= storageItemIds.Length) return null;
        return Intent(world, withdraw ? ActionKind.TakeFromHome : ActionKind.StoreAtHome, village.BuildingId,
            (long)homeStorageQuantity.Value) with { ResourceId = storageItemIds[index], OrganizationId = null };
    }

    private void ChangeHomeStorage(bool withdraw)
    {
        var world = ReadWorld();
        var actor = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        if (DemoHomeStorage.LocalStorage(world, actor) is not { } village || village.Position != Selection ||
            HomeStorageIntent(world, village, withdraw) is not { } intent) return;
        if (ActionValidator.Validate(world, intent) is null) Requested?.Invoke(intent);
    }

    private void RefreshHomeStorage(WorldState world, CharacterState actor, HexCoord cell)
    {
        if (world.HexMap?.DemoAttachedVillages is not { } housing || DemoHomeStorage.LocalStorage(world, actor) is not { } village ||
            village.Position != cell) return;
        var items = DemoHomeStorage.ItemsAt(world, actor.Id, village.BuildingId).ToArray();
        int previous = homeStorageItem.Selected;
        string? selectedId = previous >= 0 && previous < storageItemIds.Length ? storageItemIds[previous] : null;
        storageItemIds = items.Select(row => row.Item.Id).ToArray();
        homeStorageItem.Clear();
        foreach (var item in items)
            homeStorageItem.AddItem($"{item.Item.Name}｜持有 {item.Carried}｜寄存 {item.Stored}");
        int next = selectedId is null ? -1 : Array.IndexOf(storageItemIds, selectedId);
        homeStorageItem.Select(next >= 0 ? next : items.Length > 0 ? 0 : -1);
        if (homeStorageQuantity.Value > housing.Rules.PrivateStorageCapacity)
            homeStorageQuantity.SetValueNoSignal(housing.Rules.PrivateStorageCapacity);
        homeStorageQuantity.MaxValue = housing.Rules.PrivateStorageCapacity;
        homeStorageRow.Visible = true;
        foreach (var (button, withdraw) in new[] { (homeStore, false), (homeTake, true) })
        {
            string? error = HomeStorageIntent(world, village, withdraw) is { } intent
                ? ActionValidator.Validate(world, intent) : "請選擇物品。";
            button.Disabled = error is not null;
            button.TooltipText = error ?? "";
        }
        details.Text += $"\n私人寄存 {DemoHomeStorage.Stored(world, actor.Id, village.BuildingId)}／{housing.Rules.PrivateStorageCapacity}";
    }

    private void MineSpiritStone()
    {
        var world = ReadWorld();
        var actor = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        if (DemoSpiritDeposits.AtCurrentPosition(world, actor) is { } deposit && deposit.Cell == Selection &&
            MarketOrders.SpiritStoneResource(world) is { } resource)
        {
            var intent = SpiritMineIntent(world, deposit, resource);
            if (ActionValidator.Validate(world, intent) is null) Requested?.Invoke(intent);
        }
    }

    private static ActionIntent SpiritMineIntent(WorldState world, SpiritDeposit deposit, string resource) =>
        Intent(world, ActionKind.Gather, deposit.Id) with { ResourceId = resource, OrganizationId = null };

    private string TravelTarget(WorldState world, HexCoord destination)
    {
        var actor = world.Characters.Single(c => c.Id == world.ControlledCharacterId);
        if (actor.DemoRole is null || world.Time is not { } time || world.HexMap is not { Regional: not null } map)
            return Target(world, destination);
        int penalty = DemoTravelLoad.For(world, actor)?.Burden?.StepTicks ?? 0;
        var route = HexNavigation.Path(map, HexNavigation.Position(map, actor), destination, out _, null, penalty);
        if (route is null) return Target(world, destination);
        int remaining = time.Budgets.FirstOrDefault(b => b.ActorId == actor.Id)?.Remaining ?? time.Rules.DailyActionPoints;
        var tiles = map.Tiles.ToDictionary(tile => tile.Coord);
        HexCoord? last = null;
        foreach (var cell in route)
        {
            remaining -= HexNavigation.StepCost(map, last ?? HexNavigation.Position(map,actor), tiles[cell]) + penalty;
            if (remaining < 0) break;
            last = cell;
        }
        return (last ?? destination).ToString();
    }
    public void Build()
    {
        var w = ReadWorld(); if (Selection is not { } cell || w.HexMap is null || definitions.Selected < 0 || !CanInspect(w, cell)) return;
        var d = w.HexMap.BuildingDefinitions.Single(d => d.Id == definitionIds[definitions.Selected]);
        Requested?.Invoke(Intent(w, ActionKind.ConstructBuilding, Selection.Value.ToString(), d.Cost, d.Id));
    }
    public void Cancel()
    {
        var w = ReadWorld();
        if (Selection is not { } cell || !CanInspect(w, cell)) return;
        var b = w.HexMap?.Buildings.FirstOrDefault(b => b.Coord == Selection && b.Status is BuildingStatus.Constructing or BuildingStatus.Suspended);
        if (b is not null) Requested?.Invoke(Intent(w, ActionKind.CancelBuilding, b.Id));
    }
    public bool ObservationOnly { get; init; }

    public void Refresh(WorldState w)
    {
        RefreshMap(w);
        if (!ObservationOnly) return;
        foreach (Control action in new Control[]
        {
            travel, enter, hunt, forage, cropWork, villageResidence, openPrivateClinic, homeStorageRow,
            spiritMine, siteChoices, siteEnter, siteEstablish, siteClose, foundingRow, transferRecipient,
            transferOffer, transferAccept, transferDecline, definitions, build, cancel, requireTravelRations
        })
            action.Hide();
    }

    private void RefreshMap(WorldState w)
    {
        var map = w.HexMap;
        hunt.Visible = false;
        forage.Visible = false;
        cropWork.Visible = false;
        villageResidence.Visible = false;
        openPrivateClinic.Visible = false;
        homeStorageRow.Visible = false;
        spiritMine.Visible = false;
        foundingRow.Visible = false;
        spiritLayer.Visible = map?.DemoSpiritField is not null;
        requireTravelRations.Visible = map is not null && w.Time?.TravelRations is not null;
        knowledgeBox.Visible = !w.Characters.Any(actor => actor.DemoRole is not null);
        canvas.KnownCells = KnownCells(w);
        if (nearestTown is not null)
        {
            var player = w.Characters.Single(character => character.Id == w.ControlledCharacterId);
            var here = map is null ? default : HexNavigation.Position(map, player);
            var towns = w.ExplorationIntelligence is not null
                ? ExplorationIntelligence.Known(w, player.Id, IntelligenceField.Geography)
                    .Where(fact => fact.Geography?.SiteKind is SiteKind.Town or SiteKind.City)
                    .Select(fact => (Cell: fact.Cell, Name: fact.Geography!.SiteName!, Id: fact.Geography.SiteId ?? fact.Geography.SiteName!))
                : (map?.Sites ?? []).Where(site => (site.Kind is SiteKind.Town or SiteKind.City) && canvas.KnownCells?.Contains(site.Anchor) == true)
                    .Select(site => (Cell: site.Anchor, site.Name, site.Id));
            var town = towns.OrderBy(entry => here.DistanceTo(entry.Cell)).ThenBy(entry => entry.Id, StringComparer.Ordinal).FirstOrDefault();
            nearestTownCell = town.Name is null ? null : town.Cell;
            nearestTown.Disabled = town.Name is null;
            nearestTown.Text = town.Name is null ? "附近沒有已知城鎮" :
                $"最近城鎮｜{town.Name} ({town.Cell.Q}, {town.Cell.R})｜{(here == town.Cell ? "目前所在地" : $"相距 {here.DistanceTo(town.Cell)} 格")}";
        }
        canvas.SettlementInfluence.Clear();
        if (map is not null && canvas.ShowInfluence)
        {
            var settlements = canvas.KnownCells is null ? w.Settlements : PlayerKnowledge.Settlements(w);
            var entries = from settlement in settlements
                          join site in map.Sites on settlement.SiteId equals site.Id
                          from score in settlement.Influence
                          where score.Value > 0
                          orderby site.Name, score.Value descending, score.Key
                          select (site.Anchor, Label: $"{site.Name}／{w.Organizations.FirstOrDefault(o => o.Id == score.Key)?.Name ?? score.Key} {score.Value}");
            foreach (var group in entries.GroupBy(entry => entry.Anchor))
                canvas.SettlementInfluence[group.Key] = string.Join("、", group.Select(entry => entry.Label));
        }
        var areaList = (map?.Regional?.Regions ?? []).Where(r => canvas.KnownCells?.Contains(r.Town) ?? true).ToList();
        if(!regionIds.SequenceEqual(areaList.Select(r=>r.Id))){regions.Clear();regionIds=areaList.Select(r=>r.Id).ToList();foreach(var area in areaList)regions.AddItem(area.Name);}
        regions.Visible=areaList.Count>0;
        if (map is null)
        {
            RefreshBookmarks(w, null);
            RefreshTransfer(w, null);
            details.Text = "請按上方「六角世界／領地測試」建立新世界（請先保存目前進度）。";
            travel.Disabled = enter.Disabled = build.Disabled = cancel.Disabled = siteEnter.Disabled = true;
            siteEstablish.Disabled = siteClose.Disabled = true;
            siteChoices.Clear(); siteIds.Clear(); reason.Text = ""; canvas.Refresh(w, null); return;
        }
        var labels = map.BuildingDefinitions.Select(d => $"{d.Name} {d.Cost}錢財／{GameTimeDisplay.Duration(w,d.Ticks)}").ToArray();
        if (!definitionIds.SequenceEqual(map.BuildingDefinitions.Select(d => d.Id)) || definitions.ItemCount != labels.Length ||
            Enumerable.Range(0, labels.Length).Any(index => definitions.GetItemText(index) != labels[index]))
        {
            definitions.Clear(); definitionIds = map.BuildingDefinitions.Select(d => d.Id).ToList();
            foreach (var d in map.BuildingDefinitions) definitions.AddItem($"{d.Name} {d.Cost}錢財／{GameTimeDisplay.Duration(w,d.Ticks)}");
        }
        if (Selection is null || !map.Tiles.Any(t => t.Coord == Selection)) Selection = HexNavigation.Position(map, w.Characters.Single(c => c.Id == w.ControlledCharacterId));
        var tile = map.Tiles.Single(t => t.Coord == Selection);
        if (ObservationOnly && w.ExplorationIntelligence is not null)
        {
            var geography = ExplorationIntelligence.Known(w, w.ControlledCharacterId, tile.Coord, IntelligenceField.Geography)?.Geography;
            if (geography is not null)
            {
                string terrain = geography.Mountain ? "山地" : geography.Forest ? "森林" : geography.Terrain switch
                {
                    HexTerrain.Ocean => "海洋", HexTerrain.Lake => "湖泊", HexTerrain.Desert => "沙漠", _ => "平原"
                };
                details.Text = $"{tile.Coord}｜{terrain}｜{geography.SiteName ??
                    (geography.HerbGroveLandmark ? "藥林地標" : geography.HerbGroveTrail ? "可見藥林步道" : geography.TerrainOnly ? "地點未確認" : "野外")}";
            }
            else details.Text = $"選取 {tile.Coord}｜地形與地點未知";
            var knownDetails = KnownDetails(w, tile.Coord).ToDictionary(fact => fact.Field);
            if (geography is not null || knownDetails.Count > 0)
                foreach (var (field, label) in new[] { (IntelligenceField.Food, "糧食"), (IntelligenceField.Wildlife, "怪物"),
                             (IntelligenceField.Herbs, "藥材"), (IntelligenceField.Spirit, "靈氣"), (IntelligenceField.Ore, "商舖礦料") })
                {
                    if (field == IntelligenceField.Spirit && w.HexMap?.DemoSpiritField is null) continue;
                    if (field == IntelligenceField.Ore && geography?.SiteKind is not (SiteKind.Town or SiteKind.City or SiteKind.Village)
                        && !knownDetails.ContainsKey(field)) continue;
                    details.Text += "\n" + (knownDetails.TryGetValue(field, out var fact)
                        ? IntelligenceCenterPanel.Describe(w, fact, w.ControlledCharacterId) : $"{label}：未知");
                }
            RefreshBookmarks(w, tile.Coord);
            reason.Text = "";
            canvas.Refresh(w, Selection);
            return;
        }
        RefreshBookmarks(w, tile.Coord);
        if (canvas.KnownCells?.Contains(tile.Coord) == false)
        {
            RefreshTransfer(w, null);
            siteChoices.Clear(); siteIds.Clear();
            travel.Disabled = enter.Disabled = build.Disabled = cancel.Disabled = siteEnter.Disabled = true;
            siteEstablish.Disabled = siteClose.Disabled = true;
            details.Text = $"選取 {tile.Coord}｜未知";
            reason.Text = "";
            canvas.Refresh(w, Selection);
            return;
        }
        if (canvas.KnownCells is not null && !CanInspect(w, tile.Coord, canvas.KnownCells))
        {
            RefreshTransfer(w,null);
            siteChoices.Clear(); siteIds.Clear();
            siteEnter.Disabled = siteEstablish.Disabled = siteClose.Disabled = enter.Disabled = build.Disabled = cancel.Disabled = true;
            string? returnTarget = KnownTravelTarget(w, tile.Coord, canvas.KnownCells);
            string? returnSupply = returnTarget is null ? null : TravelSupplyError(w, returnTarget);
            travel.Disabled = returnTarget is null || returnSupply is not null ||
                ActionValidator.Validate(w, Intent(w, ActionKind.Travel, returnTarget)) is not null;
            travel.Text = "返回已知地塊";
            string arrivalKey = $"{w.ControlledCharacterId}:{tile.Coord}";
            var observation = w.Events.LastOrDefault(e => e.Kind == "HexArrived" && e.Detail == arrivalKey);
            string source = observation is null ? "已知位置" : $"親自到訪，時間 {GameTimeDisplay.Duration(w,observation.Tick)}";
            details.Text = $"選取 {tile.Coord}｜{source}｜目前無法觀察當地狀態";
            reason.Text = returnSupply ?? (travel.Disabled ? "目前沒有可行的已知路線" : "可沿已知路線返回");
            canvas.Refresh(w,Selection);
            return;
        }
        var sites = SceneSites.At(w, tile.Coord).ToArray();
        RefreshTransfer(w, tile);
        if (!siteIds.SequenceEqual(sites.Select(s => s.Id)))
        {
            siteChoices.Clear(); siteIds = sites.Select(s => s.Id).ToList();
            foreach (var site in sites) siteChoices.AddItem(site.Name);
        }
        siteEnter.Disabled = siteChoices.Selected < 0 || !SceneSites.CanEnter(w, sites[siteChoices.Selected]);
        siteEstablish.Disabled = !MayEstablish(w, tile.Coord);
        siteClose.Disabled = siteChoices.Selected < 0 || !MayClose(w, sites[siteChoices.Selected]);
        RefreshFounding(w);
        string TerrainName(HexTerrain terrain) => terrain switch { HexTerrain.Lake => "湖泊", HexTerrain.Ocean => "海洋", HexTerrain.Desert => "沙漠", _ => "平原" };
        string StatusName(BuildingStatus status) => status switch { BuildingStatus.Constructing => "施工中", BuildingStatus.Complete => "已完工", BuildingStatus.Suspended => "停工", _ => "已取消" };
        string Org(string? id) => id is null ? "無" : w.Organizations.Single(o => o.Id == id).Name;
        var actor = w.Characters.Single(c => c.Id == w.ControlledCharacterId);
        var trip = map.Journeys.SingleOrDefault(j => j.ActorId == actor.Id);
        var buildings = map.Buildings.Where(b => b.Coord == tile.Coord && b.Status != BuildingStatus.Cancelled).ToArray();
        string water = FreshWater.At(map, tile.Coord) switch
        {
            FreshWaterLevel.Abundant => "充沛",
            FreshWaterLevel.Ordinary => "一般",
            _ => "缺乏"
        };
        details.Text = $"選取 ({tile.Coord.Q}, {tile.Coord.R})｜{TerrainName(tile.Terrain)}{(tile.Mountain ? "／山脈" : "")}{(tile.Forest ? "／森林" : "")}｜{tile.Settlement ?? tile.PlaceId ?? "野外"}｜淡水：{water}\n" +
            $"組織領地：{Org(tile.LocalOrganizationId)}｜玩家位置 {HexNavigation.Position(map, actor)}" +
            (trip is null ? "" : $"｜旅行剩餘 {trip.Remaining.Count} 格") + "\n建築：" +
            string.Join("、", buildings.Select(b => map.BuildingDefinitions.Single(d => d.Id == b.DefinitionId).Name + " " + StatusName(b.Status)));
        if (ObservationOnly)
        {
            details.Text = DescribePlace(w, tile.Coord) + "\n" + details.Text;
            if (details.IsVisibleInTree())
            {
                var people = w.Characters.Where(person => SceneSites.IsAt(map, person, tile.Coord)).Take(8)
                    .Select(person => person.Name + Main.GameActivity(w, person.Id, includeResult: false).Replace("\n", "　"));
                details.Text += "\n在場：" + string.Join("、", people);
            }
        }
        if (DemoWildlifeDanger.At(w, tile) is int danger) details.Text += $"\n地區危險度：{danger}/100";
        if (DemoSpiritField.At(w, tile.Coord) is { } spirit)
            details.Text += $"\n靈氣：有效 {spirit.EffectiveLevel} 階｜存量 {spirit.Available}/{spirit.Capacity}";
        if (map.NodeHistory?.Any(node => node.Kind == HexWorldNodeKind.MonsterDen &&
            node.Anchor == tile.Coord && node.ClosedAt is null) == true)
            details.Text += "\n野狼巢穴";
        if (DemoTravelLoad.For(w, actor) is { } load)
        {
            string status = load.Overloaded ? "（超出旅行上限）" : load.Burden is not null ? "（重載）" : "";
            details.Text += $"\n負重 {load.Weight}/{load.Limit}{status}";
        }
        if (DemoWildHuntingActions.Abundance(w, w.ControlledCharacterId, tile.Coord) is int abundance)
        {
            details.Text += $"\n小型獵物豐富度：{abundance}/100";
            if (map.DemoWildHunting?.Rules.HideYield is > 0 && tile.Terrain == HexTerrain.Plains)
                details.Text += "｜成功可取得獸皮";
            hunt.Visible = true;
            hunt.Disabled = ActionValidator.Validate(w, HuntIntent(w, tile.Coord)) is not null;
        }
        if (DemoForageActions.Available(w, actor.Id, tile.Coord) is int wildFood)
        {
            details.Text += $"\n今日可採食物：{wildFood} 份";
            forage.Text = tile.Forest ? "採集野生食物" : "採集岸邊食物";
            forage.Visible = true;
            forage.Disabled = ActionValidator.Validate(w, ForageIntent(w, tile.Coord)) is not null;
        }
        if (map.DemoCrops is { } crops && DemoCropActions.LocalPlot(w, actor) is { } plot && plot.Coord == tile.Coord)
        {
            var cycle = DemoCropActions.ActiveCrop(w, plot.Id);
            cropWork.Visible = true;
            cropWork.Text = cycle is null ? "播種" : "收成";
            var error = ActionValidator.Validate(w, CropIntent(w, plot, crops.Rules, cycle is not null));
            cropWork.Disabled = error is not null;
            cropWork.TooltipText = error ?? "";
            if (cycle is { } active)
                details.Text += active.MatureAt > w.Clock.Tick ? $"\n藥草成熟還需 {active.MatureAt - w.Clock.Tick} 刻" : "\n藥草可收成";
        }
        if (map.DemoAttachedVillages is { } housing && DemoAttachedVillages.LocalVillage(w, actor) is { } village &&
            village.Position == tile.Coord)
        {
            details.Text += $"\n附屬村落床位 {DemoAttachedVillages.Residents(w, village)}／{housing.Rules.PopulationCapacity}" +
                $"｜本期招募餘額 {DemoAttachedVillages.RecruitmentSlots(w, village)}";
            var intent = ResidenceIntent(w, actor, village);
            villageResidence.Visible = true;
            villageResidence.Text = intent.Quantity == 0 ? "退還床位" : "入住附屬村落";
            var error = ActionValidator.Validate(w, intent);
            villageResidence.Disabled = error is not null;
            villageResidence.TooltipText = error ?? "";
            if (map.DemoClinic?.EnablePrivateClinics == true && actor.TestProfession == TestProfession.Physician &&
                actor.Stamina?.HomeLocationId == village.ResidenceId())
            {
                openPrivateClinic.Visible = true;
                var clinicError = ActionValidator.Validate(w, PrivateClinicIntent(w, village));
                openPrivateClinic.Disabled = clinicError is not null;
                openPrivateClinic.TooltipText = clinicError ?? "";
            }
        }
        RefreshHomeStorage(w, actor, tile.Coord);
        if (DemoSpiritDeposits.AtCurrentPosition(w, actor) is { } deposit && deposit.Cell == tile.Coord &&
            MarketOrders.SpiritStoneResource(w) is { } spiritStone)
        {
            details.Text += $"\n靈石礦 {deposit.Grade} 級｜剩餘 {Inventory.Balance(w, deposit.Id, spiritStone)} 顆";
            spiritMine.Visible = true;
            spiritMine.Disabled = ActionValidator.Validate(w, SpiritMineIntent(w, deposit, spiritStone)) is not null;
        }
        if (canvas.SettlementInfluence.TryGetValue(tile.Coord, out var influence))
            details.Text += $"\n聚落影響力（紫點）：{influence}";
        if (map.Regional is { } topology)
        {
            int routes = topology.Routes.Count(r => canvas.KnownCells is not { } known || known.Contains(r.From) && known.Contains(r.To));
            string seed = canvas.KnownCells is null ? $"｜Seed {topology.Seed}" : "";
            string biome = RegionalFrontierGeneration.PublishedBiome(map, tile.Coord) is { } template ? $"｜{template.Name}" : "";
            details.Text = $"地區 {RegionGeometry.At(map, tile.Coord)?.Name}{biome}｜玩家 {actor.RegionId}{seed}｜連線 {routes}\n" + details.Text;
        }
        string? travelTarget = KnownTravelTarget(w, tile.Coord, canvas.KnownCells);
        string? travelError = travelTarget is null ? "尚無已知路線" :
            ActionValidator.Validate(w, Intent(w, ActionKind.Travel, travelTarget)) ?? TravelSupplyError(w, travelTarget);
        travel.Text = travelError is null && travelTarget != Target(w) ? "前進一段路程" : "旅行至選取地塊";
        travel.Disabled = travelError is not null;
        enter.Disabled = actor.DemoLocationId != "sect" || trip is not null || tile.PlaceId != "sect";
        string? buildError = "無建築設定";
        if (definitions.Selected >= 0)
        {
            var d = map.BuildingDefinitions[definitions.Selected];
            buildError = ActionValidator.Validate(w, Intent(w, ActionKind.ConstructBuilding, tile.Coord.ToString(), d.Cost, d.Id));
        }
        build.Disabled = buildError is not null;
        var current = buildings.FirstOrDefault(b => b.Status is BuildingStatus.Constructing or BuildingStatus.Suspended);
        cancel.Disabled = current is null || ActionValidator.Validate(w, Intent(w, ActionKind.CancelBuilding, current.Id)) is not null;
        string travelDetails = travelError ?? "可前往";
        if (travelError is null && travelTarget is not null &&
            HexTravelKnowledge.Estimate(w, actor, travelTarget, nearbyOnly: canvas.KnownCells is not null) is { } estimate)
        {
            travelDetails = $"預計 {GameTimeDisplay.Duration(w, estimate.DurationTicks)}";
            if (estimate.ActionPoints is long ap) travelDetails += $"｜{ap} AP";
            if (estimate.Stamina is long stamina) travelDetails += $"｜體力 {stamina}";
            if (estimate.HighestPredatorChance is int chance) travelDetails += $"｜沿途單格最高狼襲機率 {chance}%";
            if (estimate.Rations is > 0)
                travelDetails += $"｜口糧 {Inventory.Balance(w, actor.Id, "food")}/{estimate.Rations}";
        }
        reason.Text = $"旅行：{travelDetails}｜建造：{buildError ?? "可興建，從組織庫存保留錢財"}";
        canvas.Refresh(w, Selection);
    }
}
