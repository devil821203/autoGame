using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private Window? autonomousPrioritiesWindow;

    private void VerifyAutonomousPrioritiesControls()
    {
        OpenAutonomousPriorities();
        var window = autonomousPrioritiesWindow!;
        var levels = window.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>().ToArray();
        var switches = window.FindChildren("*", "CheckButton", true, false).OfType<CheckButton>().ToArray();
        var buttons = window.FindChildren("*", "Button", true, false).OfType<Button>().ToArray();
        if (levels.Length != 14 || switches.Length != 14)
            throw new InvalidOperationException("Autonomous strategy controls are incomplete.");
        levels[0].Select(4);
        switches[0].ButtonPressed = false;
        buttons.First(button => button.Text == "下移").EmitSignal(BaseButton.SignalName.Pressed);
        buttons.Single(button => button.Text == "儲存策略").EmitSignal(BaseButton.SignalName.Pressed);
        var world = WorldCodec.Deserialize(WorldCodec.Serialize(engine.Snapshot()));
        var settings = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId).AutonomousPriorities;
        if (settings?.Single(priority => priority.Category == AutonomousActionCategory.Survival) is not
            { Level: 4, Order: 1, Enabled: false })
            throw new InvalidOperationException("Autonomous priority edits did not survive the normal UI and save data.");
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
        var priorities = actor.AutonomousPriorities ?? Enum.GetValues<AutonomousActionCategory>()
            .Select((category, index) => new AutonomousPriority(category, 2, index)).ToArray();
        var window = new Window { Title = $"{actor.Name}的自主策略", Transient = true, Exclusive = true };
        autonomousPrioritiesWindow = window;
        AddChild(window);
        window.CloseRequested += Close;
        var form = new VBoxContainer();
        window.AddChild(form);
        form.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        form.AddChild(new Label { Text = "4 級最高，0 級仍可執行。同級依畫面由上到下排序。" });
        var scroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        form.AddChild(scroll);
        var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        scroll.AddChild(list);
        var entries = new List<(Control Row, AutonomousActionCategory Category, OptionButton Level, CheckButton Enabled)>();
        foreach (var priority in priorities.OrderByDescending(item => item.Level).ThenBy(item => item.Order))
        {
            var row = new HBoxContainer();
            list.AddChild(row);
            row.AddChild(new Label { Text = AutonomousCategoryName(priority.Category), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
            var level = new OptionButton { TooltipText = "自主優先級" };
            for (int number = 0; number <= 4; number++) level.AddItem($"{number} 級");
            level.Select(priority.Level);
            row.AddChild(level);
            var enabled = new CheckButton { Text = "啟用", ButtonPressed = priority.Enabled };
            row.AddChild(enabled);
            AddButton(row, "上移", () => Move(row, -1));
            AddButton(row, "下移", () => Move(row, 1));
            entries.Add((row, priority.Category, level, enabled));
        }

        var feedback = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        form.AddChild(feedback);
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

        void Move(Control row, int offset) =>
            list.MoveChild(row, Math.Clamp(row.GetIndex() + offset, 0, list.GetChildCount() - 1));

        void Close()
        {
            autonomousPrioritiesWindow = null;
            window.QueueFree();
        }
    }
}
