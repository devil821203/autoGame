using System.Globalization;
using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class CharacterAttributesWindow : Window
{
    public bool PlayerKnowledgeOnly { get; init; }
    public override void _ExitTree() => details.Clear();
    private OptionButton characters = null!;
    private CheckButton attributeSources = null!;
    private RichTextLabel details = null!;
    private TextureRect portrait = null!;
    private string? portraitAppearance;
    private WorldState? snapshot;
    private object? session;
    private string? selectedId;
    private string[] ids = [], names = [];
    public string DisplayText => details.Text;
    internal string? PortraitPath => portrait.Texture?.ResourcePath;
    public string? SelectedActorId => selectedId;
    private static readonly (string Title, string Fields)[] Groups = [
        ("身分與位置", "Id:角色ID|Name:姓名|DemoAppearanceId:外觀識別碼|Identity:身分|TestProfession:測試專職|Aspiration:志向|RegionId:區域|DemoLocationId:目前據點|HexPosition:六角座標|OrganizationId:組織|Position:職位|MemberExperience:組織待遇|MentorId:師父|MonsterKind:怪物類型|Hostile:敵對"),
        ("生命與狀態", "SeverelyInjured:重傷|Health:生命|Mindset:心境|Stamina:體力狀態"),
        ("養成、天賦與裝備", "MortalCultivation:凡人修為|CraftedWeaponId:鍛造武器|EquippedArmorId:防具|EquipmentAttackBonus:裝備攻擊加成|EquipmentDefenseBonus:裝備防禦加成|LifeSkills:生活技藝資料|Realm:境界|Cultivation:修為|MethodId:功法|MethodExperience:功法熟練|AlchemyTalent:煉丹天賦倍率|AlchemyChance:基礎煉丹成功率|AlchemyExperience:煉丹熟練|GatheringExperience:採集熟練|CombatExperience:戰鬥熟練|EquippedWeaponId:裝備武器|BaseAttack:基礎攻擊|BaseDefense:基礎防禦|Reputation:聲望"),
        ("性格、需求與決策參數", "WealthWeight:財富權重|GrowthWeight:成長權重|Caution:謹慎|SocialWeight:社交權重|MarketAffinity:市場偏好|SectAffinity:宗門偏好|CombatDrive:戰鬥動機|DesiredStones:期望錢財|DesiredCultivation:期望修為|DesiredReputation:期望聲望|SocialCooldownUntil:社交冷卻截止Tick")
    ];
    public override void _Ready()
    {
        Title = "角色完整屬性"; Size = new(620,650); MinSize = new(380,300); CloseRequested += Hide;
        PopupViewportLayout.LimitToViewport(this);
        var margin = new MarginContainer(); AddChild(margin); margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var column = new VBoxContainer(); margin.AddChild(column);
        column.AddChild(new Label { Text = PlayerKnowledgeOnly ? "選擇本人或視野內的角色。" : "唯讀觀察：預設主角色；選取NPC不會改變玩家操控角色。" });
        characters = new OptionButton(); column.AddChild(characters);
        characters.ItemSelected += n => SelectActor(ids[(int)n]);
        portrait = new TextureRect
        {
            Visible = false, CustomMinimumSize = new(0, 100),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
        };
        column.AddChild(portrait);
        attributeSources = new CheckButton { Text = "顯示屬性數值來源", Visible = false };
        attributeSources.Toggled += _ => Render();
        column.AddChild(attributeSources);
        details = new RichTextLabel { SizeFlagsVertical = Control.SizeFlags.ExpandFill }; column.AddChild(details);
    }
    public void SelectActor(string id)
    {
        if (snapshot is null || !ids.Contains(id)) return;
        selectedId = id; characters.Select(Array.IndexOf(ids,id)); Render();
    }
    public void Refresh(WorldState world, object identity)
    {
        if (!ReferenceEquals(session,identity)) { session = identity; selectedId = world.ControlledCharacterId; }
        snapshot = world;
        var player = world.Characters.Single(c => c.Id == world.ControlledCharacterId);
        var visible = PlayerKnowledgeOnly ? world.Characters.Where(c=>c.Id==player.Id ||
            c.RegionId==player.RegionId && (world.HexMap is { } map
                ? HexNavigation.Position(map,c).DistanceTo(HexNavigation.Position(map,player))<=1
                : c.DemoLocationId==player.DemoLocationId)).ToList() : world.Characters;
        var nextIds = visible.Select(c=>c.Id).ToArray(); var nextNames = visible.Select(c=>c.Name).ToArray();
        if (!ids.SequenceEqual(nextIds) || !names.SequenceEqual(nextNames))
        {
            ids = nextIds; names = nextNames; characters.Clear();
            foreach(var c in visible) characters.AddItem(PlayerKnowledgeOnly ? c.Name : $"{c.Name} ({c.Id})");
        }
        if (!ids.Contains(selectedId)) selectedId = world.ControlledCharacterId;
        characters.Select(Array.IndexOf(ids,selectedId)); Render();
    }
    private void Render()
    {
        if (snapshot is not { } w || selectedId is null) return;
        var a = w.Characters.Single(c=>c.Id==selectedId); var lines = new List<string> { $"{a.Name}｜目前Tick {w.Clock.Tick}" };
        Title = "角色完整屬性 — " + a.Name;
        string? appearance = a.DemoAppearanceParts?.BaseAppearanceId ?? a.DemoAppearanceId ??
            (a.DemoRole is null ? null : DemoAppearanceCatalog.DefaultId);
        if (appearance != portraitAppearance)
        {
            portraitAppearance = appearance;
            portrait.Texture = appearance is null ? null : DemoAppearanceCatalog.Portrait(appearance);
            portrait.Visible = portrait.Texture is not null;
        }
        attributeSources.Visible = w.DemoAttributes is not null && a.MortalCultivation is not null &&
            (!PlayerKnowledgeOnly || a.Id == w.ControlledCharacterId);
        if (PlayerKnowledgeOnly && a.Id!=w.ControlledCharacterId)
        {
            Title="觀察角色 — "+a.Name;
            details.Text=$"{a.Name}｜{(a.Hostile?"敵對":"非敵對")}\n所在位置：{a.HexPosition?.ToString() ?? a.DemoLocationId}" +
                Main.GameActivity(w, a.Id, includeResult: false);
            return;
        }
        string Value(object? value) => value switch {
            MortalCultivationState => "見下方凡人修為明細",
            LifeSkills life => $"醫術熟練 {life.MedicineExperience}／製藥熟練 {life.PharmacyExperience}／鍛造熟練 {life.SmithingExperience}",
            OrganizationMemberExperience member => $"滿意度 {member.Satisfaction}/100｜忠誠 {member.Loyalty}/100",
            null => "無／未啟用", bool flag => flag ? "是" : "否",
            double number => number.ToString("0.####",CultureInfo.InvariantCulture),
            StaminaState s => $"{s.Current}／{w.StaminaRules?.Maximum.ToString() ?? "未啟用"}；休息：{(s.Resting?"是":"否")}；昏厥：{(s.Unconscious?"是":"否")}；住處：{s.HomeLocationId??"無"}；有床：{(s.HasBed?"是":"否")}",
            TestProfession profession => profession switch { TestProfession.Physician => "醫師", TestProfession.Pharmacist => "藥師", TestProfession.Smith => "鍛造師", TestProfession.Cook => "仙廚", TestProfession.SpiritTraining => "性功修練者", TestProfession.BodyTraining => "命功修練者", TestProfession.QiTraining => "炁功修練者", _ => "無" },
            Aspiration aspiration => w.Aspirations.SingleOrDefault(d=>d.Id==aspiration)?.Name ?? aspiration.ToString(),
            CharacterIdentity identity => identity switch { CharacterIdentity.Player=>"玩家",CharacterIdentity.Alchemist=>"煉丹師",CharacterIdentity.Herbalist=>"採藥師",CharacterIdentity.Fighter=>"戰鬥者",_=>"散修" },
            OrganizationPosition position => position switch {OrganizationPosition.Leader=>"宗主／首領",OrganizationPosition.Elder=>"長老",OrganizationPosition.Member=>"成員",_=>"無"},
            CharacterCondition condition => condition switch {CharacterCondition.Healthy=>"健康",CharacterCondition.Injured=>"受傷",_=>"失能"},
            _ => value.ToString() ?? "無"
        };
        var properties = typeof(CharacterState).GetProperties(); var displayed = new HashSet<string>();
        foreach(var group in Groups)
        {
            lines.Add("\n【"+group.Title+"】");
            foreach(var field in group.Fields.Split('|'))
            {
                var parts=field.Split(':'); var p=properties.Single(p=>p.Name==parts[0]); displayed.Add(p.Name);
                string text = p.Name == nameof(CharacterState.MemberExperience) && a.MemberExperience is null &&
                    a.Position is OrganizationPosition.Member or OrganizationPosition.Elder &&
                    w.SocialRules?.MemberTreatment is { } initialTreatment
                    ? $"滿意度 {initialTreatment.StartingSatisfaction}/100｜忠誠 {initialTreatment.StartingLoyalty}/100"
                    : Value(p.GetValue(a));
                lines.Add($"{parts[1]}：{text}");
            }
        }
        // New persisted character fields remain visible even before their translated labels are added.
        foreach(var p in properties.Where(p=>!displayed.Contains(p.Name))) lines.Add($"{p.Name}：{Value(p.GetValue(a))}");
        if (w.DemoCreeds?.Recognition(w, a) is { } recognition)
            lines.Add($"信條認同：{string.Join("、", recognition.CreedNames)}｜有效忠誠 {recognition.EffectiveLoyalty}/100");
        var stats=CharacterProgression.Stats(a,w.Advancement); var growth=CharacterGrowthCalculator.Modifiers(w,a);
        lines.Add("\n【目前生效數值（共用核心計算）】");
        lines.Add($"攻擊：{stats.Attack}｜防禦：{stats.Defense}｜狀態：{(a.SeverelyInjured?"重傷":Value(stats.Condition))}");
        lines.Add($"功法等級：{stats.MethodLevel}｜煉丹等級：{stats.AlchemyLevel}｜採集等級：{stats.GatheringLevel}");
        lines.Add($"實際煉丹成功率：{CharacterDevelopment.SuccessChance(a,w.Rules):P1}");
        lines.Add($"心境倍率：{growth.MindsetMultiplier:0.###}｜疲勞倍率：{growth.FatigueMultiplier:0.###}｜合計養成倍率：{growth.CombinedMultiplier:0.###}");
        if(StaminaCalculator.Status(w,a) is {} stamina)
            lines.Add($"疲勞：{Value(stamina.Fatigued)}｜休息環境：{stamina.Environment switch {RestEnvironment.HomeBed=>"住處有床",RestEnvironment.Ordinary=>"一般",_=>"露宿"}}｜體力回復／{(w.Time?.IndependentRecoveryEvents==true?GameTimeDisplay.Duration(w,1):"Tick")}：{stamina.RecoveryPerTick}");
        if(w.Time?.IndependentRecoveryEvents==true&&w.Time.RestDueSeconds.TryGetValue(a.Id,out long restDue))lines.Add($"下次休息恢復：{Math.Max(0,restDue-w.Time.DiscreteEvents!.WorldTime)}秒後");
        lines.Add("\n【時間、行動與計畫】");
        if(w.Time is {} time)
        {
            var ap=time.Budgets.SingleOrDefault(b=>b.ActorId==a.Id);
            lines.Add($"AP：{ap?.Remaining.ToString()??time.Rules.DailyActionPoints.ToString()}／{time.Rules.DailyActionPoints}｜忙碌剩餘Tick：{Math.Max(0,(ap?.BusyThroughTick??w.Clock.Tick)-w.Clock.Tick)}");
        }
        else lines.Add("AP：此情境未啟用");
        foreach(var task in w.Scheduled.Where(s=>s.Intent.ActorId==a.Id)) lines.Add($"排程：{task.Intent.Kind} → {task.Intent.TargetId}｜完成Tick：{task.DueTick}");
        foreach(var task in w.Time?.Deferred.Where(d=>d.Intent.ActorId==a.Id)??[]) lines.Add($"進行：{task.Intent.Kind}｜完成Tick：{task.DueTick}");
        foreach(var pending in w.Pending.Where(p=>p.Intent.ActorId==a.Id)) lines.Add("待提交："+pending.Intent.Kind);
        var plan=w.Plans.SingleOrDefault(p=>p.ActorId==a.Id); lines.Add("計畫："+(plan is null?"無":plan.Goal+" → "+string.Join(" → ",plan.Steps)));
        if(w.BoardBattle is {} battle && battle.Fighters.SingleOrDefault(f=>f.ActorId==a.Id) is {} fighter)
            lines.Add($"方格戰鬥：{battle.Phase}｜第{battle.Round}輪｜站位 {fighter.Side} Row {fighter.Cell.Row}, Depth {fighter.Cell.Depth}｜先攻 {fighter.Speed}｜射程 {fighter.Range}｜遠程 {Value(fighter.Ranged)}");
        if (w.LifeSkillRules is {} lifeRules && a.LifeSkills is {} life)
        {
            lines.Add("\n【生活技藝】");
            foreach (var kind in Enum.GetValues<LifeSkillKind>())
            {
                string label=kind switch {LifeSkillKind.Medicine=>"醫術",LifeSkillKind.Pharmacy=>"製藥",_=>"鍛造"};
                lines.Add($"{label}：Lv.{LifeSkillCalculator.Level(life,kind,lifeRules)}｜熟練 {LifeSkillCalculator.Experience(life,kind)}｜每級 {lifeRules.ExperiencePerLevel}");
            }
            lines.Add("普通醫療基礎恢復："+lifeRules.TreatmentHealing+"");
        }
        lines.Add("\n【目前庫存】");
        var ownLedger = w.Ledger.Where(entry => entry.To == a.Id || entry.From == a.Id).ToArray();
        var resources=w.Items.Select(i=>i.Id).Concat(ownLedger.Select(l=>l.ResourceId)).Distinct().OrderBy(id=>id,StringComparer.Ordinal);
        foreach(var id in resources) lines.Add($"{w.Items.SingleOrDefault(i=>i.Id==id)?.Name??id}：{Inventory.Balance(w,a.Id,id)}");
        var currencies = w.Currencies is null
            ? w.Items.Where(item => item.Id == "spirit-stone").Select(item => (Id: item.Id, item.Name))
            : w.Currencies.Where(currency => currency is { Enabled: true, ResourceId: not null })
                .Select(currency => (Id: currency.ResourceId!, currency.Name));
        foreach (var (id, name) in currencies)
        {
            const int recentEntries = 20;
            var entries = ownLedger.Where(entry => entry.ResourceId == id && entry.From != entry.To)
                .OrderByDescending(entry => entry.Sequence).Take(recentEntries).ToArray();
            if (entries.Length == 0) continue;
            decimal credits = entries.Where(entry => entry.To == a.Id).Sum(entry => (decimal)entry.Quantity);
            decimal debits = entries.Where(entry => entry.From == a.Id).Sum(entry => (decimal)entry.Quantity);
            lines.Add($"{name}帳務（近 {entries.Length} 筆，含預留與退款）｜入帳 {credits:0}｜出帳 {debits:0}｜變動 {credits - debits:+0;-0;0}");
        }
        if (attributeSources.Visible && w.DemoAttributes is { } attributes)
        {
            lines.Add("\n【三系屬性（Demo 候選）】");
            foreach (var group in attributes.Attributes.GroupBy(rule => rule.PrimaryAspect))
            {
                lines.Add(group.Key switch
                {
                    CultivationAspect.Spirit => "\n【性】",
                    CultivationAspect.Body => "\n【命】",
                    _ => "\n【炁】"
                });
                foreach (var rule in group)
                {
                    var value = DemoAttributeCalculator.Value(w, a, rule);
                    lines.Add($"{rule.Name}：{value.EffectiveValue:0.##}");
                    if (!attributeSources.ButtonPressed) continue;
                    lines.Add($"  起始 {value.StartingValue:0.##}｜根基 +{value.FoundationBonus:0.##}｜基礎 {value.BaseValue:0.##}");
                    foreach (var change in value.Sources)
                        lines.Add($"  {change.Source}：固定 {change.Flat:+0.##;-0.##;0}｜百分比 {change.Percent:+0.##;-0.##;0}%");
                }
            }
        }
        else if (a.MortalCultivation is null)
            lines.Add("\n精神力、靈力與性命炁屬性未在此情境啟用。");
        if (a.MortalCultivation is not null) lines.Add("\n【凡人修為】\n" + MortalCultivationPanel.Describe(w, a, showActionDiagnostics: !PlayerKnowledgeOnly));
        if (w.Time?.DemoEssence is { } essence)
        {
            var meal = DemoActiveMeal.At(w, a);
            lines.Add($"精元 {essence.Current(a)}/{essence.Maximum}｜娛樂 {a.DemoEnjoyment}/100｜修練速度 {meal?.Effect.TrainingSpeed ?? 1:P0}｜轉化倍率 {meal?.Effect.ConversionEfficiency ?? 1:P0}");
            if (meal is not null)
                lines.Add($"料理增益 {w.Items.Single(item => item.Id == meal.FoodId).Name}｜剩 {meal.Until - (w.Time?.DiscreteEvents?.WorldTime ?? 0)} 世界秒");
        }
        lines.Add("\n【普通裝備】");
        foreach (var slot in Enum.GetValues<EquipmentSlot>())
        {
            string name = slot switch
            {
                EquipmentSlot.Head => "頭部",
                EquipmentSlot.UpperBody => "上身",
                EquipmentSlot.LowerBody => "下身",
                EquipmentSlot.Footwear => "鞋履",
                EquipmentSlot.MainHand => "主手",
                EquipmentSlot.OffHand => "副手",
                EquipmentSlot.AccessoryOne => "飾品 1",
                EquipmentSlot.AccessoryTwo => "飾品 2",
                _ => throw new ArgumentOutOfRangeException(nameof(slot))
            };
            string? id = EquipmentSlots.Equipped(a, slot);
            bool locked = slot == EquipmentSlot.OffHand && w.LifeSystem is { } equipmentRuntime &&
                EquipmentSlots.OffHandLocked(a, equipmentRuntime);
            lines.Add(locked ? $"{name}：雙手武器占用" : id is null ? $"{name}：空" :
                $"{name}：{w.Items.SingleOrDefault(item => item.Id == id)?.Name ?? id}｜{EquipmentCondition.Description(w, id)}");
        }
        string output=string.Join("\n",lines); if(details.Text!=output) details.Text=output;
    }
}
