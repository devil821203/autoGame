using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class CombatPanel : VBoxContainer
{
	public bool PlayerKnowledgeOnly { get; init; }
	public Func<WorldState> ReadWorld { get; set; } = null!;
	public event Action<ActionIntent>? Requested;
	private OptionButton targets = null!;
	private RichTextLabel details = null!;
	private Label guidance = null!;
	private HBoxContainer legacyActions = null!;
	private string[] targetIds = [];
	public string DetailsText => details.Text;

	public override void _Ready()
	{
		guidance = new Label();
		AddChild(guidance);
		targets = new OptionButton(); AddChild(targets);
		var controls = new HBoxContainer(); AddChild(controls);
		Add(controls, "玩家交戰", () => Command(ActionKind.Engage));
		legacyActions = new HBoxContainer();
		controls.AddChild(legacyActions);
		Add(legacyActions, "強擊（1 丹藥）", () => Command(ActionKind.PowerStrike));
		Add(legacyActions, "戰中治療（1 丹藥）", () => Command(ActionKind.CombatHeal));
		Add(legacyActions, "嘗試撤退", () => Command(ActionKind.Retreat));
		Add(legacyActions, "戰後治療（需時間）", () => Command(ActionKind.Heal));
		details = new RichTextLabel { CustomMinimumSize = new Vector2(0, 300), SizeFlagsVertical = SizeFlags.ExpandFill }; AddChild(details);
	}

	private static void Add(HBoxContainer parent, string text, Action action)
	{
		var button = new Button { Text = text }; button.Pressed += action; parent.AddChild(button);
	}

	public void Command(ActionKind kind)
	{
		var w = ReadWorld(); string actor = w.ControlledCharacterId;
		if (kind == ActionKind.Heal)
		{
			Submit(w, new("ui-combat:" + w.NextSequence, actor, actor, "pill", 1, 0, DecisionSource.Player, ActionKind.Heal));
			return;
		}
		var battle = w.Combats.SingleOrDefault(c => c.Status == CombatStatus.Active && (c.InitiatorId == actor || c.DefenderId == actor));
		string? target = battle is not null && kind != ActionKind.Engage ? (battle.InitiatorId == actor ? battle.DefenderId : battle.InitiatorId) :
			targets.Selected >= 0 && targets.Selected < targetIds.Length ? targetIds[targets.Selected] : null;
		if (target is null) return;
		if (PlayerKnowledgeOnly && kind == ActionKind.Engage)
		{
			var player = w.Characters.Single(c => c.Id == actor);
			if (!w.Characters.Any(c => c.Id == target && CanSeeTarget(w, player, c))) return;
		}
		Submit(w, new("ui-combat:" + w.NextSequence, actor, target, kind is ActionKind.PowerStrike or ActionKind.CombatHeal ? "pill" : "combat", 1, 0, DecisionSource.Player, kind));
	}

	private void Submit(WorldState world, ActionIntent intent)
	{
		if (!PlayerKnowledgeOnly || ActionValidator.Validate(world, intent) is null)
			Requested?.Invoke(intent);
	}

	private static bool CanSeeTarget(WorldState world, CharacterState actor, CharacterState target) =>
		target.Id != actor.Id && target.Hostile && target.Health > 0 && target.RegionId == actor.RegionId &&
		(world.HexMap is { } map ? HexNavigation.Position(map, actor) == HexNavigation.Position(map, target) : target.DemoLocationId == actor.DemoLocationId);

	public void Refresh(WorldState w)
	{
		var actor = w.Characters.Single(c => c.Id == w.ControlledCharacterId);
		bool playable = w.Characters.Any(c => c.DemoRole is not null);
		legacyActions.Visible = !playable;
		guidance.Text = playable ? "抵達敵人所在的地塊後，選擇對手並交戰。" :
			"初版戰鬥：固定 Tick 自動互擊；不永久死亡。技能／戰中治療消耗丹藥，撤退可能失敗。";
		var enemies = w.Characters.Where(c => c.Hostile && c.RegionId == actor.RegionId && (!w.DemoMapEnabled || c.DemoLocationId == actor.DemoLocationId) &&
			(!playable || c.Health > 0 && c.HexPosition == actor.HexPosition)).ToArray();
		if (PlayerKnowledgeOnly) enemies = enemies.Where(c => CanSeeTarget(w, actor, c)).ToArray();
		var ids = enemies.Select(c => c.Id).ToArray();
		if (!ids.SequenceEqual(targetIds))
		{
			string? selected = targetIds.ElementAtOrDefault(targets.Selected);
			bool first = targetIds.Length == 0;
			targetIds = ids; targets.Clear();
			foreach (var enemy in enemies) targets.AddItem(enemy.Name);
			targets.Select(selected is not null ? Array.IndexOf(ids, selected) : first && ids.Length > 0 ? 0 : -1);
		}
		if (w.CombatRules is null) { details.Text = "此世界未啟用戰鬥，請先建立階段 3 戰鬥情境。"; return; }
		if (PlayerKnowledgeOnly)
		{
			details.Text = PlayerCombatDetails(w, actor, enemies);
			return;
		}
		if (playable)
		{
			details.Text = $"生命 {actor.Health}｜戰鬥經驗 {actor.CombatExperience}\n所在地敵人\n" +
				string.Join("\n",enemies.Select(enemy => $"{enemy.Name}｜生命 {enemy.Health}").DefaultIfEmpty("無"));
			return;
		}
		details.Text = $"玩家生命 {actor.Health}｜丹藥 {Inventory.Balance(w, actor.Id, "pill")}｜戰鬥經驗 {actor.CombatExperience}\n" +
			$"回合間隔 {w.CombatRules.RoundTicks} Tick｜撤退成功率 {w.CombatRules.RetreatChance:P0}\n\n可見敵人\n" +
			string.Join("\n", enemies.Select(e => { var s = CharacterProgression.Stats(e, w.Advancement); return $"{e.Name}: 生命 {e.Health}, 攻擊 {s.Attack}, 防禦 {s.Defense}"; })) +
			"\n\n近期戰鬥\n" + string.Join("\n", w.Combats.TakeLast(20).Select(c => $"{c.InitiatorId} vs {c.DefenderId}: {c.Status} / {c.Rounds} 回合 / 勝者 {c.WinnerId ?? "無"}" + (c.Status == CombatStatus.Active ? $" / 下回合 Tick {c.NextRoundTick}" : ""))) +
			"\n\n戰利品（來自敗方庫存）\n" + string.Join("\n", w.Loot.TakeLast(15).Select(l => $"[{l.Tick}] {l.LoserId} → {l.WinnerId}: {l.Quantity} {l.ResourceId}")) +
			"\n\n戰鬥事件\n" + string.Join("\n", w.Events.Where(e => e.Kind is "CombatRound" or "CombatEnded" or "Retreated" or "RetreatFailed").TakeLast(15).Select(e => $"[{e.Tick}] {e.Kind}: {e.Detail}"));
	}

	private static string PlayerCombatDetails(WorldState world, CharacterState actor, CharacterState[] enemies)
	{
		var encounters = world.Combats.Where(c => c.InitiatorId == actor.Id || c.DefenderId == actor.Id ||
			c.Allies?.Contains(actor.Id) == true).ToArray();
		var encounterIds = encounters.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
		var loot = world.Loot.Where(l => l.WinnerId == actor.Id || l.LoserId == actor.Id);
		var events = world.Events.Where(e => e.Kind is "CombatRound" or "CombatEnded" ? encounterIds.Contains(e.ActionId) :
			(e.Kind is "Retreated" or "RetreatFailed") && e.Detail == actor.Id);
		return $"生命 {actor.Health}｜戰鬥經驗 {actor.CombatExperience}\n所在地敵人\n" +
			string.Join("\n", enemies.Select(enemy => $"{enemy.Name}｜生命 {enemy.Health}").DefaultIfEmpty("無")) +
			"\n\n本人戰鬥\n" + string.Join("\n", encounters.TakeLast(20).Select(c => $"{c.InitiatorId} vs {c.DefenderId}: {c.Status} / {c.Rounds} 回合")) +
			"\n\n本人戰利品\n" + string.Join("\n", loot.TakeLast(15).Select(l => $"[{l.Tick}] {l.LoserId} → {l.WinnerId}: {l.Quantity} {l.ResourceId}")) +
			"\n\n本人戰鬥事件\n" + string.Join("\n", events.TakeLast(15).Select(e => $"[{e.Tick}] {e.Kind}: {e.Detail}"));
	}
}
