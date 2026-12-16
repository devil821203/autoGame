using Cultivation.Domain;
using Godot;

namespace Cultivation.Presentation;

// Session-only observer. Never changes simulation state or grants control over an NPC.
public partial class CharacterJournalWindow : Window
{
    public bool PlayerKnowledgeOnly { get; init; }
    public override void _ExitTree() => text.Clear();
    private sealed class Journal(string actorId)
    {
        public readonly string[] ActionPrefixes =
            [$"ai:{actorId}:", $"player-auto:{actorId}:", $"rest:{actorId}:", $"player-rest:{actorId}:", $"board-player-auto:{actorId}:"];
        public List<string> Lines = [];
        public HashSet<string> Actions = new(StringComparer.Ordinal);
        public Dictionary<string, string> Previous = [];
        public int ObservedCharges;
        public long NextSequence;
        public long Revision;
        public long? LastDecisionAt;
    }
    private readonly Dictionary<string, Journal> journals = new(StringComparer.Ordinal);
    private List<string> lines => journals[actorId!].Lines;
    private HashSet<string> actions => journals[actorId!].Actions;
    private Dictionary<string, string> previous { get => journals[actorId!].Previous; set => journals[actorId!].Previous = value; }
    private object? session;
    private string? actorId;
    private long nextSequence { get => journals[actorId!].NextSequence; set => journals[actorId!].NextSequence = value; }
    private OptionButton characters = null!;
    private string[] ids = [], names = [];
    private WorldState? snapshot;
    private Journal? displayedJournal;
    private long displayedRevision;
    private RichTextLabel text = null!;
    public string DisplayText => text.Text;
    public string? SelectedActorId => actorId;
    public override void _Ready()
    {
        Title = "角色紀錄"; Size = new(560, 520); MinSize = new(380, 260);
        CloseRequested += Hide;
        PopupViewportLayout.LimitToViewport(this);
        var margin = new MarginContainer(); AddChild(margin); margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var column = new VBoxContainer(); margin.AddChild(column);
        column.AddChild(new Label { Text = PlayerKnowledgeOnly
            ? "本人行動、物品收支與狀態變化｜保留最近300筆。"
            : "唯讀角色觀察｜行動、物品收支、狀態與觀察到的決策\n每人保留開始觀察後最近300筆；切角色保留紀錄，切世界／讀檔重新開始。" });
        characters = new OptionButton { Visible = !PlayerKnowledgeOnly }; column.AddChild(characters);
        characters.ItemSelected += n => SelectActor(ids[(int)n]);
        text = new RichTextLabel { SizeFlagsVertical = Control.SizeFlags.ExpandFill, ScrollFollowing = true }; column.AddChild(text);
    }
    public void Track(ActionIntent intent, string controlledId)
    {
        if (PlayerKnowledgeOnly && intent.ActorId != controlledId) return;
        if (journals.TryGetValue(intent.ActorId, out var journal)) journal.Actions.Add(intent.Id);
    }
    public void SelectActor(string id)
    {
        if (snapshot is null || PlayerKnowledgeOnly || !ids.Contains(id)) return;
        actorId = id; Observe(snapshot, session!);
    }
    public void Observe(WorldState w, object identity)
    {
        if (!ReferenceEquals(session, identity) || PlayerKnowledgeOnly && actorId != w.ControlledCharacterId)
        { session = identity; journals.Clear(); actorId = w.ControlledCharacterId; }
        snapshot = w;
        if (!PlayerKnowledgeOnly)
        {
            var nextIds = w.Characters.Select(c => c.Id).ToArray();
            var nextNames = w.Characters.Select(c => c.Name).ToArray();
            if (!ids.SequenceEqual(nextIds) || !names.SequenceEqual(nextNames))
            {
                ids = nextIds; names = nextNames; characters.Clear();
                foreach (var c in w.Characters) characters.AddItem($"{c.Name} ({c.Id})");
            }
            if (actorId is null || !ids.Contains(actorId)) actorId = w.ControlledCharacterId;
            characters.Select(Array.IndexOf(ids, actorId));
        }
        var actor = w.Characters.Single(c => c.Id == actorId);
        if (!journals.ContainsKey(actor.Id))
        {
            journals.Add(actor.Id, new(actor.Id));
            nextSequence = w.NextSequence;
            Add(w.Clock.Tick, "開始觀察", $"{actor.Name} ({actor.Id})；位置 {actor.DemoLocationId}，生命 {actor.Health}");
        }
        var journal = journals[actor.Id];
        Title = $"角色紀錄 — {actor.Name}";
        foreach (var intent in w.Pending.Select(p => p.Intent).Concat(w.Scheduled.Select(s => s.Intent))) Track(intent, actor.Id);
        if (w.Time?.Charges is { } charges)
        {
            // AP charges are appended during a session. A new session starts its own journal and scans the seed history once.
            int firstCharge = journal.ObservedCharges <= charges.Count ? journal.ObservedCharges : 0;
            for (int index = firstCharge; index < charges.Count; index++)
                if (charges[index].ActorId == actor.Id) actions.Add(charges[index].ActionId);
            journal.ObservedCharges = charges.Count;
        }
        var battles = w.Combats.Where(c => c.InitiatorId == actor.Id || c.DefenderId == actor.Id || c.Allies?.Contains(actor.Id) == true).Select(c => c.Id).ToHashSet();
        if (w.BoardBattle is { } board && board.Fighters.Any(f => f.ActorId == actor.Id)) battles.Add(board.Id);
        foreach (var entry in NewSince(w.Ledger, nextSequence, static entry => entry.Sequence))
        {
            if (entry.From != actor.Id && entry.To != actor.Id) continue;
            actions.Add(entry.ActionId);
            string item = w.Items.SingleOrDefault(i => i.Id == entry.ResourceId)?.Name ?? entry.ResourceId;
            long delta = (entry.To == actor.Id ? entry.Quantity : 0) - (entry.From == actor.Id ? entry.Quantity : 0);
            Add(entry.Tick, "物品", $"{item} {delta:+0;-0;0}｜{entry.Reason}｜{entry.From} → {entry.To}");
        }
        string detailPrefix = actor.Id + ":";
        foreach (var e in NewSince(w.Events, nextSequence, static entry => entry.Sequence))
        {
            bool own = actions.Contains(e.ActionId) || battles.Contains(e.ActionId) ||
                HasActionPrefix(e.ActionId, journal.ActionPrefixes) || e.Detail == actor.Id ||
                e.Detail.StartsWith(detailPrefix, StringComparison.Ordinal);
            if (own) Add(e.Tick, "行動", $"{e.Kind}｜{e.Detail}");
        }
        if (!PlayerKnowledgeOnly && w.Time?.EventDecisions?.Traces.TryGetValue(actor.Id, out var trace) == true &&
            journal.LastDecisionAt != trace.AtSeconds)
        {
            journal.LastDecisionAt = trace.AtSeconds;
            var rejected = trace.Candidates.Where(candidate => candidate.Rejected is not null).ToArray();
            string decision = $"{trace.AtSeconds} 秒｜{trace.Detail}｜選擇 {trace.SelectedAction ?? "無"}";
            if (rejected.Length > 0)
                decision += $"｜{rejected.Length} 個候選未通過｜{rejected[0].Kind} {rejected[0].Rejected}";
            Add(w.Clock.Tick, "決策", decision);
        }
        var values = new Dictionary<string, string> {
            ["位置"] = actor.DemoLocationId + (actor.HexPosition is { } hex ? $" ({hex.Q},{hex.R})" : ""),
            ["重傷"] = actor.SeverelyInjured ? "是" : "否", ["生命"] = actor.Health.ToString(), ["體力"] = actor.Stamina?.Current.ToString() ?? "未啟用",
            ["休息"] = actor.Stamina?.Resting == true ? "是" : "否", ["昏厥"] = actor.Stamina?.Unconscious == true ? "是" : "否",
            ["疲勞"] = w.StaminaRules is { } stamina && StaminaCalculator.Fatigued(actor, stamina) ? "是" : "否",
            ["心境"] = actor.Mindset?.ToString() ?? "未啟用", ["修為"] = actor.Cultivation.ToString(), ["境界"] = actor.Realm.ToString(),
            ["煉丹熟練"] = actor.AlchemyExperience.ToString(), ["採集熟練"] = actor.GatheringExperience.ToString(),
            ["戰鬥熟練"] = actor.CombatExperience.ToString(), ["功法熟練"] = actor.MethodExperience.ToString(),
            ["功法"] = actor.MethodId ?? "無", ["武器"] = actor.CraftedWeaponId ?? actor.EquippedWeaponId ?? "無", ["防具"] = actor.EquippedArmorId ?? "無",
            ["醫術熟練"] = actor.LifeSkills?.MedicineExperience.ToString() ?? "未啟用", ["製藥熟練"] = actor.LifeSkills?.PharmacyExperience.ToString() ?? "未啟用", ["鍛造熟練"] = actor.LifeSkills?.SmithingExperience.ToString() ?? "未啟用", ["宗門"] = actor.OrganizationId ?? "無",
            ["職位"] = actor.Position.ToString(), ["聲望"] = actor.Reputation.ToString(),
            ["AP"] = w.Time?.Budgets.SingleOrDefault(b => b.ActorId == actor.Id)?.Remaining.ToString() ?? "未啟用"
        };
        foreach (var value in values)
            if (previous.TryGetValue(value.Key, out string? old) && old != value.Value) Add(w.Clock.Tick, "狀態", $"{value.Key} {old} → {value.Value}");
        previous = values;
        nextSequence = w.NextSequence;
        if (lines.Count > 300) lines.RemoveRange(0, lines.Count - 300);
        if (!ReferenceEquals(displayedJournal, journal) || displayedRevision != journal.Revision)
        {
            text.Text = string.Join("\n", journal.Lines);
            displayedJournal = journal;
            displayedRevision = journal.Revision;
        }
    }

    private static bool HasActionPrefix(string actionId, string[] prefixes)
    {
        foreach (string prefix in prefixes)
            if (actionId.StartsWith(prefix, StringComparison.Ordinal)) return true;
        return false;
    }

    private static IEnumerable<T> NewSince<T>(List<T> entries, long nextSequence, Func<T, long> sequence)
    {
        // A loaded history may be unordered. Its entries are all below the opening sequence,
        // while runtime events and ledger entries append in sequence order.
        int first = entries.Count;
        while (first > 0 && sequence(entries[first - 1]) >= nextSequence) first--;
        for (int index = first; index < entries.Count; index++)
            yield return entries[index];
    }

    private void Add(long tick, string category, string detail)
    {
        var journal = journals[actorId!];
        journal.Lines.Add($"[Tick {tick}] {category}｜{detail}");
        journal.Revision++;
    }
}
