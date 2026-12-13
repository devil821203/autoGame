using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class GovernancePanel : VBoxContainer
{
    public bool PlayerKnowledgeOnly { get; init; }
    internal string DisplayText => details.Text;
    public Func<WorldState> ReadWorld { get; set; } = null!;
    public event Action<ActionIntent>? Requested;
    private OptionButton organizations = null!, members = null!, rewardGoods = null!;
    private CheckBox applications = null!, privateMissions = null!;
    private SpinBox capacity = null!, reputation = null!, reward = null!;
    private RichTextLabel details = null!;
    private string[] orgIds = [], memberIds = [];
    private string[] rewardIds = [];
    public override void _Ready()
    {
        AddChild(new Label { Text = "在社交情境使用。政策僅由領導者設定；任務限制於發布時生效。" });
        organizations = new OptionButton(); AddChild(organizations);
        organizations.ItemSelected += _ => Refresh(ReadWorld());
        applications = new CheckBox { Text = "開放主動申請（NPC 自主評估）" }; AddChild(applications);
        privateMissions = new CheckBox { Text = "新發布任務僅限成員" }; AddChild(privateMissions);
        capacity = Number("入門人數上限", 1, 10000, 30);
        reputation = Number("最低聲望", 0, 1000000, 0);
        var policies = new HFlowContainer(); AddChild(policies);
        Button(policies, "套用政策", ActionKind.SetOrganizationPolicy);
        Button(policies, "玩家申請加入", ActionKind.ApplyToOrganization);
        Button(policies, "玩家退出", ActionKind.LeaveOrganization);
        members = new OptionButton(); AddChild(members);
        rewardGoods = new OptionButton { Name = "MemberWelfareGoods", Visible = false };
        AddChild(rewardGoods);
        reward = Number("發放數量", 1, 1000000, 10);
        rewardGoods.ItemSelected += index => reward.Value = index == 0 ? 10 : 1;
        var actions = new HFlowContainer(); AddChild(actions);
        Button(actions, "任命長老", ActionKind.PromoteMember); Button(actions, "降為成員", ActionKind.DemoteMember);
        Button(actions, "逐出組織", ActionKind.ExpelMember); Button(actions, "發放獎勵／福利", ActionKind.RewardMember);
        Button(actions, "提名繼任者（須對方同意）", ActionKind.InviteSuccessor);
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
        if (organizations.Selected < 0 || organizations.Selected >= orgIds.Length) return;
        var w = ReadWorld(); string org = orgIds[organizations.Selected];
        bool self = kind is ActionKind.SetOrganizationPolicy or ActionKind.ApplyToOrganization or ActionKind.LeaveOrganization;
        if (!self && (members.Selected < 0 || members.Selected >= memberIds.Length)) return;
        string rewardItem = rewardIds.ElementAtOrDefault(rewardGoods.Selected) ?? "spirit-stone";
        var intent = new ActionIntent("ui-governance:" + w.NextSequence, w.ControlledCharacterId, self ? org : memberIds[members.Selected],
            kind == ActionKind.InviteSuccessor ? "social" : kind == ActionKind.RewardMember ? rewardItem : "organization", kind == ActionKind.RewardMember ? (long)reward.Value : 1,
            0, DecisionSource.Player, kind, Policy: kind == ActionKind.SetOrganizationPolicy ? new(org, applications.ButtonPressed, (int)capacity.Value, (long)reputation.Value, privateMissions.ButtonPressed) : null, OrganizationId: org);
        if (PlayerKnowledgeOnly && ((!self && !w.Organizations.Any(o => o.Id == org && o.LeaderId == w.ControlledCharacterId)) ||
            ActionValidator.Validate(w, intent) is not null)) return;
        Requested?.Invoke(intent);
    }
    public void Refresh(WorldState w)
    {
        var actor = w.Characters.Single(c => c.Id == w.ControlledCharacterId);
        var local = w.Organizations.Where(o => o.RegionId == actor.RegionId).ToArray();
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
        bool manages = local.Any(o => o.Id == org && o.LeaderId == actor.Id);
        string[] goods = manages ? ["spirit-stone", .. w.SocialRules?.MemberWelfareItems ?? []] : ["spirit-stone"];
        if (!goods.SequenceEqual(rewardIds))
        {
            string? selected = rewardIds.ElementAtOrDefault(rewardGoods.Selected);
            rewardIds = goods;
            rewardGoods.Clear();
            foreach (string item in goods) rewardGoods.AddItem(ItemName(w, item));
            rewardGoods.Select(Math.Max(0, Array.IndexOf(rewardIds, selected)));
        }
        rewardGoods.Visible = goods.Length > 1;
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
                string.Join("、", goods.Skip(1).Select(item => $"{ItemName(w, item)} {Inventory.Balance(w, org, item)}")) : "");
    }

    private static string ItemName(WorldState world, string item) =>
        world.Items.SingleOrDefault(definition => definition.Id == item)?.Name ?? item;
}
