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
    private Button nonAggression = null!;
    private string[] targetIds = [], offerIds = [];
    public string DetailsText => details.Text;
    public override void _Ready()
    {
        AddChild(new Label { Text = "邀請不會強制建立關係；NPC 自行評估接受或拒絕。援助消耗藥材，授課須付費。" });
        targets = new OptionButton(); AddChild(targets);
        var buttons = new HFlowContainer(); AddChild(buttons);
        nonAggression = Add(buttons, "提議互不侵犯", ActionKind.InviteNonAggression);
        nonAggression.Name = "ProposeNonAggression";
        nonAggression.Hide();
        targets.ItemSelected += _ => Refresh(ReadWorld());
        Add(buttons, "邀請合作", ActionKind.InviteCooperation); Add(buttons, "邀請收徒", ActionKind.InviteApprentice); Add(buttons, "邀請加入宗門", ActionKind.InviteRecruit);
        Add(buttons, "援助1藥材", ActionKind.AssistPartner); Add(buttons, "向師父學習", ActionKind.StudyWithMentor);
        incoming = new OptionButton(); AddChild(incoming);
        var replies = new HBoxContainer();
        AddChild(replies);
        Add(replies, "接受發給玩家的邀請", ActionKind.AcceptSocialOffer).Name = "AcceptSocialOffer";
        Add(replies, "拒絕發給玩家的邀請", ActionKind.DeclineSocialOffer);
        details = new RichTextLabel { CustomMinimumSize = new Vector2(0, 280), SizeFlagsVertical = SizeFlags.ExpandFill }; AddChild(details);
    }
    private Button Add(Container row, string text, ActionKind kind)
    {
        var button = new Button { Text = text }; button.Pressed += () => Command(kind); row.AddChild(button);
        return button;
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
        nonAggression.Visible = w.SocialRules?.NonAggressionDays is not null && actor.Position == OrganizationPosition.Leader;
        if (nonAggression.Visible)
        {
            string? target = targets.Selected >= 0 ? targetIds.ElementAtOrDefault(targets.Selected) : null;
            string? reason = target is null ? "須選擇在場的另一位組織首領。" : ActionValidator.Validate(w,
                new("preview-nonaggression", actor.Id, target, "social", 1, 0, DecisionSource.Player, ActionKind.InviteNonAggression));
            nonAggression.Disabled = reason is not null;
            nonAggression.TooltipText = reason ?? $"雙方同意後，{w.SocialRules!.NonAggressionDays} 日內不得對彼此發動攻擊。";
        }
        var offers = w.SocialOffers.Where(o => o.ToId == actor.Id && o.Status == SocialOfferStatus.Pending).ToArray();
        UpdateOptions(incoming, ref offerIds, offers.Select(o => o.Id).ToArray(), offers.Select(o => OfferName(o.Kind) + ":" + o.FromId));
        var history = w.SocialOffers.Where(o => !PlayerKnowledgeOnly || o.FromId == actor.Id || o.ToId == actor.Id);
        var relationships = w.Relationships.Where(r => !PlayerKnowledgeOnly || r.FromId == actor.Id || r.ToId == actor.Id);
        var memberships = w.Characters.Where(c => (!PlayerKnowledgeOnly || c.Id == actor.Id) && (c.MentorId is not null || c.OrganizationId is not null));
        details.Text = w.SocialRules is null ? "此世界未啟用社交；請建立社交新情境。" :
            "邀請\n" + string.Join("\n", history.TakeLast(20).Select(o => $"{o.FromId} → {o.ToId}: {OfferName(o.Kind)} / {o.Status} / 截止 {(o.ExpiresAtSeconds is {} due?$"{due}秒（剩餘{Math.Max(0,due-w.Time!.DiscreteEvents!.WorldTime)}秒）":o.ExpiresTick+" Tick")}")) +
            "\n\n稀疏關係（僅保存已互動關係）\n" + string.Join("\n", relationships.TakeLast(30).Select(r => SocialRelationshipValues.Effective(w, r)).Select(r =>
                $"{r.FromId} → {r.ToId}｜好感 {r.Affinity}｜信任 {r.Trust}｜仇恨 {r.Grudge}｜合作 {r.Cooperating}" +
                (w.SocialRules.RelationshipDetails is null ? "" : $"｜熟悉 {r.Familiarity}｜敬畏 {r.Awe}") +
                (r.LastInteraction is { } interaction ? $"｜最近互動 {InteractionName(interaction.Kind)}（第 {interaction.Tick} 刻）" : ""))) +
            "\n\n師徒與成員\n" + string.Join("\n", memberships.Select(c => $"{c.Name}: 師父 {c.MentorId ?? "無"}, 組織 {c.OrganizationId ?? "無"}, 職位 {c.Position}")) +
            $"\n\n授課原價 {w.SocialRules!.LessonPrice} 錢財；玩家師父目前報價：" +
            (actor.MentorId is null ? "無師父" : SocialPricing.Lesson(w.SocialRules, w.Relationships.FirstOrDefault(r => r.FromId == actor.MentorId && r.ToId == actor.Id) is { } relation
                ? SocialRelationshipValues.Current(w, relation, mentorship: true).Trust : 0).ToString()) +
            $"；互動冷卻 {w.SocialRules.CooldownTicks} Tick。任免、政策及獎勵請至「組織治理」。";
        if (w.HexMap?.DemoRegionalReputation is not null)
        {
            int InRegion(RegionalReputationKind kind) => DemoRegionalReputation.Score(w, actor.Id, actor.RegionId, kind);
            details.Text += $"\n\n本地聲望｜武力 {InRegion(RegionalReputationKind.Martial)}｜商業 {InRegion(RegionalReputationKind.Commercial)}" +
                $"｜專業 {InRegion(RegionalReputationKind.Professional)}｜社會 {InRegion(RegionalReputationKind.Social)}";
        }
        if (nonAggression.Visible && actor.OrganizationId is { } own && w.Time?.DiscreteEvents is { } time)
        {
            var pacts = w.SocialOffers.Select(offer => offer.NonAggression).OfType<NonAggressionTerms>()
                .Where(terms => terms.EndsAt > time.WorldTime && (terms.ProposerOrganizationId == own || terms.RecipientOrganizationId == own));
            foreach (var pact in pacts)
            {
                string other = pact.ProposerOrganizationId == own ? pact.RecipientOrganizationId : pact.ProposerOrganizationId;
                details.Text += $"\n互不侵犯｜{w.Organizations.Single(item => item.Id == other).Name}｜剩餘 {pact.EndsAt - time.WorldTime} 秒";
            }
        }
    }

    private static string OfferName(SocialOfferKind kind) => kind == SocialOfferKind.NonAggression ? "互不侵犯" : kind.ToString();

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
        RelationshipInteractionKind.NonAggression => "簽訂互不侵犯",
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
