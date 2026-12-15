using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class SocialPanel : VBoxContainer
{
    public bool PlayerKnowledgeOnly { get; init; }
    public Func<WorldState> ReadWorld { get; set; } = null!;
    public event Action<ActionIntent>? Requested;
    private OptionButton targets = null!;
    private OptionButton incoming = null!;
    private RichTextLabel details = null!;
    private string[] targetIds = [], offerIds = [];
    public string DetailsText => details.Text;
    public override void _Ready()
    {
        AddChild(new Label { Text = "邀請不會強制建立關係；NPC 自行評估接受或拒絕。援助消耗藥材，授課須付費。" });
        targets = new OptionButton(); AddChild(targets);
        var buttons = new HBoxContainer(); AddChild(buttons);
        Add(buttons, "邀請合作", ActionKind.InviteCooperation); Add(buttons, "邀請收徒", ActionKind.InviteApprentice); Add(buttons, "邀請加入宗門", ActionKind.InviteRecruit);
        Add(buttons, "援助1藥材", ActionKind.AssistPartner); Add(buttons, "向師父學習", ActionKind.StudyWithMentor);
        incoming = new OptionButton(); AddChild(incoming);
        var replies = new HBoxContainer(); AddChild(replies); Add(replies, "接受發給玩家的邀請", ActionKind.AcceptSocialOffer); Add(replies, "拒絕發給玩家的邀請", ActionKind.DeclineSocialOffer);
        details = new RichTextLabel { CustomMinimumSize = new Vector2(0, 280), SizeFlagsVertical = SizeFlags.ExpandFill }; AddChild(details);
    }
    private void Add(HBoxContainer row, string text, ActionKind kind)
    {
        var button = new Button { Text = text }; button.Pressed += () => Command(kind); row.AddChild(button);
    }
    public void SelectTarget(string id) { int n = Array.IndexOf(targetIds, id); if (n >= 0) targets.Select(n); }
    public void Command(ActionKind kind)
    {
        var w = ReadWorld(); string? target = targets.Selected >= 0 && targets.Selected < targetIds.Length ? targetIds[targets.Selected] : null;
        var actor = w.Characters.Single(c => c.Id == w.ControlledCharacterId);
        string? offerId = null;
        if (kind is ActionKind.AcceptSocialOffer or ActionKind.DeclineSocialOffer)
        {
            if (incoming.Selected < 0 || incoming.Selected >= offerIds.Length) return;
            offerId = offerIds[incoming.Selected];
            target = w.SocialOffers.SingleOrDefault(o => o.Id == offerId && o.ToId == actor.Id && o.Status == SocialOfferStatus.Pending)?.FromId;
        }
        if (target is null) return;
        if (PlayerKnowledgeOnly && offerId is null && !w.Characters.Any(peer => peer.Id == target && CanContact(w, actor, peer))) return;
        var intent = new ActionIntent("ui-social:" + w.NextSequence, actor.Id, target, "social", 1, 0, DecisionSource.Player, kind, SocialOfferId: offerId);
        if (PlayerKnowledgeOnly && ActionValidator.Validate(w, intent) is not null) return;
        Requested?.Invoke(intent);
    }
    public void Refresh(WorldState w)
    {
        var actor = w.Characters.Single(c => c.Id == w.ControlledCharacterId);
        var peers = w.Characters.Where(c => CanContact(w, actor, c)).ToArray();
        UpdateOptions(targets, ref targetIds, peers.Select(p => p.Id).ToArray(), peers.Select(p => p.Name));
        var offers = w.SocialOffers.Where(o => o.ToId == actor.Id && o.Status == SocialOfferStatus.Pending).ToArray();
        UpdateOptions(incoming, ref offerIds, offers.Select(o => o.Id).ToArray(), offers.Select(o => o.Kind + ":" + o.FromId));
        var history = w.SocialOffers.Where(o => !PlayerKnowledgeOnly || o.FromId == actor.Id || o.ToId == actor.Id);
        var relationships = w.Relationships.Where(r => !PlayerKnowledgeOnly || r.FromId == actor.Id || r.ToId == actor.Id);
        var memberships = w.Characters.Where(c => (!PlayerKnowledgeOnly || c.Id == actor.Id) && (c.MentorId is not null || c.OrganizationId is not null));
        details.Text = w.SocialRules is null ? "此世界未啟用社交；請建立社交新情境。" :
            "邀請\n" + string.Join("\n", history.TakeLast(20).Select(o => $"{o.FromId} → {o.ToId}: {o.Kind} / {o.Status} / 截止 {(o.ExpiresAtSeconds is {} due?$"{due}秒（剩餘{Math.Max(0,due-w.Time!.DiscreteEvents!.WorldTime)}秒）":o.ExpiresTick+" Tick")}")) +
            "\n\n稀疏關係（僅保存已互動關係）\n" + string.Join("\n", relationships.TakeLast(30).Select(r =>
                $"{r.FromId} → {r.ToId}｜好感 {r.Affinity}｜信任 {r.Trust}｜仇恨 {r.Grudge}｜合作 {r.Cooperating}" +
                (w.SocialRules.RelationshipDetails is null ? "" : $"｜熟悉 {r.Familiarity}｜敬畏 {r.Awe}") +
                (r.LastInteraction is { } interaction ? $"｜最近互動 {InteractionName(interaction.Kind)}（第 {interaction.Tick} 刻）" : ""))) +
            "\n\n師徒與成員\n" + string.Join("\n", memberships.Select(c => $"{c.Name}: 師父 {c.MentorId ?? "無"}, 組織 {c.OrganizationId ?? "無"}, 職位 {c.Position}")) +
            $"\n\n授課原價 {w.SocialRules!.LessonPrice} 錢財；玩家師父目前報價：" +
            (actor.MentorId is null ? "無師父" : SocialPricing.Lesson(w.SocialRules, w.Relationships.FirstOrDefault(r => r.FromId == actor.MentorId && r.ToId == actor.Id)?.Trust ?? 0).ToString()) +
            $"；互動冷卻 {w.SocialRules.CooldownTicks} Tick。任免、政策及獎勵請至「組織治理」。";
    }

    private static string InteractionName(RelationshipInteractionKind? kind) => kind switch
    {
        RelationshipInteractionKind.Cooperation => "合作",
        RelationshipInteractionKind.Apprenticeship => "收徒",
        RelationshipInteractionKind.Recruitment => "招募",
        RelationshipInteractionKind.Succession => "接任",
        RelationshipInteractionKind.Assistance => "互助",
        RelationshipInteractionKind.Lesson => "授課",
        RelationshipInteractionKind.Trade => "成交",
        RelationshipInteractionKind.Mission => "委託",
        RelationshipInteractionKind.Reward => "獎勵",
        RelationshipInteractionKind.Expulsion => "驅逐",
        RelationshipInteractionKind.Attack => "受襲",
        _ => "歷史互動"
    };

    private bool CanContact(WorldState world, CharacterState actor, CharacterState peer) =>
        peer.Id != actor.Id && peer.RegionId == actor.RegionId && !peer.Hostile &&
        (!PlayerKnowledgeOnly || (world.HexMap is { } map
            ? HexNavigation.Position(map, actor).DistanceTo(HexNavigation.Position(map, peer)) <= 1
            : peer.DemoLocationId == actor.DemoLocationId));

    private static void UpdateOptions(OptionButton control, ref string[] ids, string[] next, IEnumerable<string> labels)
    {
        if (ids.SequenceEqual(next)) return;
        string? selected = ids.ElementAtOrDefault(control.Selected);
        bool firstPopulation = ids.Length == 0;
        ids = next;
        control.Clear();
        foreach (string label in labels) control.AddItem(label);
        control.Select(selected is not null ? Array.IndexOf(next, selected) : firstPopulation && next.Length > 0 ? 0 : -1);
    }
}
