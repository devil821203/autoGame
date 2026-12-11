using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class EventJournalPanel : VBoxContainer
{
    public Func<WorldState> ReadWorld { get; set; } = null!;
    private LineEdit kind = null!, search = null!;
    private RichTextLabel entries = null!;
    private CheckBox mine = null!;
    private Button locate = null!;
    private HexCoord? latestLocation;
    public event Action<HexCoord>? LocationRequested;
    public bool PlayerKnowledgeOnly { get; init; }
    public void OnlyPlayerNotifications(bool value) { mine.ButtonPressed = PlayerKnowledgeOnly || value; Refresh(); }
    public string DisplayText => entries.Text;
    public void Filter(string eventKind, string query) { kind.Text = eventKind; search.Text = query; Refresh(); }
    public override void _Ready()
    {
        mine = new() { Text = PlayerKnowledgeOnly ? "我的通知與抵達紀錄" : "只看玩家實際收到的世界通知" }; AddChild(mine); mine.Toggled += _ => Refresh();
        mine.SetPressedNoSignal(PlayerKnowledgeOnly);
        mine.Disabled = PlayerKnowledgeOnly;
        kind = new() { PlaceholderText = "事件類型，例如 ResourceRegenerated；空白為全部" }; AddChild(kind);
        search = new() { PlaceholderText = "搜尋角色ID、內容或行動ID" }; AddChild(search);
        kind.TextChanged += _ => Refresh(); search.TextChanged += _ => Refresh();
        locate = new Button { Text = "在地圖查看最近地點", Disabled = true };
        locate.Pressed += LocateLatest;
        AddChild(locate);
        entries = new() { CustomMinimumSize = new(0, 330), SizeFlagsVertical = SizeFlags.ExpandFill }; AddChild(entries);
    }
    private void LocateLatest()
    {
        Refresh();
        if (latestLocation is { } cell) LocationRequested?.Invoke(cell);
    }
    public void Refresh()
    {
        if (entries is null) return;
        Refresh(ReadWorld());
    }
    public void Refresh(WorldState world)
    {
        if (entries is null) return;
        var received = world.Notifications.Where(n => n.RecipientId == world.ControlledCharacterId).Select(n => n.EventSequence).ToHashSet();
        string actorPrefix = world.ControlledCharacterId + ":";
        string arrivalPrefix = actorPrefix + "hex:";
        bool OwnArrival(WorldEvent e) => e.Kind == "HexArrived" && e.Detail.StartsWith(arrivalPrefix, StringComparison.Ordinal) &&
            e.Detail.LastIndexOf(":hex:", StringComparison.Ordinal) == world.ControlledCharacterId.Length;
        var matches = world.Events.Where(e => (!(PlayerKnowledgeOnly || mine.ButtonPressed) || received.Contains(e.Sequence) || PlayerKnowledgeOnly && OwnArrival(e)) &&
            (kind.Text.Length == 0 || e.Kind.Equals(kind.Text, StringComparison.OrdinalIgnoreCase)) &&
            (search.Text.Length == 0 || (e.ActionId + " " + e.Detail).Contains(search.Text, StringComparison.OrdinalIgnoreCase))).ToArray();
        var shown = matches.TakeLast(100).ToArray();
        entries.Text = $"符合 {matches.Length} 筆，顯示最近100筆\n" + string.Join("\n", shown.Select(e => PlayerKnowledgeOnly && OwnArrival(e)
            ? $"[{e.Tick}] 抵達地塊 ({e.Detail[arrivalPrefix.Length..].Replace(':', ',')})" : $"[{e.Tick}] {e.Kind} {e.ActionId}: {e.Detail}"));

        latestLocation = null;
        if (world.HexMap is { } map)
        {
            IReadOnlySet<HexCoord>? known = null;
            foreach (var entry in shown.Reverse())
            {
                HexCoord? cell = OwnArrival(entry) ? HexNavigation.Resolve(map, entry.Detail[actorPrefix.Length..]) :
                    entry.Kind == "ResourceRegenerated" && entry.Detail.StartsWith("grove:herb:", StringComparison.Ordinal)
                        ? map.HerbEnvironmentCell ?? HexNavigation.Resolve(map, "grove") : null;
                if (cell is not { } location || PlayerKnowledgeOnly &&
                    !(known ??= HexTravelKnowledge.Observe(world, world.ControlledCharacterId)).Contains(location)) continue;
                latestLocation = location;
                break;
            }
        }
        locate.Disabled = latestLocation is null;
    }
}
