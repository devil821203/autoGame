using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class BoardBattlePanel : VBoxContainer
{
    public Func<WorldState> ReadWorld { get; set; } = null!;
    public bool ObservationOnly { get; init; }
    public event Action<ActionIntent>? Requested;
    public event Action? AdvanceRound;
    private Label guidance = null!;
    private Button nextRound = null!;
    private HFlowContainer manualOrders = null!;
    private readonly Dictionary<(BattleSide, int, int), Button> cells = [];
    private readonly Dictionary<string, int> displayedHealth = new(StringComparer.Ordinal);
    private readonly Dictionary<Button, Tween> hitEffects = [];
    private readonly Dictionary<Panel, Tween> attackEffects = [];
    private readonly StyleBoxFlat attackHighlight = new()
    {
        BgColor = new Color(0.96f, 0.69f, 0.26f, 0.16f),
        BorderColor = new Color(1f, 0.80f, 0.39f),
        BorderWidthLeft = 2, BorderWidthTop = 2, BorderWidthRight = 2, BorderWidthBottom = 2
    };
    private ScrollContainer battlefield = null!;
    private HBoxContainer cameraControls = null!;
    private CheckButton followCamera = null!;
    private Button zoomOut = null!, zoomIn = null!;
    private Label zoomLevel = null!;
    private Button? followedCell;
    private Vector2 dragScroll;
    private bool dragging;
    private int centerFrames;
    private static readonly int[] ZoomLevels = [75, 100, 125, 150, 200, 250, 300];
    private int zoomIndex = 1;
    private Label status = null!, selection = null!;
    private RichTextLabel log = null!;
    private CheckButton autoCombat = null!, autoRetreat = null!, manualBattle = null!;
    private Button submit = null!, attack = null!, retreat = null!;
    private Button useTechnique = null!;
    private Button earthStep = null!;
    private Button reinforce = null!;
    private Button guideWater = null!;
    private Button combatMedicine = null!;
    private OptionButton attackTargets = null!;
    private OptionButton attackChannel = null!;
    private OptionButton attackElement = null!;
    private OptionButton techniqueChoices = null!;
    private BoardTechniqueChoice[] techniques = [];
    private string[] enemyIds = [];
    public bool AttackEnabled => attack is not null && !attack.Disabled;
    private BattleCell? move;
    private string? target;
    private bool choosingEarthStep;
    private Texture2D wolfIcon = null!;
    private int displayedRound = -1;
    private string? displayedBattleId;
    private long displayedEventBoundary;
    private bool advancingRound;
    public string StatusText => status.Text;
    internal string CombatLogText => log.Text;
    public override void _Ready()
    {
        wolfIcon = GD.Load<Texture2D>("res://assets/monsters/mountain_wolf_v01.png");
        LoadWolfFrames();
        LoadWandererFrames();
        guidance = new Label(); AddChild(guidance);
        var strategy = new HFlowContainer { Visible = !ObservationOnly }; AddChild(strategy);
        autoCombat = new CheckButton { Text = "玩家自動戰鬥", TooltipText = "啟用後每輪自動移動與普攻，手動提交的當輪指令優先；仍需推進Tick。" };
        strategy.AddChild(autoCombat); autoCombat.Toggled += SetAutoCombat;
        manualBattle = new CheckButton { Name = "BoardManualOrders", Text = "手動下令", Visible = false };
        strategy.AddChild(manualBattle);
        manualBattle.Toggled += _ => Refresh(ReadWorld());
        status = new(); AddChild(status);
        cameraControls = new HBoxContainer();
        AddChild(cameraControls);
        followCamera = new CheckButton { Name = "FollowCamera", Text = "跟隨角色", ButtonPressed = true,
            TooltipText = "將自己的角色置於視野內。可用捲軸或按住滑鼠中鍵自由平移。" };
        followCamera.Toggled += enabled => { if (enabled) QueueCameraCenter(); };
        cameraControls.AddChild(followCamera);
        zoomOut = new Button { Name = "CameraZoomOut", Text = "縮小" };
        zoomOut.Pressed += () => SetCameraZoom(zoomIndex - 1);
        cameraControls.AddChild(zoomOut);
        zoomLevel = new Label();
        cameraControls.AddChild(zoomLevel);
        zoomIn = new Button { Name = "CameraZoomIn", Text = "放大" };
        zoomIn.Pressed += () => SetCameraZoom(zoomIndex + 1);
        cameraControls.AddChild(zoomIn);
        battlefield = new ScrollContainer { Name = "Battlefield", CustomMinimumSize = new(0, 245), SizeFlagsVertical = SizeFlags.ExpandFill };
        AddChild(battlefield);
        battlefield.Resized += QueueCameraCenter;
        battlefield.VisibilityChanged += QueueCameraCenter;
        battlefield.GetHScrollBar().GuiInput += StopFollowingOnScroll;
        battlefield.GetVScrollBar().GuiInput += StopFollowingOnScroll;
        var boards = new HBoxContainer();
        boards.Resized += QueueCameraCenter;
        battlefield.AddChild(boards);
        foreach (var side in Enum.GetValues<BattleSide>())
        {
            var box = new VBoxContainer(); boards.AddChild(box); box.AddChild(new Label { Text = side == BattleSide.Left ? "左方：後排 → 前排" : "右方：前排 ← 後排" });
            var grid = new GridContainer { Columns = 5 }; box.AddChild(grid);
            for (int row = 0; row < 5; row++) for (int column = 0; column < 5; column++)
            {
                int r = row, d = side == BattleSide.Left ? 4 - column : column;
                var button = new Button { Name = $"BattleCell_{side}_{r}_{d}", CustomMinimumSize = new(82, 58), Text = $"{r},{d}" };
                button.AddThemeConstantOverride("icon_max_width", 26);
                button.Pressed += () => Click(side, new(r, d)); grid.AddChild(button); cells[(side, r, d)] = button;
            }
        }
        SetCameraZoom(zoomIndex);
        selection = new(); AddChild(selection);
        var controls = manualOrders = new HFlowContainer(); AddChild(controls);
        nextRound = new Button { Text = "觀看下一回合" }; AddChild(nextRound);
        nextRound.Pressed += () => ShowResolvedRound(() => AdvanceRound?.Invoke());
        retreat = new Button { Name = "BoardRetreat", Text = "嘗試撤退", Visible = false };
        strategy.AddChild(retreat);
        retreat.Pressed += () =>
        {
            var world = ReadWorld();
            if (world.BoardBattle is not { } battle) return;
            var order = RetreatIntent(world, battle);
            if (ActionValidator.Validate(world, order) is null) Requested?.Invoke(order);
        };
        autoRetreat = new CheckButton { Name = "AutoRetreatPermission", Text = "授權自動撤退", Visible = false };
        strategy.AddChild(autoRetreat);
        autoRetreat.Toggled += enabled =>
        {
            var world = ReadWorld();
            if (world.BoardBattle is { } battle)
                Requested?.Invoke(new("ui-auto-retreat:" + world.NextSequence, world.ControlledCharacterId, battle.Id,
                    "auto-retreat", enabled ? 1 : 0, 0, DecisionSource.Player, ActionKind.SetBoardAutoRetreat));
        };
        techniqueChoices = new OptionButton { Name = "BoardTechniqueChoices", Visible = false };
        strategy.AddChild(techniqueChoices);
        techniqueChoices.ItemSelected += _ => Refresh(ReadWorld());
        useTechnique = new Button { Name = "UseBoardTechnique", Text = "施展招式", Visible = false };
        strategy.AddChild(useTechnique);
        useTechnique.Pressed += () =>
        {
            var world = ReadWorld();
            if (TechniqueIntent(world) is { } order && ActionValidator.Validate(world, order) is null)
                Requested?.Invoke(order);
        };
        earthStep = new Button { Name = "BoardEarthStep", Text = "土遁", Visible = false };
        strategy.AddChild(earthStep);
        earthStep.Pressed += () =>
        {
            choosingEarthStep = !choosingEarthStep;
            Refresh(ReadWorld());
        };
        reinforce = new Button { Name = "BoardReinforce", Text = "護體", Visible = false };
        strategy.AddChild(reinforce);
        reinforce.Pressed += () =>
        {
            var world = ReadWorld();
            if (world.BoardBattle is not { } battle) return;
            var order = ReinforcementIntent(world, battle);
            if (ActionValidator.Validate(world, order) is not null) return;
            choosingEarthStep = false;
            Requested?.Invoke(order);
            Refresh(ReadWorld());
        };
        combatMedicine = new Button { Name = "BoardCombatMedicine", Text = "使用止血散", Visible = false };
        strategy.AddChild(combatMedicine);
        combatMedicine.Pressed += () =>
        {
            var world = ReadWorld();
            var order = CombatMedicineIntent(world);
            if (ActionValidator.Validate(world, order) is null) Requested?.Invoke(order);
        };
        controls.AddChild(new Label { Text = "攻擊目標：" });
        attackTargets = new OptionButton { Name = "BoardAttackTargets", CustomMinimumSize = new(180, 0) }; controls.AddChild(attackTargets);
        attackTargets.ItemSelected += index => { target = index > 0 && index <= enemyIds.Length ? enemyIds[index - 1] : null; Refresh(ReadWorld()); };
        attackChannel = new OptionButton { Name = "AttackChannel", Visible = false };
        foreach (var channel in Enum.GetValues<BoardAttackChannel>()) attackChannel.AddItem(ChannelName(channel), (int)channel);
        controls.AddChild(attackChannel);
        attackChannel.ItemSelected += _ => Refresh(ReadWorld());
        attackElement = new OptionButton { Name = "AttackElement", Visible = false };
        attackElement.AddItem("無五行附著", 0);
        foreach (var element in Enum.GetValues<DemoCombatElement>()) attackElement.AddItem(ElementName(element), (int)element);
        controls.AddChild(attackElement);
        attackElement.ItemSelected += _ => Refresh(ReadWorld());
        attack = new Button { Name = "BoardAttack", Text = "普攻" }; controls.AddChild(attack); attack.Pressed += Attack;
        guideWater = new Button { Name = "BoardGuideWater", Text = "御水", Visible = false };
        controls.AddChild(guideWater);
        guideWater.Pressed += () =>
        {
            var world = ReadWorld();
            if (WaterIntent(world) is { } order && ActionValidator.Validate(world, order) is null)
                Requested?.Invoke(order);
        };
        submit = new() { Text = "提交本輪指令" }; controls.AddChild(submit); submit.Pressed += SubmitTurn;
        var clear = new Button { Text = "清除選擇／原地等待" }; controls.AddChild(clear);
        clear.Pressed += () => { move = null; target = null; Refresh(ReadWorld()); };
        log = new() { CustomMinimumSize = new(0, 140) }; AddChild(log);
    }
    private void SetCameraZoom(int index)
    {
        zoomIndex = Math.Clamp(index, 0, ZoomLevels.Length - 1);
        int zoom = ZoomLevels[zoomIndex];
        zoomLevel.Text = $"{zoom}%";
        zoomOut.Disabled = zoomIndex == 0;
        zoomIn.Disabled = zoomIndex == ZoomLevels.Length - 1;
        foreach (var cell in cells.Values)
        {
            cell.CustomMinimumSize = new(82 * zoom / 100, 58 * zoom / 100);
            cell.AddThemeFontSizeOverride("font_size", GetThemeFontSize("font_size", "Button") * zoom / 100);
            cell.AddThemeConstantOverride("icon_max_width", 26 * zoom / 100);
        }
        QueueCameraCenter();
    }

    private void QueueCameraCenter()
    {
        if (followCamera.ButtonPressed && followedCell is not null) centerFrames = 2;
    }

    public override void _Process(double delta)
    {
        AnimateWolves();
        AnimateWanderer();
        if (centerFrames == 0 || --centerFrames != 0 || !battlefield.IsVisibleInTree() ||
            !followCamera.ButtonPressed || followedCell is null) return;

        var bounds = followedCell.GetGlobalRect();
        var viewport = battlefield.GetGlobalRect();
        var offset = bounds.GetCenter() - viewport.GetCenter();
        battlefield.ScrollHorizontal += (int)MathF.Round(offset.X);
        battlefield.ScrollVertical += (int)MathF.Round(offset.Y);
    }

    private void StopFollowingOnScroll(InputEvent input)
    {
        if (input is InputEventMouseButton { Pressed: true })
            followCamera.SetPressedNoSignal(false);
    }

    public override void _Input(InputEvent input)
    {
        if (battlefield is null || !battlefield.IsVisibleInTree())
        {
            dragging = false;
            return;
        }
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Middle } button)
        {
            if (!dragging && (!button.Pressed || !battlefield.GetGlobalRect().HasPoint(button.Position))) return;
            dragging = button.Pressed;
            if (dragging)
            {
                followCamera.SetPressedNoSignal(false);
                dragScroll = new(battlefield.ScrollHorizontal, battlefield.ScrollVertical);
            }
        }
        else if (dragging && input is InputEventMouseMotion motion)
        {
            dragScroll -= motion.Relative;
            battlefield.ScrollHorizontal = (int)dragScroll.X;
            battlefield.ScrollVertical = (int)dragScroll.Y;
            dragScroll = new(battlefield.ScrollHorizontal, battlefield.ScrollVertical);
        }
        else return;
        GetViewport().SetInputAsHandled();
    }
    private void Click(BattleSide side, BattleCell cell)
    {
        if (ObservationOnly) return;
        var w = ReadWorld(); if (w.BoardBattle is not { } b) return;
        var player = b.Fighters.SingleOrDefault(f => f.ActorId == w.ControlledCharacterId); if (player is null) return;
        if (choosingEarthStep)
        {
            if (side != player.Side) return;
            var step = new ActionIntent("ui-board-earth-step:" + w.NextSequence, player.ActorId, b.Id, "board-turn", 1, 0,
                DecisionSource.Player, ActionKind.BoardTurn, BoardTurn: new(b.Id, b.Round + 1, cell) { EarthStep = true });
            if (ActionValidator.Validate(w, step) is { } reason)
            {
                selection.Text = reason;
                return;
            }
            choosingEarthStep = false;
            Requested?.Invoke(step);
            Refresh(ReadWorld());
            return;
        }
        if (side == player.Side) move = cell;
        else target = b.Fighters.SingleOrDefault(f => f.Side == side && f.Cell == cell)?.ActorId;
        Refresh(w);
    }
    public void ToggleAutoCombat(bool enabled) => autoCombat.ButtonPressed = enabled;
    public bool AutoCombatEnabled => autoCombat.ButtonPressed;
    public void SetAutoCombat(bool enabled)
    {
        var w = ReadWorld(); if (w.BoardBattle is null) return;
        Requested?.Invoke(new("ui-board-auto:" + w.NextSequence, w.ControlledCharacterId, w.BoardBattle.Id,
            "auto-combat", enabled ? 1 : 0, 0, DecisionSource.Player, ActionKind.SetBoardAutoCombat));
    }
    public void SelectMove(BattleCell? cell) { move = cell; }
    public void SelectTarget(string? id) { target = id; }
    private static string ChannelName(BoardAttackChannel channel) => channel switch
    {
        BoardAttackChannel.Spirit => "靈魂攻擊",
        BoardAttackChannel.Spell => "術法攻擊",
        _ => "普攻"
    };
    private static string ElementName(DemoCombatElement element) => element switch
    {
        DemoCombatElement.Metal => "金",
        DemoCombatElement.Water => "水",
        DemoCombatElement.Wood => "木",
        DemoCombatElement.Fire => "火",
        DemoCombatElement.Earth => "土",
        _ => ""
    };
    private BoardAttackChannel SelectedChannel => attackChannel.Visible && target is not null
        ? (BoardAttackChannel)attackChannel.GetSelectedId() : BoardAttackChannel.Physical;
    private DemoCombatElement? SelectedElement => attackElement.Visible && target is not null && attackElement.GetSelectedId() > 0
        ? (DemoCombatElement)attackElement.GetSelectedId() : null;
    private ActionIntent Intent(WorldState w) => new("ui-board:" + w.NextSequence, w.ControlledCharacterId, w.BoardBattle!.Id,
        "board-turn", 1, 0, DecisionSource.Player, ActionKind.BoardTurn,
        BoardTurn: new(w.BoardBattle.Id, w.BoardBattle.Round + 1, move, target) { Channel = SelectedChannel, Element = SelectedElement });
    private static ActionIntent RetreatIntent(WorldState w, BoardBattle battle) =>
        new("ui-board-retreat:" + w.NextSequence, w.ControlledCharacterId, battle.Id, "board-turn", 1, 0,
            DecisionSource.Player, ActionKind.BoardTurn, BoardTurn: new(battle.Id, battle.Round + 1) { Retreat = true });
    private static ActionIntent ReinforcementIntent(WorldState w, BoardBattle battle) =>
        new("ui-board-reinforce:" + w.NextSequence, w.ControlledCharacterId, battle.Id, "board-turn", 1, 0,
            DecisionSource.Player, ActionKind.BoardTurn, BoardTurn: new(battle.Id, battle.Round + 1) { Reinforce = true });
    private static ActionIntent CombatMedicineIntent(WorldState w) =>
        new("ui-board-medicine:" + w.NextSequence, w.ControlledCharacterId, w.ControlledCharacterId,
            "bleeding-powder", 1, 0, DecisionSource.Player, ActionKind.UseCombatMedicine);
    private ActionIntent? WaterIntent(WorldState world) =>
        world.BoardBattle is { Phase: BoardBattlePhase.Active } battle && target is not null
            ? new("ui-board-water:" + world.NextSequence, world.ControlledCharacterId, battle.Id, "board-turn", 1, 0,
                DecisionSource.Player, ActionKind.BoardTurn,
                BoardTurn: new(battle.Id, battle.Round + 1, AttackTargetId: target) {
                    Channel = BoardAttackChannel.Spell, Element = DemoCombatElement.Water, GuideWater = true })
            : null;
    private ActionIntent? TechniqueIntent(WorldState world)
    {
        if (world.BoardBattle is not { Phase: BoardBattlePhase.Active } battle ||
            battle.Fighters.SingleOrDefault(fighter => fighter.ActorId == world.ControlledCharacterId) is not { } actor ||
            techniques.ElementAtOrDefault(techniqueChoices.Selected) is not { } skill)
            return null;
        var enemies = battle.Fighters.Where(fighter => fighter.Side != actor.Side &&
            !BoardBattleGeometry.Concealed(battle, fighter.ActorId, battle.Round + 1) &&
            world.Characters.Any(character => character.Id == fighter.ActorId && character.Health > 0)).ToArray();
        var enemy = enemies.Where(fighter => BoardBattleGeometry.CanTarget(actor, fighter, enemies))
            .OrderByDescending(fighter => fighter.ActorId == target)
            .ThenBy(fighter => BoardBattleGeometry.Distance(actor.Cell, fighter.Cell))
            .ThenBy(fighter => fighter.ActorId, StringComparer.Ordinal).FirstOrDefault();
        return enemy is null ? null : new("ui-board-technique:" + world.NextSequence, actor.ActorId, battle.Id,
            "board-turn", 1, 0, DecisionSource.Player, ActionKind.BoardTurn,
            BoardTurn: new(battle.Id, battle.Round + 1, AttackTargetId: enemy.ActorId) { TechniqueId = skill.Id });
    }
    public void Attack()
    {
        var w = ReadWorld();
        if (target is null || w.BoardBattle is null || ActionValidator.Validate(w, Intent(w)) is not null) return;
        Requested?.Invoke(Intent(w));
    }
    public void ChooseAttackTarget(string actorId)
    {
        int index = Array.IndexOf(enemyIds, actorId) + 1;
        if (index <= 0) return;
        attackTargets.Select(index); attackTargets.EmitSignal(OptionButton.SignalName.ItemSelected, (long)index);
    }
    public void PressAttackButton() => attack.EmitSignal(Button.SignalName.Pressed);
    public void SubmitTurn()
    {
        var w = ReadWorld(); if (w.BoardBattle is null) return;
        Requested?.Invoke(Intent(w));
    }
    internal void ShowResolvedRound(Action advance)
    {
        advancingRound = true;
        try { advance(); }
        finally { advancingRound = false; }
    }

    internal Tween? AttackAnimation(Panel highlight) => attackEffects.GetValueOrDefault(highlight);

    private void ClearRoundEffects()
    {
        foreach (var (cell, effect) in hitEffects)
        {
            effect.Kill();
            cell.SelfModulate = Colors.White;
        }
        hitEffects.Clear();
        foreach (var (overlay, effect) in attackEffects)
        {
            effect.Kill();
            overlay.Hide();
            overlay.QueueFree();
        }
        attackEffects.Clear();
    }

    private void ShowHit(Button cell, bool defeated)
    {
        if (hitEffects.Remove(cell, out var previous)) previous.Kill();
        cell.SelfModulate = defeated ? new Color(1f, 0.22f, 0.22f, 0.6f) : new Color(1f, 0.46f, 0.40f);
        var effect = CreateTween();
        hitEffects.Add(cell, effect);
        effect.TweenProperty(cell, "self_modulate", Colors.White, 0.38);
        effect.Finished += () => hitEffects.Remove(cell);
    }

    private void ShowAttackEffects(WorldState world, BoardBattle battle)
    {
        var shown = new HashSet<string>(StringComparer.Ordinal);
        for (int i = world.Events.Count - 1; i >= 0 && world.Events[i].Sequence >= displayedEventBoundary; i--)
        {
            var item = world.Events[i];
            if (item.ActionId != battle.Id || item.Kind != "BoardAttacked") continue;
            int arrow = item.Detail.IndexOf("->", StringComparison.Ordinal);
            if (arrow < 0) continue;
            string actorId = item.Detail[..arrow];
            if (!shown.Add(actorId)) continue;
            var fighter = battle.Fighters.SingleOrDefault(f => f.ActorId == actorId);
            if (fighter is null) continue;

            var cell = cells[(fighter.Side, fighter.Cell.Row, fighter.Cell.Depth)];
            var overlay = new Panel { Name = "AttackHighlight", MouseFilter = MouseFilterEnum.Ignore };
            overlay.AddThemeStyleboxOverride("panel", attackHighlight);
            cell.AddChild(overlay);
            overlay.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            var effect = CreateTween();
            attackEffects.Add(overlay, effect);
            effect.TweenProperty(overlay, "modulate:a", 0f, 0.32);
            if (wolfIcon is not null && world.Characters.Any(actor => actor.Id == actorId && actor.MonsterKind == MonsterKind.Wolf))
            {
                float size = cell.GetThemeConstant("icon_max_width");
                var trail = new TextureRect
                {
                    Name = "WolfAttackTrail",
                    Texture = WolfFrame(WolfPose.Lunge),
                    FlipH = fighter.Side == BattleSide.Left,
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                    MouseFilter = MouseFilterEnum.Ignore,
                    Size = new Vector2(size, size),
                    Position = new Vector2(size / 2, (cell.Size.Y - size) / 2),
                    Modulate = new Color(1f, 0.83f, 0.56f, 0.74f)
                };
                overlay.ClipContents = true;
                overlay.AddChild(trail);
                float direction = fighter.Side == BattleSide.Left ? 1 : -1;
                effect.Parallel().TweenProperty(trail, "position:x", trail.Position.X + direction * size / 2, 0.24);
            }
            effect.Finished += () =>
            {
                attackEffects.Remove(overlay);
                overlay.QueueFree();
            };
        }
    }

    public void Refresh(WorldState w)
    {
        if (status is null) return;
        bool playable=w.Characters.Single(c=>c.Id==w.ControlledCharacterId).DemoRole is not null;
        var player = w.BoardBattle?.Fighters.SingleOrDefault(f => f.ActorId == w.ControlledCharacterId);
        bool activePlayer = w.BoardBattle?.Phase == BoardBattlePhase.Active && player is not null;
        manualBattle.Visible = playable && activePlayer;
        if (!manualBattle.Visible || displayedBattleId != w.BoardBattle?.Id)
            manualBattle.SetPressedNoSignal(false);
        bool canSetManualOrder = activePlayer && manualBattle.ButtonPressed;
        guidance.Text = ObservationOnly ? "播放時角色依戰鬥策略行動。暫停可查看戰況。" :
            playable ? "觀看下一回合，或切換手動下令。" : "選擇攻擊目標，可先選移動。提交後推進 Tick 結算。";
        manualOrders.Visible = !ObservationOnly && (!playable || canSetManualOrder);
        nextRound.Visible = !ObservationOnly && playable;
        nextRound.Disabled = w.BoardBattle?.Phase != BoardBattlePhase.Active || player is null;
        retreat.Visible = player is not null && w.BoardBattle is { Phase: BoardBattlePhase.Active, Fighters.Count: 2 } &&
            w.CombatRules?.DemoChannels?.Retreat is not null;
        int? threshold = w.CombatRules?.DemoChannels?.Retreat?.AutomaticHealthThreshold;
        autoRetreat.Visible = retreat.Visible && threshold.HasValue;
        if (autoRetreat.Visible)
        {
            var pending = w.Pending.LastOrDefault(item => item.Intent.Kind == ActionKind.SetBoardAutoRetreat &&
                item.Intent.ActorId == w.ControlledCharacterId)?.Intent;
            autoRetreat.SetPressedNoSignal(pending is null ? w.BoardBattle!.PlayerAutoRetreat : pending.Quantity == 1);
            autoRetreat.TooltipText = $"生命降至 {threshold} 點時，自動嘗試撤退。手動回合指令優先。";
        }
        var available = w.BoardBattle is { Phase: BoardBattlePhase.Active } current && player is not null
            ? BoardTechniques.Available(w, current, w.Characters.Single(actor => actor.Id == player.ActorId)).ToArray() : [];
        if (!available.SequenceEqual(techniques))
        {
            string? selected = techniques.ElementAtOrDefault(techniqueChoices.Selected)?.Id;
            techniques = available;
            techniqueChoices.Clear();
            foreach (var technique in techniques) techniqueChoices.AddItem($"{technique.Name}（體力 {technique.StaminaCost}）");
            if (techniques.Length > 0) techniqueChoices.Select(Math.Max(0, Array.FindIndex(techniques, choice => choice.Id == selected)));
        }
        techniqueChoices.Visible = useTechnique.Visible = techniques.Length > 0;
        if (useTechnique.Visible)
        {
            var order = TechniqueIntent(w);
            string? techniqueError = order is null ? "需要進入近戰範圍。" : ActionValidator.Validate(w, order);
            useTechnique.Disabled = techniqueError is not null;
            useTechnique.TooltipText = techniqueError ?? $"以 {techniques[techniqueChoices.Selected].Name} 攻擊目前可達敵人。";
        }
        if (retreat.Visible)
        {
            string? reason = ActionValidator.Validate(w, RetreatIntent(w, w.BoardBattle!));
            retreat.Disabled = reason is not null;
            retreat.TooltipText = reason ?? "本回合嘗試脫離戰場，成功率受雙方迅捷、距離及林地掩護影響。";
        }
        var controlled = w.Characters.Single(actor => actor.Id == w.ControlledCharacterId);
        combatMedicine.Visible = activePlayer && w.LifeSystem is not null && Inventory.Balance(w, controlled.Id, "bleeding-powder") > 0;
        if (combatMedicine.Visible)
        {
            string? medicineError = ActionValidator.Validate(w, CombatMedicineIntent(w));
            int bonus = DemoCombatMedicine.BleedingPowderBonus(w, controlled);
            combatMedicine.Disabled = medicineError is not null;
            combatMedicine.TooltipText = medicineError ?? (bonus > 0
                ? $"使用一份止血散並取代本輪攻擊，凝神額外提高總回復 {bonus} 點。"
                : "使用一份止血散並取代本輪攻擊。");
        }
        int? reinforcementCost = player is null || w.BoardBattle?.Phase != BoardBattlePhase.Active
            ? null : DemoBoardChannels.ReinforcementCost(w, controlled);
        reinforce.Visible = reinforcementCost.HasValue;
        if (reinforce.Visible)
        {
            var rules = w.CombatRules!.DemoChannels!.Reinforcement!;
            string? reinforcementError = ActionValidator.Validate(w, ReinforcementIntent(w, w.BoardBattle!));
            reinforce.Text = $"護體（真炁 {reinforcementCost}）";
            reinforce.Disabled = reinforcementError is not null;
            reinforce.TooltipText = reinforcementError ?? $"提升自身及 {rules.NeighborDistance} 格內友方的物理防禦 {rules.PhysicalDefenseBonus} 點，持續 {rules.DurationRounds} 回合。";
        }
        int? earthCost = player is null || w.BoardBattle?.Phase != BoardBattlePhase.Active ? null : DemoEarthStep.Cost(w, controlled);
        earthStep.Visible = earthCost.HasValue;
        earthStep.Disabled = !earthCost.HasValue || controlled.MortalCultivation?.DemoLife?.TrueQi < earthCost;
        if (earthStep.Disabled || displayedBattleId != w.BoardBattle?.Id || displayedRound != w.BoardBattle?.Round)
            choosingEarthStep = false;
        earthStep.Text = choosingEarthStep ? "取消土遁" : $"土遁（真炁 {earthCost}）";
        foreach (var pair in cells)
            pair.Value.Disabled = choosingEarthStep ? pair.Key.Item1 != player?.Side : playable && !canSetManualOrder;
        if (w.BoardBattle is not { } b || playable && player is null)
        {
            cameraControls.Hide();
            battlefield.Hide();
            followedCell = null;
            centerFrames = 0;
            dragging = false;
            status.Text = playable ? "目前沒有戰鬥。" : "請建立「階段7 雙陣地測試」";
            selection.Text=log.Text="";
            if (displayedRound >= 0)
            {
                ClearRoundEffects();
                displayedHealth.Clear();
                wolfViews.Clear();
                wandererViews.Clear();
                foreach (var (key,button) in cells) { button.Text=$"{key.Item2},{key.Item3}"; button.Modulate=Colors.White; button.Icon=null; }
                enemyIds=[]; attackTargets.Clear(); move=null; target=null; displayedRound=-1; displayedBattleId=null;
            }
            autoCombat.Disabled = submit.Disabled = attack.Disabled = attackTargets.Disabled = true;
            attackChannel.Hide();
            attackElement.Hide();
            autoCombat.SetPressedNoSignal(false);
            return;
        }
        var pendingAuto = w.Pending.LastOrDefault(p => p.Intent.Kind == ActionKind.SetBoardAutoCombat && p.Intent.ActorId == w.ControlledCharacterId)?.Intent;
        autoCombat.SetPressedNoSignal(pendingAuto is null ? b.PlayerAutoCombat : pendingAuto.Quantity == 1);
        autoCombat.Text = pendingAuto is null ? "玩家自動戰鬥" : "玩家自動戰鬥（設定已排隊）";
        autoCombat.TooltipText=playable ? "啟用後由角色選擇移動及可負擔的攻擊，並保留施放資源。關閉時角色原地等待。" :
            "啟用後每輪自動移動與普攻，手動提交的當輪指令優先；仍需推進Tick。";
        autoCombat.Disabled = b.Phase != BoardBattlePhase.Active || w.Characters.Single(c => c.Id == w.ControlledCharacterId).Health == 0;
        bool newBattle = displayedBattleId != b.Id;
        cameraControls.Show();
        battlefield.Show();
        var nextFollowedCell = player is null ? null : cells[(player.Side, player.Cell.Row, player.Cell.Depth)];
        followCamera.Disabled = nextFollowedCell is null;
        if (newBattle)
        {
            attackChannel.Select(0);
            attackElement.Select(0);
            battlefield.ScrollHorizontal = 0;
            battlefield.ScrollVertical = 0;
            followCamera.SetPressedNoSignal(nextFollowedCell is not null);
        }
        if (newBattle || followedCell != nextFollowedCell)
        {
            followedCell = nextFollowedCell;
            QueueCameraCenter();
        }
        bool showHits = advancingRound && !newBattle && displayedRound + 1 == b.Round && IsVisibleInTree();
        if (newBattle || displayedRound > b.Round)
        {
            displayedHealth.Clear();
            wolfViews.Clear();
            wandererViews.Clear();
        }
        if (newBattle || displayedRound != b.Round)
        {
            ClearRoundEffects();
            move = null;
            target = null;
        }
        displayedBattleId = b.Id;
        displayedRound = b.Round;
        if (showHits) ShowAttackEffects(w, b);
        var enemies = b.Fighters.Where(f => player is not null && f.Side != player.Side &&
            !BoardBattleGeometry.Concealed(b, f.ActorId, b.Round + 1) &&
            w.Characters.Single(c => c.Id == f.ActorId).Health > 0).ToArray();
        var ids = enemies.Select(f => f.ActorId).ToArray();
        if (!ids.SequenceEqual(enemyIds) || attackTargets.ItemCount == 0)
        {
            enemyIds = ids; attackTargets.Clear(); attackTargets.AddItem("選擇攻擊目標");
            foreach (var enemy in enemies)
            {
                var character = w.Characters.Single(c => c.Id == enemy.ActorId);
                attackTargets.AddItem(character.Name);
            }
        }
        for (int n = 0; n < enemyIds.Length; n++)
        {
            var character = w.Characters.Single(c => c.Id == enemyIds[n]);
            string weakness = DemoBoardWeaknesses.Known(w, b, controlled.Id, character) is { } known
                ? $"｜已識別弱點：{ChannelName(known)}" : "";
            attackTargets.SetItemText(n + 1, $"{character.Name}（HP {character.Health}）{weakness}");
        }
        attackTargets.Select(target is not null && Array.IndexOf(enemyIds, target) >= 0 ? Array.IndexOf(enemyIds, target) + 1 : 0);
        attackTargets.Disabled = b.Phase != BoardBattlePhase.Active || player is null || w.Characters.Single(c => c.Id == w.ControlledCharacterId).Health == 0;
        attackChannel.Visible = player is not null && w.CombatRules?.DemoChannels is not null &&
            w.Characters.Single(character => character.Id == w.ControlledCharacterId).MortalCultivation?.Stage is
                CultivationStage.Cultivator or CultivationStage.Divinity or CultivationStage.Immortal;
        attackChannel.Disabled = attackTargets.Disabled;
        int? elementCost = player is null ? null : DemoBoardElements.ImbuementCost(w, controlled);
        attackElement.Visible = elementCost.HasValue && attackChannel.Visible && b.Phase == BoardBattlePhase.Active;
        attackElement.Disabled = attackTargets.Disabled;
        attackElement.TooltipText = elementCost is int extra ? $"附加單一五行屬性，另消耗 {extra} 點真炁。" : "";
        int? waterCost = player is null || b.Phase != BoardBattlePhase.Active ? null : DemoWaterGuidance.Cost(w, controlled);
        guideWater.Visible = waterCost.HasValue;
        var waterIntent = guideWater.Visible ? WaterIntent(w) : null;
        string? waterError = waterIntent is null ? null : ActionValidator.Validate(w, waterIntent);
        guideWater.Disabled = waterIntent is null || waterError is not null;
        guideWater.TooltipText = waterError ?? (waterCost is int waterQi
            ? $"借用本地川湖水流，消耗 {waterQi} 點真炁。命中並使敵人受傷時推往後排空格。" : "");
        combatantRefresh++;
        foreach (var pair in cells)
        {
            var f = b.Fighters.SingleOrDefault(f => f.Side == pair.Key.Item1 && f.Cell == new BattleCell(pair.Key.Item2, pair.Key.Item3) &&
                (f.Side == player?.Side || b.Phase != BoardBattlePhase.Active || !BoardBattleGeometry.Concealed(b, f.ActorId, b.Round)));
            var actor = f is null ? null : w.Characters.Single(c => c.Id == f.ActorId);
            pair.Value.Text = actor is null ? $"{pair.Key.Item2},{pair.Key.Item3}" : $"{actor.Name}\nHP {actor.Health}";
            if (actor?.MonsterKind == MonsterKind.Wolf) RefreshWolf(pair.Value, actor, showHits);
            else RefreshWanderer(pair.Value, actor, w, b, showHits);
            pair.Value.Modulate = actor?.Health == 0 ? Colors.Gray : f?.ActorId == w.ControlledCharacterId ? Colors.LightSkyBlue : f?.ActorId == target ? Colors.LightCoral : Colors.White;
            if (actor is null) continue;
            if (showHits && displayedHealth.TryGetValue(actor.Id, out int before) && actor.Health < before)
                ShowHit(pair.Value, actor.Health == 0);
            displayedHealth[actor.Id] = actor.Health;
        }
        displayedEventBoundary = w.NextSequence;
        foreach (var actorId in wolfViews.Where(pair => pair.Value.Refresh != combatantRefresh).Select(pair => pair.Key).ToArray())
            wolfViews.Remove(actorId);
        foreach (var actorId in wandererViews.Where(pair => pair.Value.Refresh != combatantRefresh).Select(pair => pair.Key).ToArray())
            wandererViews.Remove(actorId);
        string? error = ActionValidator.Validate(w, Intent(w)); submit.Disabled = error is not null;
        attack.Disabled = target is null || error is not null;
        attack.Text = (move is null ? "" : "移動後") + ChannelName(SelectedChannel) +
            (SelectedElement is { } imbued ? $"（{ElementName(imbued)}）" : "");
        string attackHint = "提交玩家本輪的攻擊，出手時重驗射程與消耗。";
        if (target is not null && player is not null && SelectedChannel != BoardAttackChannel.Physical)
        {
            var caster = w.Characters.Single(character => character.Id == player.ActorId);
            int cost = DemoBoardChannels.CastingCost(w, caster, SelectedChannel);
            string resource = SelectedChannel == BoardAttackChannel.Spirit ? "靈魂能量" : "真炁";
            attackHint = $"消耗 {cost} 點{resource}。{attackHint}";
        }
        attack.TooltipText = target is null ? "先從選單選擇敵人，或點棋盤上的敵人。" : error ?? attackHint;
        selection.Text = choosingEarthStep
            ? $"選擇己方 {w.CombatRules!.DemoChannels!.EarthStep!.Distance} 格內的空位。"
            : $"移動 {move?.ToString() ?? "原地"}｜目標 {target ?? "等待"}｜{error ?? "可提交，出手時重驗射程"}";
        if (playable && player is not null && !choosingEarthStep && move is null && target is null)
        {
            var allies=b.Fighters.Where(f=>f.Side==player.Side && w.Characters.Single(c=>c.Id==f.ActorId).Health>0).ToArray();
            var threatening=enemies.Where(f=>BoardBattleGeometry.CanTarget(f,player,allies))
                .Select(f=>w.Characters.Single(c=>c.Id==f.ActorId).Name);
            selection.Text="目前可攻擊你的敵人："+string.Join("、",threatening.DefaultIfEmpty("無"));
        }
        var battleEvents = w.Events.Where(e => e.ActionId == b.Id);
        if (!playable)
        {
            status.Text = $"Round {b.Round}｜{b.Phase}｜勝方 {b.Winner?.ToString() ?? "未定／平局"}｜上輪先攻 {string.Join(" → ", b.LastInitiative)}";
            log.Text = string.Join("\n", battleEvents.TakeLast(8).Select(e => $"[{e.Tick}] {e.Kind}: {e.Detail}"));
            return;
        }

        var names = w.Characters.Where(actor => b.Fighters.Any(fighter => fighter.ActorId == actor.Id))
            .ToDictionary(actor => actor.Id, actor => actor.Name, StringComparer.Ordinal);
        var initiative = b.LastInitiative.Where(names.ContainsKey).Select(id => names[id]);
        string phase = b.Phase == BoardBattlePhase.Active ? "交戰中" : "戰鬥已結束";
        string result = b.RetreatedActorId is { } retreated && names.TryGetValue(retreated, out string? participant)
            ? $"{participant} 已撤退"
            : b.Winner switch { BattleSide.Left => "左方勝利", BattleSide.Right => "右方勝利", _ => "平局" };
        status.Text = $"第 {b.Round} 回合｜{phase}";
        if (b.Phase == BoardBattlePhase.Finished) status.Text += $"｜{result}";
        if (b.LastInitiative.Count > 0) status.Text += $"｜先攻順序 {string.Join(" → ", initiative)}";
        log.Text = string.Join("\n", battleEvents.Reverse().Select(e => PlayerBattleLog(e, names, result, w.Methods?.Catalog, controlled.Id))
            .OfType<string>().Take(8).Reverse());
    }

    private static string? PlayerBattleLog(WorldEvent e, Dictionary<string, string> names, string result,
        CultivationMethodCatalog? catalog, string controlledId)
    {
        if (e.Kind == "BoardBattleEnded") return result;
        if (e.Kind == "BoardTechniqueUsed" && e.Detail.Split('|') is [var practitioner, var techniqueId, var stamina] &&
            names.TryGetValue(practitioner, out var user) &&
            catalog?.Methods.SelectMany(method => method.Skills).SingleOrDefault(skill => skill.Id == techniqueId) is { } technique)
            return $"{user} 施展{technique.Name}，消耗 {stamina} 點體力";
        if (e.Kind == "BoardEarthStepUsed" && e.Detail.Split('|') is [var walker, var qi] && names.TryGetValue(walker, out var traveler))
            return $"{traveler} 土遁移位，消耗 {qi} 點真炁";
        if (e.Kind == "BoardReinforced" && e.Detail.Split('|') is [var protector, var cost] && names.TryGetValue(protector, out var protectedBy))
            return $"{protectedBy} 施展護體，消耗 {cost} 點真炁";
        if (e.Kind == "BoardWaterPushed" && e.Detail.Split('|') is [var guide, var pushed] &&
            names.TryGetValue(guide, out var waterCaster) && names.TryGetValue(pushed, out var pushedTarget))
            return $"{waterCaster} 御水將 {pushedTarget} 推往後排";
        if (e.Kind == "BoardElementImbued" && e.Detail.Split('|') is [var imbuing, var element, var spent] &&
            names.TryGetValue(imbuing, out var imbuer) && Enum.TryParse<DemoCombatElement>(element, out var imbued))
            return $"{imbuer} 附加{ElementName(imbued)}屬性，消耗 {spent} 點真炁";
        if (e.Kind == "BoardElementCounter" && e.Detail.Split('|') is [_, _, var sourceElement, var targetElement, var bonus] &&
            Enum.TryParse<DemoCombatElement>(sourceElement, out var attackingElement) && Enum.TryParse<DemoCombatElement>(targetElement, out var resisted))
            return $"{ElementName(attackingElement)}剋{ElementName(resisted)}，增加 {bonus} 點傷害";
        if (e.Kind == "BoardWeaknessRecognized" && e.Detail.Split('|') is [var observer, var observed, var weakChannel] &&
            observer == controlledId && names.TryGetValue(observed, out var weaknessTarget) &&
            Enum.TryParse<BoardAttackChannel>(weakChannel, out var recognized))
            return $"已識別 {weaknessTarget} 的弱點：{ChannelName(recognized)}";
        if (e.Kind == "BoardWeaknessExploited" && e.Detail.Split('|') is [var striking, var vulnerable, _, var added] &&
            striking == controlledId && names.TryGetValue(vulnerable, out var hitTarget))
            return $"命中 {hitTarget} 的已知弱點，增加 {added} 點傷害";
        if (e.Kind == "BoardTargetConcealed") return "目標遁入地下，攻擊落空";
        if (e.Kind == "BoardChannelAttack" && e.Detail.Split('|') is [_, var channel, var source, var recipient, _, var absorbed] &&
            Enum.TryParse<BoardAttackChannel>(channel, out var type) && names.TryGetValue(source, out string? caster) &&
            names.TryGetValue(recipient, out string? guarded) && int.TryParse(absorbed, out int blocked))
        {
            string shield = type == BoardAttackChannel.Spirit ? "神障" : "炁障";
            return blocked > 0 ? $"{caster} 施展{ChannelName(type)}，{guarded}的{shield}吸收 {blocked} 點" :
                $"{caster} 對 {guarded} 施展{ChannelName(type)}";
        }
        if (e.Kind == "BoardMoveRejected" && names.TryGetValue(e.Detail, out string? mover)) return $"{mover} 無法移動";
        if (names.TryGetValue(e.Detail, out string? affected))
        {
            if (e.Kind == "BoardControlApplied") return $"{affected} 受魂擾，下一回合無法行動";
            if (e.Kind == "BoardControlResisted") return $"{affected} 抵抗魂擾";
            if (e.Kind == "BoardControlSkipped") return $"{affected} 因魂擾失去本回合行動";
            if (e.Kind == "BoardRetreatFailed") return $"{affected} 撤退失敗";
            if (e.Kind == "BoardExhausted") return $"{affected} 體力耗盡，無法行動";
            if (e.Kind == "BoardEarthStepRejected") return $"{affected} 未能土遁";
            if (e.Kind == "BoardReinforcementRejected") return $"{affected} 未能施展護體";
        }
        if (e.Kind is not ("BoardMoved" or "BoardAttacked" or "BoardAttackRejected" or "BoardAttackMissed" or "BoardCriticalHit")) return null;
        int suffix = e.Detail.LastIndexOf(':');
        if (suffix < 0) return null;
        string actors = e.Detail[..suffix];
        if (e.Kind == "BoardMoved") return names.TryGetValue(actors, out mover) ? $"{mover} 移動了位置" : null;
        int arrow = actors.IndexOf("->", StringComparison.Ordinal);
        if (arrow < 0 || !names.TryGetValue(actors[..arrow], out string? attacker) ||
            !names.TryGetValue(actors[(arrow + 2)..], out string? targetName)) return null;
        if (e.Kind == "BoardAttackRejected") return $"{attacker} 未能攻擊 {targetName}";
        if (e.Kind == "BoardAttackMissed") return $"{attacker} 攻擊 {targetName}，未命中";
        if (e.Kind == "BoardCriticalHit") return $"{attacker} 攻擊 {targetName}，會心一擊";
        return int.TryParse(e.Detail.AsSpan(suffix + 1), out int damage) ? $"{attacker} 攻擊 {targetName}，造成 {damage} 點傷害" : null;
    }
}





