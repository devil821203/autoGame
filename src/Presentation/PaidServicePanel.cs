using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class PaidServicePanel : VBoxContainer
{
    public Func<WorldState> ReadWorld { get; set; } = null!;
    public event Action<ActionIntent>? Requested;
    private readonly OptionButton providers = new(), services = new(), materials = new();
    private readonly Label details = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Button submit = new() { Text = "確認報價並委託（主角）" };
    private readonly CheckBox useClinic = new() { Text = "使用現地醫館", ButtonPressed = true, Visible = false };
    private string[] providerIds = [], serviceIds = [];
    public string DisplayText => details.Text;
    internal bool CanRequest => !submit.Disabled;
    public override void _Ready()
    {
        AddChild(new Label { Text = "同地專職服務｜開始保留材料與費用，成功後付款交付；失敗／受襲全額退款" });
        var row = new HFlowContainer(); AddChild(row); row.AddChild(providers); row.AddChild(services); row.AddChild(materials); row.AddChild(useClinic); row.AddChild(submit);
        materials.AddItem("我提供材料（只付手工費）"); materials.AddItem("師傅提供材料（材料費＋手工費）");
        AddChild(details); providers.ItemSelected += _ => Refresh(ReadWorld()); services.ItemSelected += _ => Refresh(ReadWorld()); materials.ItemSelected += _ => Refresh(ReadWorld());
        submit.Pressed += Request;
        useClinic.Toggled += _ => Refresh(ReadWorld());
    }
    private ActionIntent? Intent(WorldState w)
    {
        if (providers.Selected < 0 || services.Selected < 0 || providers.Selected >= providerIds.Length || services.Selected >= serviceIds.Length || w.PaidServiceRules is null) return null;
        var source = materials.Selected == 0 ? ServiceMaterialSource.Client : ServiceMaterialSource.Provider;
        string service = serviceIds[services.Selected];
        var provider = w.Characters.FirstOrDefault(actor => actor.Id == providerIds[providers.Selected]);
        var clinic = provider is not null && useClinic.ButtonPressed && (service is "medical" or "severe-injury")
            ? DemoClinicActions.AtPhysician(w, provider) : null;
        return new ActionIntent($"ui-service:{w.NextSequence}", w.ControlledCharacterId, providerIds[providers.Selected], service, 1, 0, DecisionSource.Player,
            ActionKind.RequestLifeService, LimitPrice: PaidLifeServices.Quote(w, service, source, w.ControlledCharacterId), ServiceMaterials: source)
            { ClinicId = clinic?.Id };
    }
    public void Request()
    {
        var world = ReadWorld();
        string? provider = SelectedId(providers, providerIds);
        string? service = SelectedId(services, serviceIds);
        Refresh(world);
        if (CanRequest && Intent(world) is { } intent && intent.TargetId == provider && intent.ResourceId == service)
            Requested?.Invoke(intent);
    }
    public void Select(string providerId, string service, ServiceMaterialSource source)
    {
        providers.Select(Array.IndexOf(providerIds, providerId));
        Refresh(ReadWorld());
        services.Select(Array.IndexOf(serviceIds, service));
        materials.Select(source == ServiceMaterialSource.Client ? 0 : 1); Refresh(ReadWorld());
    }
    public void Refresh(WorldState w)
    {
        if (!IsNodeReady()) return;
        var a = w.Characters.Single(c => c.Id == w.ControlledCharacterId);
        var present = w.Characters.Where(p => p.Id != a.Id && !p.Hostile && p.RegionId == a.RegionId && p.DemoLocationId == a.DemoLocationId && p.HexPosition == a.HexPosition &&
            p.TestProfession is TestProfession.Physician or TestProfession.Pharmacist or TestProfession.Smith).ToArray();
        var next = present.Select(p => p.Id).ToArray();
        if (!providerIds.SequenceEqual(next))
        {
            RefreshOptions(providers, providerIds, next, present.Select(p => p.Name));
            providerIds = next;
        }
        string? id = SelectedId(providers, providerIds);
        var profession = present.SingleOrDefault(p => p.Id == id)?.TestProfession ?? TestProfession.None;
        next = w.PaidServiceRules?.LaborFees.Keys.Where(s => PaidLifeServices.Matches(profession, s)).ToArray() ?? [];
        if (!serviceIds.SequenceEqual(next))
        {
            RefreshOptions(services, serviceIds, next, next.Select(s => s switch
            {
                "medical" => "普通治療",
                "severe-injury" => "重傷療程",
                _ => w.Items.SingleOrDefault(i => i.Id == s)?.Name ?? s
            }));
            serviceIds = next;
        }
        var intent = Intent(w); string? error = intent is null ? "請到有專職師傅的地點並選擇服務" : ActionValidator.Validate(w, intent);
        var clinic = present.FirstOrDefault(person => person.Id == id) is { } provider &&
            SelectedId(services, serviceIds) is "medical" or "severe-injury" ? DemoClinicActions.AtPhysician(w, provider) : null;
        useClinic.Visible = clinic is not null;
        submit.Disabled = error is not null;
        details.Text = intent is null ? (present.Length == 0
            ? "此處沒有可委託的專職師傅。六位專職在新建測試的青雲宗；舊存檔不自動新增。"
            : "請選擇師傅、服務及供料方式。") :
            $"總價 {intent.LimitPrice} 錢財｜手工費 {w.PaidServiceRules!.LaborFees[intent.ResourceId]}｜{(intent.ServiceMaterials == ServiceMaterialSource.Client ? "材料由你提供" : "報價已含材料費")}\n{error ?? "可以委託"}";
        if (clinic is not null)
            details.Text += $"\n醫館療程床位 {DemoClinicActions.InTreatment(w, clinic.Id)}／{w.HexMap!.DemoClinic!.TreatmentSlots}";
        foreach (var work in w.LifeSystem?.Work.Where(t => t.Service?.ClientId == a.Id) ?? []) details.Text += $"\n委託中：{work.Service!.ServiceId}，剩{GameTimeDisplay.Duration(w, work.DueTick - w.Clock.Tick)}";
    }

    private static string? SelectedId(OptionButton options, string[] ids) =>
        options.Selected >= 0 && options.Selected < ids.Length ? ids[options.Selected] : null;

    private static void RefreshOptions(OptionButton options, string[] previousIds, string[] nextIds, IEnumerable<string> names)
    {
        string? selected = SelectedId(options, previousIds);
        options.Clear();
        foreach (string name in names)
            options.AddItem(name);
        options.Select(selected is not null ? Array.IndexOf(nextIds, selected) : previousIds.Length == 0 && nextIds.Length > 0 ? 0 : -1);
    }
}
