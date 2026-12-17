using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private Window? autonomousPrioritiesWindow;

    private static string PlayerAutonomousStatus(WorldState world)
    {
        if (world.Time is not { EventDecisions: { } decisions, DiscreteEvents: { } events }) return "";
        string actorId = world.ControlledCharacterId;
        var plan = world.Plans.FirstOrDefault(item => item.ActorId == actorId && item.ExpiresTick > world.Clock.Tick);
        string status = plan is null ? "" : $"\n目前計畫：{plan.Goal}";
        if (decisions.Traces.TryGetValue(actorId, out var trace))
        {
            string? reason = trace.SelectedAction is not null ? trace.Detail : trace.Detail switch
            {
                "No action selected; scheduled retry" => "目前沒有符合條件的自主行動",
                "Actor unavailable; scheduled retry" => "主角目前無法接受新行動",
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(reason)) status += $"\n最近評估：{reason}";
        }
        if (!world.PlayerAutoSchedule) return status + "\n一般自主已暫停";
        if (decisions.Ready.ContainsKey(actorId)) return status + "\n下次評估：已排入佇列";
        long? retry = events.Pending.Where(item => item.Kind == SimulationEventKind.DecisionRetry &&
            item.ActorId == actorId && item.DueAt >= events.WorldTime &&
            events.Versions.GetValueOrDefault(item.CorrelationId, -1) == item.Version)
            .Min(item => (long?)item.DueAt);
        return status + (retry is { } due
            ? $"\n下次評估：{due - events.WorldTime} 遊戲秒後，狀態變化可提前"
            : "\n下次評估：行動完成或狀態變化時");
    }

    private partial class PriorityDragHandle : Label
    {
        internal Control Row { get; set; } = null!;
        internal OptionButton Level { get; set; } = null!;

        public override Variant _GetDragData(Vector2 atPosition)
        {
            SetDragPreview(new Label { Text = Text });
            return Variant.From(this);
        }

        public override bool _CanDropData(Vector2 atPosition, Variant data) =>
            data.VariantType == Variant.Type.Object && data.AsGodotObject() is PriorityDragHandle source &&
            source != this && source.Row.GetParent() == Row.GetParent() && source.Level.Selected == Level.Selected;

        public override void _DropData(Vector2 atPosition, Variant data)
        {
            if (!_CanDropData(atPosition, data)) return;
            var source = (PriorityDragHandle)data.AsGodotObject();
            Row.GetParent().MoveChild(source.Row, Row.GetIndex());
        }
    }

    private void VerifyAutonomousPrioritiesControls()
    {
        var statusWorld = engine.Snapshot();
        statusWorld.PlayerAutoSchedule = true;
        var decisions = statusWorld.Time!.EventDecisions!;
        var events = statusWorld.Time.DiscreteEvents!;
        string controlled = statusWorld.ControlledCharacterId;
        decisions.Ready.Remove(controlled);
        var scheduler = new EventScheduler(events);
        foreach (string key in events.Pending.Where(item => item.Kind == SimulationEventKind.DecisionRetry &&
            item.ActorId == controlled).Select(item => item.CorrelationId).Distinct(StringComparer.Ordinal))
            scheduler.Cancel(key);
        const string invalidated = "smoke-obsolete-self-decision";
        scheduler.Schedule(events.WorldTime + 1, SimulationEventKind.DecisionRetry, invalidated, controlled);
        scheduler.Cancel(invalidated);
        scheduler.Schedule(events.WorldTime + 2, SimulationEventKind.DecisionRetry, "smoke-private-npc-decision",
            statusWorld.Characters.First(actor => actor.Id != controlled).Id);
        scheduler.Schedule(events.WorldTime + 3, SimulationEventKind.DecisionRetry, "smoke-valid-self-decision", controlled);
        if (!PlayerAutonomousStatus(statusWorld).Contains("下次評估：3 遊戲秒後", StringComparison.Ordinal))
            throw new InvalidOperationException("Player status showed an invalidated or other actor's decision time.");
        Render();
        if (!actorDetails.Text.Contains("下次評估：", StringComparison.Ordinal) &&
            !actorDetails.Text.Contains("一般自主已暫停", StringComparison.Ordinal))
            throw new InvalidOperationException("Player autonomy status is absent from the visible character summary.");
        OpenAutonomousPriorities();
        var window = autonomousPrioritiesWindow!;
        var levels = window.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>()
            .Where(control => control.Name.ToString().StartsWith("AutonomyLevel", StringComparison.Ordinal)).ToArray();
        var switches = window.FindChildren("*", "CheckButton", true, false).OfType<CheckButton>().ToArray();
        var buttons = window.FindChildren("*", "Button", true, false).OfType<Button>().ToArray();
        var handles = window.FindChildren("*", "Label", true, false).OfType<PriorityDragHandle>().ToArray();
        if (levels.Length != 14 || switches.Length != 14 || handles.Length != 14)
            throw new InvalidOperationException("Autonomous strategy controls are incomplete.");
        var drag = Variant.From(handles[0]);
        if (!handles[1]._CanDropData(Vector2.Zero, drag))
            throw new InvalidOperationException("Same-level strategy drag was rejected.");
        handles[1]._DropData(Vector2.Zero, drag);
        levels[0].Select(4);
        switches[0].ButtonPressed = false;
        if (handles[1]._CanDropData(Vector2.Zero, drag))
            throw new InvalidOperationException("Different-level strategy drag was accepted.");
        buttons.Single(button => button.Text == "儲存策略").EmitSignal(BaseButton.SignalName.Pressed);
        var world = WorldCodec.Deserialize(WorldCodec.Serialize(engine.Snapshot()));
        var settings = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId).AutonomousPriorities;
        if (settings?.Single(priority => priority.Category == AutonomousActionCategory.Survival) is not
            { Level: 4, Order: 1, Enabled: false })
            throw new InvalidOperationException("Autonomous priority edits did not survive the normal UI and save data.");
        var actor = world.Characters.Single(item => item.Id == world.ControlledCharacterId);
        if (actor.DemoRole is not { PriorityFocus: { Length: > 0 } focus } role)
            throw new InvalidOperationException("The Demo role has no strategy preset.");
        OpenAutonomousPriorities();
        var presetButtons = autonomousPrioritiesWindow!.FindChildren("*", "Button", true, false).OfType<Button>().ToArray();
        string beforePreset = WorldCodec.Digest(engine.Snapshot());
        presetButtons.Single(button => button.Text == role.Name + "範本").EmitSignal(BaseButton.SignalName.Pressed);
        var inventoryGoal = (OptionButton)autonomousPrioritiesWindow.FindChild("InventoryGoalShort", true, false);
        inventoryGoal.Select(Enumerable.Range(1, inventoryGoal.ItemCount - 1)
            .Single(index => inventoryGoal.GetItemMetadata(index).AsString() == "herb"));
        if (WorldCodec.Digest(engine.Snapshot()) != beforePreset)
            throw new InvalidOperationException("Selecting a role preset applied it before saving.");
        presetButtons.Single(button => button.Text == "儲存策略").EmitSignal(BaseButton.SignalName.Pressed);
        var saved = engine.Snapshot().Characters.Single(item => item.Id == actor.Id);
        if (saved.AutonomousPriorities?.OrderBy(item => item.Order).SequenceEqual(AutonomousPriority.Preset(focus)) != true ||
            saved.InventoryGoals?.SingleOrDefault() is not { Horizon: InventoryGoalHorizon.Short, ResourceId: "herb", Quantity: 1 })
            throw new InvalidOperationException("The visible role preset or inventory goal did not survive saving.");
        GD.Print("PLAYER_AUTONOMY_PRIORITIES_PASS");
    }

    private void OpenAutonomousPriorities()
    {
        if (autonomousPrioritiesWindow is { } existing && IsInstanceValid(existing))
        {
            existing.GrabFocus();
            return;
        }

        var currentEngine = engine;
        var world = currentEngine.Snapshot();
        var actor = world.Characters.Single(item => item.Id == world.ControlledCharacterId);
        var priorities = actor.AutonomousPriorities ?? AutonomousPriority.Preset();
        var window = new Window { Title = $"{actor.Name}的自主策略", Transient = true, Exclusive = true };
        autonomousPrioritiesWindow = window;
        AddChild(window);
        window.CloseRequested += Close;
        var form = new VBoxContainer();
        window.AddChild(form);
        form.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        form.AddChild(new Label { Text = "4 級最高，0 級仍可執行。同級依畫面由上到下排序。" });
        var presets = new HBoxContainer();
        form.AddChild(presets);
        var goalOptions = AddInventoryGoals(form, world, actor);
        OptionButton? food = null;
        if (world.Time?.DemoEssence is not null)
        {
            var meals = new HBoxContainer();
            form.AddChild(meals);
            meals.AddChild(new Label { Text = "食物偏好" });
            food = new OptionButton();
            meals.AddChild(food);
            food.AddItem("節省資源");
            food.AddItem("較高精元");
            food.AddItem("修練料理");
            food.Select((int)actor.FoodPreference);
        }
        var scroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        form.AddChild(scroll);
        var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        scroll.AddChild(list);
        var entries = new List<(Control Row, AutonomousActionCategory Category, OptionButton Level, CheckButton Enabled)>();
        foreach (var priority in priorities.OrderByDescending(item => item.Level).ThenBy(item => item.Order))
        {
            var row = new HBoxContainer();
            list.AddChild(row);
            var level = new OptionButton { Name = "AutonomyLevel" + priority.Category, TooltipText = "自主優先級" };
            for (int number = 0; number <= 4; number++) level.AddItem($"{number} 級");
            level.Select(priority.Level);
            row.AddChild(new PriorityDragHandle
            {
                Text = AutonomousCategoryName(priority.Category),
                TooltipText = "拖曳調整同級次序",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                MouseFilter = Control.MouseFilterEnum.Stop,
                Row = row,
                Level = level
            });
            row.AddChild(level);
            var enabled = new CheckButton { Text = "啟用", ButtonPressed = priority.Enabled };
            row.AddChild(enabled);
            AddButton(row, "上移", () => Move(row, -1));
            AddButton(row, "下移", () => Move(row, 1));
            entries.Add((row, priority.Category, level, enabled));
        }

        var feedback = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        form.AddChild(feedback);
        AddButton(presets, "均衡範本", () => ApplyPreset(AutonomousPriority.Preset()));
        if (actor.DemoRole is { PriorityFocus: { Length: > 0 } focus } role)
            AddButton(presets, role.Name + "範本", () => ApplyPreset(AutonomousPriority.Preset(focus)));
        var buttons = new HBoxContainer();
        form.AddChild(buttons);
        AddButton(buttons, "取消", Close);
        AddButton(buttons, "儲存策略", () =>
        {
            try
            {
                if (!ReferenceEquals(engine, currentEngine))
                    throw new InvalidOperationException("世界已切換，請重新開啟策略。");
                var settings = entries.Select(entry => new AutonomousPriority(entry.Category, entry.Level.Selected,
                    entry.Row.GetIndex(), entry.Enabled.ButtonPressed)).ToArray();
                var goals = goalOptions.Where(option => option.Items.Selected > 0)
                    .Select(option => new InventoryGoal(option.Horizon,
                        option.Items.GetItemMetadata(option.Items.Selected).AsString(), (long)option.Quantity.Value)).ToArray();
                currentEngine.SavePlayerStrategy(actor.Id, settings, goals, food is null ? null : (DemoFoodPreference)food.Selected);
                notice.Text = "已儲存主角自主策略。";
                Close();
            }
            catch (Exception error) { feedback.Text = error.Message; }
        });
        window.PopupCentered(new Vector2I(500, 550));

        void ApplyPreset(AutonomousPriority[] preset)
        {
            foreach (var priority in preset)
            {
                var entry = entries.Single(item => item.Category == priority.Category);
                entry.Level.Select(priority.Level);
                entry.Enabled.ButtonPressed = priority.Enabled;
                list.MoveChild(entry.Row, priority.Order);
            }
            feedback.Text = "已載入範本，可調整後儲存。";
        }

        void Move(Control row, int offset)
        {
            int index = row.GetIndex();
            int level = entries.Single(entry => entry.Row == row).Level.Selected;
            var peers = entries.Where(entry => entry.Level.Selected == level).Select(entry => entry.Row.GetIndex());
            int target = offset < 0 ? peers.Where(peer => peer < index).DefaultIfEmpty(index).Max()
                : peers.Where(peer => peer > index).DefaultIfEmpty(index).Min();
            if (target != index) list.MoveChild(row, target);
        }

        void Close()
        {
            autonomousPrioritiesWindow = null;
            window.Hide();
            window.QueueFree();
        }
    }

    private static List<(InventoryGoalHorizon Horizon, OptionButton Items, SpinBox Quantity)> AddInventoryGoals(
        VBoxContainer form, WorldState world, CharacterState actor)
    {
        var fold = new FoldableContainer { Title = "庫存目標", Folded = true };
        form.AddChild(fold);
        var list = new VBoxContainer();
        fold.AddChild(list);
        var known = world.Time?.MarketOrders?.Knowledge.GetValueOrDefault(actor.Id)?.Values
            .Select(fact => fact.ResourceId).ToHashSet(StringComparer.Ordinal) ?? [];
        (ItemDefinition Item, long Held)[] options;
        Inventory.BeginFrame(world);
        try
        {
            options = world.Items.Select(item => (Item: item, Held: Inventory.Balance(world, actor.Id, item.Id)))
                .Where(option => known.Contains(option.Item.Id) || option.Held > 0 ||
                    actor.InventoryGoals?.Any(goal => goal.ResourceId == option.Item.Id) == true).ToArray();
        }
        finally { Inventory.EndFrame(world); }
        var controls = new List<(InventoryGoalHorizon, OptionButton, SpinBox)>();
        foreach (var horizon in Enum.GetValues<InventoryGoalHorizon>())
        {
            var goal = actor.InventoryGoals?.SingleOrDefault(item => item.Horizon == horizon);
            var row = new HBoxContainer();
            list.AddChild(row);
            row.AddChild(new Label { Text = horizon switch
            {
                InventoryGoalHorizon.Short => "短期", InventoryGoalHorizon.Medium => "中期", _ => "長期"
            } });
            var resources = new OptionButton { Name = "InventoryGoal" + horizon, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            row.AddChild(resources);
            resources.AddItem("未設定");
            foreach (var (item, held) in options)
            {
                resources.AddItem($"{item.Name}（持有 {held}）");
                int index = resources.ItemCount - 1;
                resources.SetItemMetadata(index, item.Id);
                if (item.Id == goal?.ResourceId) resources.Select(index);
            }
            var quantity = new SpinBox { MinValue = 1, MaxValue = InventoryGoal.MaximumQuantity, Value = goal?.Quantity ?? 1 };
            row.AddChild(quantity);
            controls.Add((horizon, resources, quantity));
        }
        return controls;
    }
}
