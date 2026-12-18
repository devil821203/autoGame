using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;
using System.Globalization;

namespace Cultivation.Presentation;

public partial class IntelligenceCenterPanel : VBoxContainer
{
    public Func<WorldState> ReadWorld { get; init; } = null!;
    public event Action<ActionIntent>? Requested;
    private Label status = null!, facts = null!;
    private Button accept = null!, surveyFood = null!, surveyWildlife = null!, surveyHerbs = null!, surveySpirit = null!, report = null!, acquire = null!;
    private OptionButton reports = null!, offers = null!;
    private (int Version, long Amount, string Text)[] reportOptions = [], offerOptions = [];

    public override void _Ready()
    {
        status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        AddChild(status);
        var actions = new HFlowContainer();
        AddChild(actions);
        accept = AddButton(actions, "承接探索委託", () => Send(ActionKind.AcceptExplorationCommission, "intelligence"));
        surveyFood = AddButton(actions, "調查本站糧食", () => Send(ActionKind.SurveyIntelligence, nameof(IntelligenceField.Food)));
        surveyWildlife = AddButton(actions, "調查本站怪物", () => Send(ActionKind.SurveyIntelligence, nameof(IntelligenceField.Wildlife)));
        surveyHerbs = AddButton(actions, "調查本站採集材料", () => Send(ActionKind.SurveyIntelligence, nameof(IntelligenceField.Herbs)));
        surveySpirit = AddButton(actions, "調查本站靈氣", () => Send(ActionKind.SurveyIntelligence, nameof(IntelligenceField.Spirit)));
        var reportRow = new HFlowContainer();
        AddChild(reportRow);
        reports = new OptionButton { CustomMinimumSize = new(330, 0) };
        reportRow.AddChild(reports);
        report = AddButton(reportRow, "回報並領獎", () => SendSelected(ActionKind.ReportIntelligence, reports, reportOptions));
        var offerRow = new HFlowContainer();
        AddChild(offerRow);
        offers = new OptionButton { CustomMinimumSize = new(330, 0) };
        offerRow.AddChild(offers);
        acquire = AddButton(offerRow, "取得所選情報", () => SendSelected(ActionKind.AcquireIntelligence, offers, offerOptions));
        facts = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        AddChild(facts);
    }

    public void Refresh(WorldState world, CharacterState actor)
    {
        Visible = world.ExplorationIntelligence is not null;
        if (world.ExplorationIntelligence is not { } state) return;
        var center = ExplorationIntelligence.LocalCenter(world, actor);
        var site = world.HexMap?.Sites.FirstOrDefault(site => site.Id == center?.SiteId);
        var target = center is null ? null : ExplorationIntelligence.CommissionTarget(world, center.Id);
        var assignment = state.Commissions.GetValueOrDefault(actor.Id);
        if (assignment is not null && ExplorationIntelligence.Now(world) - assignment.AcceptedAt >= state.Policy.FreshnessSeconds)
            assignment = null;
        status.Text = site is null ? "探索情報｜回到聚落任務中心才能回報或取得城鎮情報。" : $"{site.Name}任務中心";
        status.Text += assignment is not null ? $"\n進行中：調查 {assignment.Target} 的糧食、野生動物或採集材料，完成後回原委託地回報。" :
            target is { } cell ? $"\n探索委託：前往 {cell} 調查可採集資源。資源與風險未知，合格回報可獲 {state.Policy.ReportReward} 錢財。" : "";
        accept.Disabled = assignment is not null || target is null;
        surveyFood.Disabled = surveyWildlife.Disabled = surveyHerbs.Disabled = actor.HexPosition is null || world.HexMap?.Journeys.Any(trip => trip.ActorId == actor.Id) == true;
        surveySpirit.Visible = world.HexMap?.DemoSpiritField is not null;
        surveySpirit.Disabled = surveyFood.Disabled;
        var submissions = center is null ? [] : ExplorationIntelligence.Reports(world, actor, center.Id);
        var catalog = center is null ? [] : ExplorationIntelligence.Catalog(world, actor, center.Id);
        Populate(reports, ref reportOptions, submissions.Select(entry => (entry.Version, entry.Reward,
            $"{FieldName(entry.Field)}｜{entry.Cell}｜獎勵 {entry.Reward}" )).ToArray(), "無可回報的實地見聞");
        Populate(offers, ref offerOptions, catalog.Where(entry => !entry.AlreadyKnown).Select(entry => (entry.Version, entry.Price,
            entry.PublicDetails is { } details ? $"免費地理｜{details.Cell}｜{details.Geography?.SiteName ?? "地形"}" :
                $"詳細{(entry.Field == IntelligenceField.Herbs ? "採集材料" : FieldName(entry.Field))}｜第 {entry.ObservedAt} 世界秒調查｜{entry.Price} 錢財")).ToArray(), "無新的可取得情報");
        report.Disabled = reportOptions.Length == 0;
        acquire.Disabled = offerOptions.Length == 0;
        acquire.TooltipText = "購買詳細線索時也可取得任務中心已有的公開路線。";
        var detailsKnown = ExplorationIntelligence.Known(world, actor.Id, IntelligenceField.Food)
            .Concat(ExplorationIntelligence.Known(world, actor.Id, IntelligenceField.Wildlife))
            .Concat(ExplorationIntelligence.Known(world, actor.Id, IntelligenceField.Herbs))
            .Concat(ExplorationIntelligence.Known(world, actor.Id, IntelligenceField.Spirit))
            .OrderByDescending(entry => entry.ObservedAt).ThenBy(entry => entry.Id).Take(12);
        facts.Text = "本人近期情報\n" + string.Join("\n", detailsKnown.Select(entry => $"{entry.Cell}｜{Describe(world, entry, actor.Id)}"));
    }

