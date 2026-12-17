using Godot;
using Cultivation.Domain;
using Cultivation.Simulation;

namespace Cultivation.Presentation;

public partial class MortalCultivationPanel : VBoxContainer
{
    public Func<WorldState>? ReadWorld { get; set; }
    public bool ShowActionDiagnostics { get; init; } = true;
    public bool StrategyOnly { get; init; }
    public event Action<ActionIntent>? Requested;
    public event Action<string, IReadOnlyList<string>>? BoardTechniquesChanged;
    public event Action<string, string?>? PrimaryTrainingMethodChanged;
    public event Action<string>? TrainingCancellationRequested;
    private readonly OptionButton targets = new();
    private readonly SpinBox repetitions = new() { MinValue = 1, MaxValue = 1, Step = 1, Value = 1 };
    private readonly Label batchInfo = new();
    private readonly OptionButton methodSkills = new();
    private readonly Button methodTrain = new() { Text = "修練選定功法（主角）" };
    private readonly Button techniqueToggle = new();
    private readonly Button primaryMethod = new() { Name = "PrimaryTrainingMethod", Visible = false };
    private readonly Label techniqueCapacity = new();
    private string[] skillIds = [];
    private readonly RichTextLabel details = new() { SizeFlagsVertical = SizeFlags.ExpandFill, CustomMinimumSize = new(0, 280) };
    private readonly Button train = new() { Text = "修練選定屬性（主角）" };
    private readonly Button meditate = new() { Text = "打坐（主角）" };
    private readonly Button stopTraining = new() { Name = "StopTraining", Text = "停止修練", Visible = false };
    private readonly Button breakthrough = new() { Text = "嘗試首次突破", Visible = false };
    private readonly MortalAttribute[] choices = Enum.GetValues<MortalAttribute>().Where(a => MortalCultivationCalculator.Aspect(a) != CultivationAspect.Qi).ToArray();
    public string DetailsText => details.Text;
    public int Repetitions { get => (int)repetitions.Value; set => repetitions.Value = value; }
    public string BatchText => batchInfo.Text;
    public static string AttributeName(MortalAttribute a) => a switch {
        MortalAttribute.Intelligence => "智力", MortalAttribute.MentalStrength => "精神", MortalAttribute.DivineSense => "神識", MortalAttribute.Willpower => "意志",
        MortalAttribute.Strength => "力量", MortalAttribute.Agility => "敏捷", MortalAttribute.Constitution => "體質", MortalAttribute.Sensitivity => "感應",
        MortalAttribute.QiSense => "氣感", MortalAttribute.Comprehension => "悟性", _ => "氣運" };
    public override void _Ready()
    {
        AddChild(new Label { Text = StrategyOnly ? "功法與修為｜可設定自主主修及戰鬥招式" : "凡人修為｜手動指令優先，無指令時主角可自主排程" });
        var batchRow = new HBoxContainer(); AddChild(batchRow); batchRow.AddChild(new Label { Text = "連續修練次數" }); batchRow.AddChild(repetitions); batchRow.AddChild(batchInfo);
        repetitions.ValueChanged += _ => { if (ReadWorld?.Invoke() is { } world) UpdateBatchInfo(world); };
        var row = new HBoxContainer(); AddChild(row); row.AddChild(targets);
        foreach (var a in choices) targets.AddItem(AttributeName(a));
        row.AddChild(train); row.AddChild(meditate); row.AddChild(stopTraining); AddChild(details);
        batchRow.Visible = row.Visible = !StrategyOnly;
        stopTraining.Pressed += () =>
        {
            if (ReadWorld?.Invoke() is { } world) TrainingCancellationRequested?.Invoke(world.ControlledCharacterId);
        };
        var methodRow = new HBoxContainer(); AddChild(methodRow); methodRow.AddChild(methodSkills); methodRow.AddChild(methodTrain);
        methodTrain.Visible = !StrategyOnly;
        methodRow.AddChild(primaryMethod); methodRow.AddChild(techniqueToggle); methodRow.AddChild(techniqueCapacity);
        methodSkills.ItemSelected += _ =>
        {
            UpdateMethodButton();
            if (ReadWorld?.Invoke() is { } world)
            {
                UpdateTechniqueButton(world);
                UpdatePrimaryButton(world);
            }
        };
        primaryMethod.Pressed += () =>
        {
            if (ReadWorld?.Invoke() is not { } world || SelectedLearnedMethodId(world) is not { } methodId) return;
            var actor = world.Characters.Single(item => item.Id == world.ControlledCharacterId);
            PrimaryTrainingMethodChanged?.Invoke(actor.Id, actor.PrimaryTrainingMethodId == methodId ? null : methodId);
        };
        methodTrain.Pressed += () => {
            if (ReadWorld?.Invoke() is not { } w || methodSkills.Selected < 0 || methodSkills.Selected >= skillIds.Length) return;
            var skill = w.Methods?.Catalog.Methods.SelectMany(m => m.Skills).SingleOrDefault(s => s.Id == skillIds[methodSkills.Selected]);
            if (skill is null) return;
            Requested?.Invoke(new($"method-player:{w.NextSequence}", w.ControlledCharacterId, w.ControlledCharacterId, "method:" + skill.Id, (long)repetitions.Value, 0,
                DecisionSource.Player, skill.CultivationTarget is null ? ActionKind.TrainMortalAttribute : ActionKind.MeditateQi));
        };
        techniqueToggle.Pressed += () =>
        {
            if (ReadWorld?.Invoke() is not { } world || methodSkills.Selected < 0 || methodSkills.Selected >= skillIds.Length) return;
            var actor = world.Characters.Single(a => a.Id == world.ControlledCharacterId);
            string id = skillIds[methodSkills.Selected];
            var selected = (actor.ConfiguredBoardTechniques ?? BoardTechniques.LearnedPhysical(world, actor)
                .Select(skill => skill.Id).ToArray()).ToList();
            if (!selected.Remove(id)) selected.Add(id);
            BoardTechniquesChanged?.Invoke(actor.Id, selected);
        };
        train.Pressed += () => Request(false); meditate.Pressed += () => Request(true);
        AddChild(breakthrough);
        breakthrough.Pressed += () =>
        {
            if (ReadWorld?.Invoke() is not { } world) return;
            var intent = DemoBreakthroughActions.Intent(world, $"first-realm:{world.NextSequence}");
            if (ActionValidator.Validate(world, intent) is null) Requested?.Invoke(intent);
        };
    }
    public void Request(bool meditation)
    {
        if (ReadWorld?.Invoke() is not { MortalActionRules: not null } w) return;
        var a = w.ControlledCharacterId;
        Requested?.Invoke(new($"mortal-player:{w.NextSequence}", a, a, meditation ? "qi" : choices[targets.Selected].ToString(), (long)repetitions.Value, 0,
            DecisionSource.Player, meditation ? ActionKind.MeditateQi : ActionKind.TrainMortalAttribute));
    }
    public static string Describe(WorldState w, CharacterState a, bool showActionDiagnostics = true)
    {
        if (a.MortalCultivation is not { } s || w.MortalTrainingRules is not { } r) return "未啟用凡人修為";
        var lines = new List<string> { $"{a.Name}｜{(s.Stage == CultivationStage.Mortal ? "凡人" : "第一境")}｜體力 {a.Stamina?.Current}｜感炁：{s.Awakening switch { QiAwakeningStage.Unaware => "未感炁", QiAwakeningStage.Eligible => "等待得炁", _ => "已得炁" }}",
            $"入門 {s.QiInitiationExperience}/{w.MortalActionRules?.InitiationExperienceRequired}｜得炁嘗試 {s.AwakeningAttempts}｜正式炁功經驗 {s.QiExperience}" };
        if (a.Id == w.ControlledCharacterId && DemoSpiritField.AtCurrentPosition(w, a) is { } energy)
            lines.Add($"所在地靈氣 {energy.Available}/{energy.Capacity}｜有效等級 {energy.EffectiveLevel}");
        if (DemoBreakthroughActions.Life(w, a) is { } life && w.Time?.DemoLifeRules is { } lifeRules)
        {
            lines.Add($"年齡 {life.Age}｜壽元剩餘 {life.RemainingLife} 年｜生機剩餘 {life.RemainingVitality} 年");
            if (s.Awakening == QiAwakeningStage.Awakened && s.Stage == CultivationStage.Mortal)
                lines.Add($"首次突破成功率 {lifeRules.SuccessChance(s):P1}｜耗用 {lifeRules.AttemptActionPoints} AP");
            if (s.DemoLife?.TrueQi is decimal qi) lines.Add($"真元 {qi:0.##}");
            if (s.DemoLife?.SpiritEnergy is decimal spirit) lines.Add($"神元 {spirit:0.##}");
        }
        foreach (var aspect in Enum.GetValues<CultivationAspect>())
        {
            long level = MortalCultivationCalculator.Level(s, aspect);
            lines.Add($"{aspect switch { CultivationAspect.Spirit => "性功", CultivationAspect.Body => "命功", _ => "炁功" }}：{level}級｜{MortalCultivationCalculator.CompletedLayers(level, r)}重｜下一級 {MortalCultivationCalculator.Threshold(level, r)}經驗");
        }
        foreach (var attribute in Enum.GetValues<MortalAttribute>())
            lines.Add(attribute == MortalAttribute.Comprehension && w.DemoAttributes?.InnateComprehension == true
                ? $"先天悟性：{CurrentAttributeCalculator.Value(w, a, attribute)}"
                : $"{AttributeName(attribute)}：{CurrentAttributeCalculator.Value(w, a, attribute)}（基礎{s.BaseAttributes.GetValueOrDefault(attribute)}、修練+{s.AttributeGrowth.GetValueOrDefault(attribute)}）｜經驗 {s.Experience.GetValueOrDefault(attribute)}");
        var task = w.MortalTrainingWork.SingleOrDefault(t => t.Intent.ActorId == a.Id);
        long unitDuration = task is not null && MethodTraining.IsMethod(task.Intent) ? w.Methods!.Catalog.TrainingRules.DurationTicks : w.MortalActionRules!.DurationTicks;
        lines.Add(task is null ? "目前未修練" : $"修練中：{task.Intent.ResourceId}，剩{task.RemainingIterations}次／{GameTimeDisplay.Duration(w, task.DueTick - w.Clock.Tick + (task.RemainingIterations - 1) * unitDuration)}");
        if (task?.DueAtSeconds is { } due && w.Time?.DiscreteEvents is { } seconds)
            lines.Add($"秒制下一次結算尚餘 {Math.Max(0, due - seconds.WorldTime)}秒");
        if ((a.Id == w.ControlledCharacterId || showActionDiagnostics) &&
            w.Methods?.Catalog.Methods.SingleOrDefault(method => method.Id == a.PrimaryTrainingMethodId) is { } primary)
            lines.Add($"自主修練主修：{primary.Name}");
        if(showActionDiagnostics && w.Time?.ActionRuntime is { } runtime)
            foreach(var action in runtime.Actions.Values.Where(x=>x.ActorId==a.Id||x.WorkerId==a.Id).OrderBy(x=>x.StartedAt).ThenBy(x=>x.Id,StringComparer.Ordinal))
                lines.Add($"R2 {action.Id}／{action.ResourceId}：{action.Phase}，段落{action.CompletedSegments}/{action.TotalSegments}，相關角色AP合計已付{action.ActionPointsPaid}，工作者體力已耗{action.StaminaConsumed}，版本{action.Version}");
        if (w.Methods is { } methods && methods.Learners.TryGetValue(a.Id, out var learned))
            foreach (var method in methods.Catalog.Methods)
            foreach (var skill in method.Skills.Where(s => learned.ContainsKey(s.Id)))
                lines.Add($"{method.Name}／{skill.Name}：熟練{learned[skill.Id]}，第{MethodTraining.Layer(w, a.Id, skill.Id)}層");
        return string.Join("\n", lines);
    }
    public void Refresh(WorldState w)
    {
        repetitions.MaxValue = w.Time?.ActionDriven?.TrainingBatchLimit ?? 1;
        UpdateBatchInfo(w);
        var actor = w.Characters.Single(a => a.Id == w.ControlledCharacterId);
        train.Disabled = meditate.Disabled = w.MortalActionRules is null || actor.MortalCultivation?.Stage != CultivationStage.Mortal;
        breakthrough.Visible = !StrategyOnly && w.Time?.DemoLifeRules is not null && actor.MortalCultivation?.Stage == CultivationStage.Mortal;
        breakthrough.Disabled = !breakthrough.Visible ||
            ActionValidator.Validate(w, DemoBreakthroughActions.Intent(w, $"first-realm:{w.NextSequence}")) is not null;
        details.Text = Describe(w, actor, ShowActionDiagnostics);
        var known=w.Methods?.Learners.GetValueOrDefault(w.ControlledCharacterId);
        string[] next=w.Methods?.Catalog.Methods.SelectMany(m=>m.Skills)
            .Where(s=>known?.ContainsKey(s.Id)==true || MethodTraining.HasManual(w,w.ControlledCharacterId,s.Id))
            .Select(s=>s.Id).ToArray() ?? [];
        if (!next.SequenceEqual(skillIds)) {
            bool wasEmpty = skillIds.Length == 0;
            string? previous = methodSkills.Selected >= 0 && methodSkills.Selected < skillIds.Length
                ? skillIds[methodSkills.Selected] : null;
            skillIds = next;
            methodSkills.Clear();
            foreach (string id in skillIds) methodSkills.AddItem(w.Methods!.Catalog.Methods.SelectMany(m => m.Skills).Single(s => s.Id == id).Name);
            methodSkills.Select(previous is not null ? Array.IndexOf(skillIds, previous) : wasEmpty && skillIds.Length > 0 ? 0 : -1);
        }
        for(int n=0;n<skillIds.Length;n++)
        {
            string id=skillIds[n];
            var skill=w.Methods!.Catalog.Methods.SelectMany(m=>m.Skills).Single(s=>s.Id==id);
            string label=known?.ContainsKey(id)==true ? skill.Name : skill.Name+"（研讀秘籍）";
            if(methodSkills.GetItemText(n)!=label) methodSkills.SetItemText(n,label);
        }
        UpdateMethodButton();
        UpdateTechniqueButton(w);
        UpdatePrimaryButton(w);
        string? cancellationError = SimulationEngine.TrainingCancellationError(w, w.ControlledCharacterId);
        stopTraining.Visible = cancellationError is null;
        stopTraining.Disabled = cancellationError is not null;
        stopTraining.TooltipText = "保留已完成的經驗與熟練。未開始的指令不扣費，已付行動點不退。";
    }

