using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class SiteScenePanel : VBoxContainer
{
    public Func<WorldState> ReadWorld { get; set; } = null!;
    public event Action? BackToMap;
    public event Action<string>? OpenService;
    public event Action<ActionIntent>? ConstructionRequested;
    public event Action<LocalConstructionSnapshot>? ConstructionRegistered;
    public event Func<string, LocalConstructionOffer, bool>? ConstructionOfferRequested;
    public string? ActiveSiteId { get; private set; }
    public int UnlockedSlots { get; private set; }
    private SceneSite? bound;
    private Label summary = null!;
    private Label selection = null!;
    private Control holder = null!;
    private SiteCourtyard? courtyard;
    private HFlowContainer services = null!;
    private HFlowContainer constructionRow = null!;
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
        summary = new Label { Text = "請由世界地塊選單選擇場景，抵達入口後進入。", AutowrapMode = TextServer.AutowrapMode.WordSmart }; AddChild(summary);
        selection = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart }; AddChild(selection);
        services = new HFlowContainer(); AddChild(services);
        constructionRow = new HFlowContainer { Visible = false }; AddChild(constructionRow);
        blueprintChoices = new OptionButton(); constructionRow.AddChild(blueprintChoices);
        blueprintChoices.ItemSelected += _ => RefreshConstruction(ReadWorld());
        startConstruction = new Button { Text = "提交藍圖" }; constructionRow.AddChild(startConstruction);
        startConstruction.Pressed += SubmitBlueprint;
        cancelConstruction = new Button { Text = "取消施工" }; constructionRow.AddChild(cancelConstruction);
        cancelConstruction.Pressed += CancelBlueprint;
        constructionBenefit = new SpinBox { AllowGreater = true, AllowLesser = false, Prefix = "預期效益" };
        constructionRow.AddChild(constructionBenefit);
        publishConstruction = new Button { Text = "發布施工工單" }; constructionRow.AddChild(publishConstruction);
        publishConstruction.Pressed += PublishBlueprint;
        constructionStatus = new Label(); constructionRow.AddChild(constructionStatus);
        holder = new Control { CustomMinimumSize = new(850, 670), MouseFilter = MouseFilterEnum.Ignore }; AddChild(holder);
    }
    private static void Add(Container row, string name, Action action)
    { var button = new Button { Text = name }; row.AddChild(button); button.Pressed += action; }
    public bool Enter(string id)
    {
        var world = ReadWorld(); var site = world.HexMap?.Sites.SingleOrDefault(s => s.Id == id);
        if (site is null || !SceneSites.CanEnter(world, site)) return false;
        ActiveSiteId = id;
        if (world.HexMap?.LocalSites?.SingleOrDefault(layout => layout.SiteId == id) is { } saved &&
            (constructionSiteId != id || construction is null))
            BindConstruction(id, new LocalConstruction(world, saved), saved.Blueprints);
        Refresh(world);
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
        constructionRow.Visible = construction is not null && ActiveSiteId == constructionSiteId;
        if (!constructionRow.Visible || construction is null || SelectedBlueprint is not { } blueprint) return;
        var status = construction.Status(world, blueprint.Id);
        if (status is BuildingStatus.Constructing or BuildingStatus.Complete or BuildingStatus.Suspended)
            construction.Register(world, blueprint);
        var error = status is null
            ? construction.ValidateProposal(world, blueprint, world.ControlledCharacterId, DecisionSource.Player, out _) : null;
        startConstruction.Disabled = status is not null || error is not null;
        bool published = world.HexMap?.ConstructionOffers?.Any(o => o.Offer.Blueprint.Id == blueprint.Id) == true;
        publishConstruction.Disabled = status is not null || published;
        cancelConstruction.Disabled = status is not (BuildingStatus.Constructing or BuildingStatus.Suspended);
        constructionStatus.Text = status switch
        {
            BuildingStatus.Constructing => "施工中",
            BuildingStatus.Suspended => "暫停施工",
            BuildingStatus.Complete => "已完工，可使用",
            BuildingStatus.Cancelled => "已取消",
            _ => published ? "工單已發布" :
                error ?? $"藍圖預覽｜占地 {blueprint.Footprint.Count} 格｜入口 ({blueprint.Entry.X}, {blueprint.Entry.Y})"
        };
    }
    public void Refresh(WorldState world)
    {
        var site = world.HexMap?.Sites.SingleOrDefault(s => s.Id == ActiveSiteId);
        if (site is null || !SceneSites.CanEnter(world, site))
        {
            if (courtyard is not null) { holder.RemoveChild(courtyard); courtyard.QueueFree(); courtyard = null; }
            foreach (var child in services.GetChildren()) { services.RemoveChild(child); child.QueueFree(); }
            bound = null; ActiveSiteId = null; UnlockedSlots = 0;
            RefreshConstruction(world);
            summary.Text = "尚未進入場景，或已離開入口；請從世界地塊選單重新進入。"; selection.Text = ""; return;
        }
        if (bound is null || bound.Id != site.Id || bound.MainLevel != site.MainLevel || !bound.Slots.SequenceEqual(site.Slots) || bound.Name != site.Name || bound.MainBuilding != site.MainBuilding || bound.Kind != site.Kind || bound.OrganizationId != site.OrganizationId)
        {
            if (courtyard is not null) { holder.RemoveChild(courtyard); courtyard.QueueFree(); }
            courtyard = GD.Load<PackedScene>($"res://Scenes/Areas/{site.Kind}Site.tscn").Instantiate<SiteCourtyard>();
            holder.AddChild(courtyard); courtyard.Bind(site); courtyard.Selected += id => selection.Text = id == "main"
                ? $"{site.MainBuilding} Lv.{site.MainLevel}｜此主建築只控制本場景建築格；升級操作尚未開放。"
                : $"{site.Name}／建築格 {id}：尚未接入內部施工，不扣款、不新增產出。";
            courtyard.ExitRequested += () => BackToMap?.Invoke();
            foreach (var child in services.GetChildren()) { services.RemoveChild(child); child.QueueFree(); }
            if (site.OrganizationId == "sect")
            {
                Add(services, "宗門任務", () => OpenService?.Invoke("missions"));
                Add(services, "宗門設施與兌換", () => OpenService?.Invoke("exchange"));
            }
            if (site.Id == "settlement:qingyun") Add(services, "青雲鎮市場", () => OpenService?.Invoke("market"));
            bound = site; selection.Text = "點主建築查看等級，點可用空地查看建築格。";
        }
        UnlockedSlots = site.Slots.Count(s => s.RequiredLevel <= site.MainLevel);
        var owner = world.Organizations.SingleOrDefault(o => o.Id == site.OrganizationId);
        RefreshConstruction(world);
        summary.Text = $"{site.Name}｜{SiteCourtyard.KindName(site.Kind)}｜主建築 Lv.{site.MainLevel}｜可用格 {UnlockedSlots}/{site.Slots.Count}\n" +
            (owner is null ? "聚落主建築與場景資料獨立；人口、歸屬與政治結算尚未接入。" :
                $"組織：{owner.Name}｜組織錢財 {Inventory.Balance(world, owner.Id, "spirit-stone")}（沿用原帳戶）");
    }
}