    internal static string Describe(WorldState world, IntelligenceObservation observation, string actorId)
    {
        var reference = ExplorationIntelligence.Reference(world, actorId, observation.Cell, observation.Field);
        string source = reference?.Source switch
        {
            IntelligenceSource.Direct => "親自調查",
            IntelligenceSource.Purchased => "任務中心購買",
            IntelligenceSource.Public => "任務中心公開",
            _ => "來源未知"
        };
        string measurement = observation.Amount == 0 ? "當時未發現" : observation.Field == IntelligenceField.Spirit ?
            $"當時靈氣等級 {observation.Amount}" : $"當時觀察到 {observation.Amount}";
        return $"{FieldName(observation.Field)}：{measurement}｜觀察第 {observation.ObservedAt} 世界秒" +
            (observation.SmallGame is int game ? $"｜小型獵物 {game}" : "") +
            (observation.Wolves is > 0 ? $"｜狼 {observation.Wolves}" : "") +
            (observation.Bandits is > 0 ? $"｜盜匪 {observation.Bandits}" : "") +
            (reference is null ? "" : $"｜{source}，取得第 {reference.AcquiredAt} 世界秒") +
            (ExplorationIntelligence.IsStale(world, observation) ? "｜可能過期" : "");
    }

    private static string FieldName(IntelligenceField field) => field switch
    {
        IntelligenceField.Food => "糧食", IntelligenceField.Herbs => "藥材", IntelligenceField.Spirit => "靈氣", _ => "怪物"
    };

    private static Button AddButton(Container parent, string text, Action pressed)
    {
        var button = new Button { Text = text };
        parent.AddChild(button);
        button.Pressed += pressed;
        return button;
    }

    private static void Populate(OptionButton picker, ref (int Version, long Amount, string Text)[] previous,
        (int Version, long Amount, string Text)[] next, string empty)
    {
        if (picker.ItemCount > 0 && previous.SequenceEqual(next)) return;
        int selected = previous.ElementAtOrDefault(picker.Selected).Version;
        previous = next;
        picker.Clear();
        if (next.Length == 0) picker.AddItem(empty);
        else foreach (var option in next) picker.AddItem(option.Text);
        picker.Select(Math.Max(0, Array.FindIndex(next, option => option.Version == selected)));
    }

    private void SendSelected(ActionKind kind, OptionButton picker, (int Version, long Amount, string Text)[] options)
    {
        if (picker.Selected < 0 || picker.Selected >= options.Length) return;
        var option = options[picker.Selected];
        Send(kind, option.Version.ToString(CultureInfo.InvariantCulture), option.Amount);
    }

    private void Send(ActionKind kind, string selection, long? price = null)
    {
        var world = ReadWorld();
        var actor = world.Characters.Single(person => person.Id == world.ControlledCharacterId);
        string? target = kind == ActionKind.SurveyIntelligence ? actor.HexPosition?.ToString() :
            ExplorationIntelligence.LocalCenter(world, actor)?.Id;
        if (target is not null) Requested?.Invoke(ExplorationIntelligence.Intent(world, actor, DecisionSource.Player, kind, target, selection, price));
    }
}