    private string? SelectedLearnedMethodId(WorldState world)
    {
        int selected = methodSkills.Selected;
        if (selected < 0 || selected >= skillIds.Length || world.Methods is not { } state ||
            state.Learners.GetValueOrDefault(world.ControlledCharacterId)?.ContainsKey(skillIds[selected]) != true)
            return null;
        string skillId = skillIds[selected];
        return state.Catalog.Methods.SingleOrDefault(method => method.Skills.Any(skill => skill.Id == skillId))?.Id;
    }

    private void UpdatePrimaryButton(WorldState world)
    {
        string? methodId = SelectedLearnedMethodId(world);
        primaryMethod.Visible = methodId is not null;
        if (methodId is null) return;
        var actor = world.Characters.Single(item => item.Id == world.ControlledCharacterId);
        bool selected = actor.PrimaryTrainingMethodId == methodId;
        string? error = MethodTraining.PrimaryMethodChangeError(world, actor.Id, selected ? null : methodId);
        primaryMethod.Text = selected ? "取消主修" : "設為主修";
        primaryMethod.Disabled = error is not null;
        primaryMethod.TooltipText = error ?? "只指定自主修練功法，已學熟練及手動修練選擇保留。";
    }

    private void UpdateTechniqueButton(WorldState world)
    {
        techniqueCapacity.Visible = world.CombatRules?.DemoChannels?.PhysicalTechniques is not null;
        techniqueToggle.Visible = false;
        if (!techniqueCapacity.Visible) return;
        var actor = world.Characters.Single(a => a.Id == world.ControlledCharacterId);
        var learned = BoardTechniques.LearnedPhysical(world, actor).ToArray();
        int equipped = actor.ConfiguredBoardTechniques?.Count ?? learned.Length;
        int capacity = BoardTechniques.Capacity(world, actor);
        techniqueCapacity.Text = $"招式 {equipped}/{capacity}";
        if (methodSkills.Selected < 0 || methodSkills.Selected >= skillIds.Length ||
            !learned.Any(skill => skill.Id == skillIds[methodSkills.Selected])) return;
        bool configured = BoardTechniques.IsConfigured(actor, skillIds[methodSkills.Selected]);
        techniqueToggle.Visible = true;
        techniqueToggle.Text = configured ? "取消配置招式" : "配置招式";
        bool fighting = !BoardTechniques.CanReconfigure(world, actor.Id);
        techniqueToggle.Disabled = fighting || !configured && equipped >= capacity;
        techniqueToggle.TooltipText = fighting ? "戰鬥期間無法變更技能配置" :
            !configured && equipped >= capacity ? "招式格已滿" : "";
    }
    private void UpdateMethodButton() => methodTrain.Disabled = train.Disabled ||
        methodSkills.Selected < 0 || methodSkills.Selected >= skillIds.Length;

    private void UpdateBatchInfo(WorldState w)
    {
        long count = (long)repetitions.Value;
        var normal = w.MortalActionRules;
        batchInfo.Text = normal is null ? "本情境未啟用修練" : $"屬性／打坐：{GameTimeDisplay.Duration(w, count * normal.DurationTicks)}／{count * normal.ActionPoints}AP";
        if (w.Methods is { } methods) batchInfo.Text += $"；功法：{GameTimeDisplay.Duration(w, count * methods.Catalog.TrainingRules.DurationTicks)}／{count * methods.Catalog.TrainingRules.ActionPointCost}AP";
        batchInfo.TooltipText = "開始一次扣總AP，每段結算體力與經驗；中斷不退已付AP。";
    }
    public override void _ExitTree()
    {
        // Release shaped text before Godot tears down its font/rendering services.
        details.Clear();
    }
}
