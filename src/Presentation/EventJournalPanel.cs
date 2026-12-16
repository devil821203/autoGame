using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class EventJournalPanel : VBoxContainer
{
    private const int DisplayLimit = 100;
    public Func<WorldState> ReadWorld { get; set; } = null!;
    private OptionButton kinds = null!;
    private LineEdit search = null!;
    private RichTextLabel entries = null!;
    private CheckBox mine = null!;
    private Button locate = null!;
    private HexCoord? latestLocation;
    private string eventKind = "";
    private string[] knownKinds = [];
    public event Action<HexCoord>? LocationRequested;
    public bool PlayerKnowledgeOnly { get; init; }
    public bool IncludePlaySessionEvents { get; init; }
    public void OnlyPlayerNotifications(bool value) { mine.ButtonPressed = PlayerKnowledgeOnly || value; Refresh(); }
    public string DisplayText => entries.Text;
    public void Filter(string kind, string query) { eventKind = kind; search.Text = query; Refresh(); }
    public override void _Ready()
    {
        mine = new() { Text = IncludePlaySessionEvents ? "曆日、本人行動與已收到的通知" :
            PlayerKnowledgeOnly ? "我的通知與抵達紀錄" : "只看玩家實際收到的世界通知" };
        AddChild(mine); mine.Toggled += _ => Refresh();
        mine.SetPressedNoSignal(PlayerKnowledgeOnly);
        mine.Disabled = PlayerKnowledgeOnly;
        kinds = new() { Name = "EventKindChoices", TooltipText = "依目前可讀的事件類型篩選" };
        kinds.AddItem("全部事件");
        kinds.ItemSelected += index => { eventKind = index == 0 ? "" : knownKinds[(int)index - 1]; Refresh(); };
        AddChild(kinds);
        search = new() { PlaceholderText = "搜尋角色ID、內容或行動ID" }; AddChild(search);
        search.TextChanged += _ => Refresh();
        locate = new Button { Text = "在地圖查看最近地點", Disabled = true };
        locate.Pressed += LocateLatest;
        AddChild(locate);
        entries = new() { CustomMinimumSize = new(0, 330), SizeFlagsVertical = SizeFlags.ExpandFill }; AddChild(entries);
        VisibilityChanged += () => { if (IsVisibleInTree()) Refresh(); };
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
        bool onlyPersonal = PlayerKnowledgeOnly || mine.ButtonPressed;
        var received = onlyPersonal
            ? world.Notifications.Where(n => n.RecipientId == world.ControlledCharacterId).Select(n => n.EventSequence).ToHashSet()
            : null;
        string actorPrefix = world.ControlledCharacterId + ":";
        string arrivalPrefix = actorPrefix + "hex:";
        bool OwnArrival(WorldEvent e) => e.Kind == "HexArrived" && e.Detail.StartsWith(arrivalPrefix, StringComparison.Ordinal) &&
            e.Detail.LastIndexOf(":hex:", StringComparison.Ordinal) == world.ControlledCharacterId.Length;
        var ownActions = IncludePlaySessionEvents ? world.Time?.ActionRuntime?.Actions.Values
            .Where(action => action.ActorId == world.ControlledCharacterId || action.WorkerId == world.ControlledCharacterId)
            .Select(action => action.Id).ToHashSet(StringComparer.Ordinal) : null;
        bool IsPlaySessionEvent(WorldEvent e) => IncludePlaySessionEvents &&
            (e.Kind == "DayStarted" || ownActions?.Contains(e.ActionId) == true && GameEventName(e.Kind) != e.Kind);

        string query = search.Text;
        int matchCount = 0;
        var shown = new List<WorldEvent>(Math.Min(world.Events.Count, DisplayLimit));
        var recognizedKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int index = world.Events.Count - 1; index >= 0; index--)
        {
            var entry = world.Events[index];
            if (received is not null && !received.Contains(entry.Sequence) && !(PlayerKnowledgeOnly && OwnArrival(entry)) &&
                !IsPlaySessionEvent(entry)) continue;
            recognizedKinds.Add(entry.Kind);
            if (eventKind.Length > 0 && !entry.Kind.Equals(eventKind, StringComparison.OrdinalIgnoreCase) ||
                query.Length > 0 && !(entry.ActionId + " " + entry.Detail).Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;
            matchCount++;
            if (shown.Count < DisplayLimit) shown.Add(entry);
        }
        var options = recognizedKinds.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (!knownKinds.SequenceEqual(options, StringComparer.Ordinal))
        {
            knownKinds = options;
            kinds.Clear();
            kinds.AddItem("全部事件");
            foreach (string kind in knownKinds) kinds.AddItem(IncludePlaySessionEvents ? GameEventName(kind) :
                kind == "HexArrived" ? "抵達地塊" : kind);
        }
        int selectedKind = Array.FindIndex(knownKinds, kind => kind.Equals(eventKind, StringComparison.OrdinalIgnoreCase));
        kinds.Select(eventKind.Length == 0 ? 0 : selectedKind < 0 ? -1 : selectedKind + 1);
        shown.Reverse();
        entries.Text = $"符合 {matchCount} 筆，顯示最近{DisplayLimit}筆\n" + string.Join("\n", shown.Select(e => PlayerKnowledgeOnly && OwnArrival(e)
            ? $"[{e.Tick}] 抵達地塊 ({e.Detail[arrivalPrefix.Length..].Replace(':', ',')})"
            : IncludePlaySessionEvents && IsPlaySessionEvent(e) ? $"[{e.Tick}] {GameEventName(e.Kind)}"
            : $"[{e.Tick}] {e.Kind} {e.ActionId}: {e.Detail}"));

        latestLocation = null;
        if (world.HexMap is { } map)
        {
            IReadOnlySet<HexCoord>? known = null;
            for (int index = shown.Count - 1; index >= 0; index--)
            {
                var entry = shown[index];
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

    private static string GameEventName(string kind) => kind switch
    {
        "DayStarted" => "新的一日開始",
        "HexArrived" => "抵達地塊",
        "TravelCompleted" => "旅行完成",
        "MortalTrainingStarted" => "開始修練",
        "MortalTrainingCompleted" or "MethodTrainingCompleted" => "修練完成",
        "MedicalTreatmentCompleted" => "治療完成",
        "PaidServiceCompleted" => "委託已結算",
        "LifeCrafted" => "製作完成",
        _ => kind
    };
}
