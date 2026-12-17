using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class GovernancePanel : VBoxContainer
{
    public bool PlayerKnowledgeOnly { get; init; }
    public bool PolicyOnly { get; init; }
    internal string DisplayText => details.Text;
    internal string RewardStatus => rewardStatus.Text;
    public Func<WorldState> ReadWorld { get; set; } = null!;
    public event Action<ActionIntent>? Requested;
    private OptionButton organizations = null!, members = null!, rewardGoods = null!, creeds = null!;
    private CheckBox applications = null!, privateMissions = null!;
    private SpinBox capacity = null!, reputation = null!, reward = null!;
    private RichTextLabel details = null!;
    private Label rewardStatus = null!;
    private string[] orgIds = [], memberIds = [];
    private string[] rewardIds = [];
    private OrganizationCreedDefinition[] creedChoices = [];
    private string? creedOrganization;
    private string? editedPolicyOrganization;

    internal void BeginPolicyEdit() => editedPolicyOrganization = null;
    public override void _Ready()
    {
        AddChild(new Label { Text = PolicyOnly ? "所屬組織的招募及任務政策" : "在社交情境使用。政策僅由領導者設定；任務限制於發布時生效。" });
        organizations = new OptionButton(); AddChild(organizations);
        organizations.ItemSelected += _ => Refresh(ReadWorld());
        applications = new CheckBox { Text = "開放主動申請（NPC 自主評估）" }; AddChild(applications);
        privateMissions = new CheckBox { Text = "新發布任務僅限成員" }; AddChild(privateMissions);
        capacity = Number("入門人數上限", 1, 10000, 30);
        reputation = Number("最低聲望", 0, 1000000, 0);
        creeds = new OptionButton { Name = "OrganizationCreedPolicy", Visible = false };
        AddChild(creeds);
        var policies = new HFlowContainer(); AddChild(policies);
        Button(policies, "套用政策", ActionKind.SetOrganizationPolicy);
        if (!PolicyOnly)
        {
            Button(policies, "玩家申請加入", ActionKind.ApplyToOrganization);
            Button(policies, "玩家退出", ActionKind.LeaveOrganization);
        }
        members = new OptionButton(); AddChild(members);
        rewardGoods = new OptionButton { Name = "MemberWelfareGoods", Visible = false };
        AddChild(rewardGoods);
        reward = Number("發放數量", 1, 1000000, 10);
        reward.Name = "MemberWelfareAmount";
        rewardGoods.ItemSelected += index => reward.Value = index == 0 ? 10 : 1;
        var actions = new HFlowContainer(); AddChild(actions);
        Button(actions, "任命長老", ActionKind.PromoteMember); Button(actions, "降為成員", ActionKind.DemoteMember);
        Button(actions, "逐出組織", ActionKind.ExpelMember); Button(actions, "發放獎勵／福利", ActionKind.RewardMember);
        Button(actions, "提名繼任者（須對方同意）", ActionKind.InviteSuccessor);
        if (PolicyOnly)
        {
            members.Hide();
            reward.GetParent<Control>().Hide();
            actions.Hide();
        }
        rewardStatus = new Label { Visible = false, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        AddChild(rewardStatus);
        foreach (var picker in new[] { organizations, members, rewardGoods })
            picker.ItemSelected += _ => ShowRewardStatus(null);
        reward.ValueChanged += _ => ShowRewardStatus(null);
        details = new RichTextLabel { CustomMinimumSize = new Vector2(0, 220) }; AddChild(details);
    }
    private SpinBox Number(string title, double min, double max, double value)
    {
        var row = new HBoxContainer(); AddChild(row); row.AddChild(new Label { Text = title });
        var field = new SpinBox { MinValue = min, MaxValue = max, Step = 1, Value = value }; row.AddChild(field); return field;
    }
    private void Button(Container row, string text, ActionKind kind)
    {
        var button = new Button { Text = text }; row.AddChild(button); button.Pressed += () => Command(kind);
    }
    internal void SelectOrganization(string id)
    {
        organizations.Select(Array.IndexOf(orgIds, id));
        Refresh(ReadWorld());
    }
    public void Command(ActionKind kind)
    {
        bool isReward = kind == ActionKind.RewardMember;
        if (isReward || kind == ActionKind.SetOrganizationPolicy) ShowRewardStatus(null);
        if (organizations.Selected < 0 || organizations.Selected >= orgIds.Length)
        {
            if (isReward) ShowRewardStatus("請先選擇組織。");
            return;
        }
        var w = ReadWorld(); string org = orgIds[organizations.Selected];
        bool self = kind is ActionKind.SetOrganizationPolicy or ActionKind.ApplyToOrganization or ActionKind.LeaveOrganization;
        if (PlayerKnowledgeOnly && !self && !w.Organizations.Any(o => o.Id == org && o.LeaderId == w.ControlledCharacterId))
        {
            if (isReward) ShowRewardStatus("只有掌門可發放組織獎勵或福利。");
            return;
        }
        if (!self && (members.Selected < 0 || members.Selected >= memberIds.Length))
        {
            if (isReward) ShowRewardStatus("請選擇要領取的成員。");
            return;
        }
        string rewardItem = rewardIds.ElementAtOrDefault(rewardGoods.Selected) ?? "spirit-stone";
        OrganizationPolicy? policy = kind == ActionKind.SetOrganizationPolicy
            ? new(org, applications.ButtonPressed, (int)capacity.Value, (long)reputation.Value, privateMissions.ButtonPressed)
            {
                CreedSelection = !creeds.Visible || creeds.Selected <= 0 ? null
                    : creeds.Selected == 1 ? [] : [creedChoices[creeds.Selected - 2].Id]
            }
            : null;
        var intent = new ActionIntent("ui-governance:" + w.NextSequence, w.ControlledCharacterId, self ? org : memberIds[members.Selected],
            kind == ActionKind.InviteSuccessor ? "social" : kind == ActionKind.RewardMember ? rewardItem : "organization", kind == ActionKind.RewardMember ? (long)reward.Value : 1,
            0, DecisionSource.Player, kind, Policy: policy, OrganizationId: org);
        if (PlayerKnowledgeOnly && ActionValidator.Validate(w, intent) is { } error)
        {
            if (isReward || policy is not null) ShowRewardStatus(error switch
            {
                "Insufficient available reward funds" => "組織可用錢財不足。",
                "Invalid local member" => "該成員目前無法於本地領取。",
                "No available local organization" => "目前無法執行本地組織命令。",
                _ => error
            });
            return;
        }
        Requested?.Invoke(intent);
        if (policy?.CreedSelection is not null) creeds.Select(0);
    }

    private void ShowRewardStatus(string? message)
    {
        rewardStatus.Text = message ?? "";
        rewardStatus.Visible = message is not null;
    }
    public void Refresh(WorldState w)
    {
        var actor = w.Characters.Single(c => c.Id == w.ControlledCharacterId);
        var local = w.Organizations.Where(o => o.RegionId == actor.RegionId && (!PolicyOnly || o.LeaderId == actor.Id)).ToArray();
        var ids = local.Select(o => o.Id).ToArray();
        if (!ids.SequenceEqual(orgIds))
        {
            string? previous = orgIds.ElementAtOrDefault(organizations.Selected);
            bool first = orgIds.Length == 0;
            orgIds = ids;
            organizations.Clear();
            foreach (var o in local) organizations.AddItem(o.Name);
            organizations.Select(previous is not null ? Array.IndexOf(ids, previous) : first && ids.Length > 0 ? 0 : -1);
        }
        string? org = organizations.Selected >= 0 && organizations.Selected < orgIds.Length ? orgIds[organizations.Selected] : null;
        var selectedOrganization = local.SingleOrDefault(organization => organization.Id == org);
        bool manages = selectedOrganization?.LeaderId == actor.Id;
        if (PolicyOnly && editedPolicyOrganization != org)
        {
            editedPolicyOrganization = org;
            if (w.OrganizationPolicies.SingleOrDefault(policy => policy.OrganizationId == org) is { } current)
            {
                applications.ButtonPressed = current.OpenApplications;
                privateMissions.ButtonPressed = current.MissionsMembersOnly;
                capacity.Value = current.MaximumMembers;
                reputation.Value = current.MinimumReputation;
            }
        }
        var eligible = manages && selectedOrganization is { Founding: not null } owner
            ? w.DemoCreeds?.Eligible(owner.Kind, actor.Reputation).ToArray() ?? [] : [];
        if (creedOrganization != org || !creedChoices.Select(item => item.Id).SequenceEqual(eligible.Select(item => item.Id)))
        {
            creedOrganization = org;
            creedChoices = eligible;
            creeds.Clear();
            creeds.AddItem("保持現行信條");
            creeds.AddItem("撤下現行信條");
            foreach (var choice in creedChoices)
            {
                creeds.AddItem(choice.Name);
                creeds.SetItemTooltip(creeds.ItemCount - 1, $"{choice.Description}\n信條容量 {choice.CapacityCost}/{w.DemoCreeds!.Capacity[selectedOrganization!.Kind]}");
            }
            creeds.Select(0);
        }
        creeds.Visible = manages && (creedChoices.Length > 0 || selectedOrganization?.CreedIds is { Count: > 0 });
        var activeCreeds = manages || actor.OrganizationId == org
            ? w.DemoCreeds?.Definitions.Where(definition =>
                selectedOrganization?.CreedIds?.Contains(definition.Id, StringComparer.Ordinal) == true)
                .Select(definition => definition.Name).ToArray()
            : null;
        string[] goods = manages ? ["spirit-stone", .. w.SocialRules?.MemberWelfareItems ?? []] : ["spirit-stone"];
        if (!goods.SequenceEqual(rewardIds))
        {
            string? selected = rewardIds.ElementAtOrDefault(rewardGoods.Selected);
            rewardIds = goods;
            rewardGoods.Clear();
            foreach (string item in goods) rewardGoods.AddItem(ItemName(w, item));
            rewardGoods.Select(Math.Max(0, Array.IndexOf(rewardIds, selected)));
        }
        rewardGoods.Visible = !PolicyOnly && goods.Length > 1;
        bool canSeeMembers = !PlayerKnowledgeOnly || manages || actor.OrganizationId == org;
        var peers = canSeeMembers && org is not null
            ? w.Characters.Where(c => c.OrganizationId == org && c.Id != actor.Id).ToArray()
            : [];
        ids = peers.Select(c => c.Id).ToArray();
        if (!ids.SequenceEqual(memberIds))
        {
            string? previous = memberIds.ElementAtOrDefault(members.Selected);
            bool first = memberIds.Length == 0;
            memberIds = ids;
            members.Clear();
            foreach (var c in peers) members.AddItem(c.Name);
            members.Select(previous is not null ? Array.IndexOf(ids, previous) : first && ids.Length > 0 ? 0 : -1);
        }
        var policies = w.OrganizationPolicies.Where(p => !PlayerKnowledgeOnly || local.Any(o => o.Id == p.OrganizationId));
        details.Text = "目前生效政策（上方為待套用設定）\n" + string.Join("\n", policies.Select(p => $"{p.OrganizationId}: 開放 {p.OpenApplications}、上限 {p.MaximumMembers}、聲望 {p.MinimumReputation}、成員任務 {p.MissionsMembersOnly}")) +
            "\n\n成員\n" + string.Join("\n", peers.Select(c => $"{c.Name}: {c.Position}")) +
            (org is not null && (!PlayerKnowledgeOnly || manages) ?
                $"\n可用錢財：{Inventory.Balance(w, org, "spirit-stone")}" : "") +
            (org is not null && rewardGoods.Visible ? "\n福利庫存：" +
                string.Join("、", goods.Skip(1).Select(item => $"{ItemName(w, item)} {Inventory.Balance(w, org, item)}")) : "") +
            (activeCreeds is { Length: > 0 } ? "\n現行信條 " + string.Join("、", activeCreeds) : "");
    }

    private static string ItemName(WorldState world, string item) =>
        world.Items.SingleOrDefault(definition => definition.Id == item)?.Name ?? item;
}
