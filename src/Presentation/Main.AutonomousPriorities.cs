using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private Window? autonomousPrioritiesWindow;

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
        OpenAutonomousPriorities();
        var window = autonomousPrioritiesWindow!;
        var levels = window.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>().ToArray();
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
        if (WorldCodec.Digest(engine.Snapshot()) != beforePreset)
            throw new InvalidOperationException("Selecting a role preset applied it before saving.");
        presetButtons.Single(button => button.Text == "儲存策略").EmitSignal(BaseButton.SignalName.Pressed);
        var saved = engine.Snapshot().Characters.Single(item => item.Id == actor.Id).AutonomousPriorities;
        if (saved?.OrderBy(item => item.Order).SequenceEqual(AutonomousPriority.Preset(focus)) != true)
            throw new InvalidOperationException("The visible role preset did not survive saving.");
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
        var scroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        form.AddChild(scroll);
        var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        scroll.AddChild(list);
        var entries = new List<(Control Row, AutonomousActionCategory Category, OptionButton Level, CheckButton Enabled)>();
        foreach (var priority in priorities.OrderByDescending(item => item.Level).ThenBy(item => item.Order))
        {
            var row = new HBoxContainer();
            list.AddChild(row);
            var level = new OptionButton { TooltipText = "自主優先級" };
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
                currentEngine.SetPlayerAutonomousPriorities(actor.Id, settings);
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
}
