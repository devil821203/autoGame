using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class LifeSkillPanel : VBoxContainer
{
    public Func<WorldState> ReadWorld { get; set; } = null!;
    public bool CookingOnly { get; init; }
    public event Action<ActionIntent>? Requested;
    public event Action<string, string, bool>? EquipmentProtectionChanged;
    public event Action<string, int, string?>? MedicineShortcutChanged;
    private Label info=null!,status=null!;
    private OptionButton patients=null!,recipes=null!,equipment=null!, gradedOintments=null!;
    private Button exceptionalOintment = null!;
    private Button useGradedOintment = null!;
    private Button qiTonic = null!;
    private Button spiritTonic = null!;
    private Button equipmentLock = null!;
    private OptionButton replacementSlots = null!;
    private Button replaceEquipment = null!;
    private readonly List<(string Item, EquipmentSwap Swap)> equipmentReplacements = [];
    private FoldableContainer shortcutFold = null!;
    private VBoxContainer shortcutRows = null!;
    private readonly List<(OptionButton Pick, Button Use, List<string> ItemIds)> shortcuts = [];
    private readonly List<string> patientIds=[],recipeIds=[],gearIds=[],ointmentIds=[];
    private readonly List<string> pouchItemIds = [];
    private HFlowContainer pouchControls = null!;
    private Label pouchCapacity = null!;
    private OptionButton pouchItems = null!;
    private Button pouchDeposit = null!, pouchWithdrawal = null!;
    private readonly List<(Button Button,ActionKind Kind)> controls=[];
    private OptionButton foods = null!;
    private Button eatFood = null!;
    private readonly List<string> foodIds = [];
    public string DisplayText=>info.Text+"\n"+status.Text;
    public override void _Ready()
    {
        if (CookingOnly)
        {
            info = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
            AddChild(info);
            var cookingRow = new HFlowContainer();
            AddChild(cookingRow);
            recipes = new OptionButton();
            cookingRow.AddChild(recipes);
            Add(cookingRow, "製作選中料理", ActionKind.CraftLifeItem);
            var meals = new HFlowContainer();
            AddChild(meals);
            foods = new OptionButton();
            meals.AddChild(foods);
            eatFood = new Button { Text = "食用" };
            meals.AddChild(eatFood);
            eatFood.Pressed += () => Command(ActionKind.EatFood, foodIds[foods.Selected]);
            status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
            AddChild(status);
            recipes.ItemSelected += _ => Refresh(ReadWorld());
            foods.ItemSelected += _ => Refresh(ReadWorld());
            return;
        }
        AddChild(new Label {Text="醫術／製藥／鍛造｜先建立「生活技能測試」；玩家僅操作本人。普通製作不耗靈力。"});
        info=new Label {AutowrapMode=TextServer.AutowrapMode.WordSmart};AddChild(info);
        var medical=new HFlowContainer();AddChild(medical);patients=new OptionButton();medical.AddChild(patients);
        Add(medical,"藥草治療",ActionKind.MedicalTreatment);Add(medical,"重傷療程",ActionKind.TreatSevereInjury);
        var production=new HFlowContainer();AddChild(production);recipes=new OptionButton();production.AddChild(recipes);Add(production,"製作選中配方",ActionKind.CraftLifeItem);
        pouchControls = new HFlowContainer { Name = "StoragePouch", Visible = false };
        AddChild(pouchControls);
        pouchCapacity = new Label();
        pouchItems = new OptionButton { Name = "PouchItems" };
        pouchDeposit = new Button { Name = "PouchDeposit", Text = "放入儲物袋" };
        pouchWithdrawal = new Button { Name = "PouchWithdrawal", Text = "取出物品" };
        pouchControls.AddChild(pouchCapacity);
        pouchControls.AddChild(pouchItems);
        pouchControls.AddChild(pouchDeposit);
        pouchControls.AddChild(pouchWithdrawal);
        pouchItems.ItemSelected += _ => RefreshPouch(ReadWorld());
        pouchDeposit.Pressed += () => MovePouchItem(ActionKind.StoreInPouch);
        pouchWithdrawal.Pressed += () => MovePouchItem(ActionKind.TakeFromPouch);
        var medicines=new HFlowContainer();AddChild(medicines);Add(medicines,"使用藥膏（非戰鬥）",ActionKind.UseMedicine);
        var powder=new Button {Text="使用止血散（非戰鬥）"};medicines.AddChild(powder);powder.Pressed+=()=>Command(ActionKind.UseMedicine,"bleeding-powder");
        exceptionalOintment = new Button { Visible = false };
        medicines.AddChild(exceptionalOintment);
        exceptionalOintment.Pressed += () =>
        {
            if (ReadWorld().LifeSystem?.ExceptionalOintment is { } medicine) Command(ActionKind.UseMedicine, medicine.ItemId);
        };
        gradedOintments = new OptionButton { Name = "GradedOintments", Visible = false };
        medicines.AddChild(gradedOintments);
        useGradedOintment = new Button { Name = "UseGradedOintment", Text = "使用所選藥膏", Visible = false };
        medicines.AddChild(useGradedOintment);
        useGradedOintment.Pressed += () =>
        {
            if (SelectedOintment() is { } id) Command(ActionKind.UseMedicine, id);
        };
        gradedOintments.ItemSelected += _ => Refresh(ReadWorld());
        qiTonic = new Button { Name = "UseTrueQiTonic", Visible = false };
        medicines.AddChild(qiTonic);
        qiTonic.Pressed += () =>
        {
            if (ReadWorld().LifeSystem?.TrueQiTonic is { } medicine) Command(ActionKind.UseMedicine, medicine.ItemId);
        };
        spiritTonic = new Button { Name = "UseSpiritTonic", Visible = false };
        medicines.AddChild(spiritTonic);
        spiritTonic.Pressed += () =>
        {
            if (ReadWorld().LifeSystem?.SpiritTonic is { } medicine) Command(ActionKind.UseMedicine, medicine.ItemId);
        };
        Add(medicines,"戰鬥使用止血散（取代本輪攻擊）",ActionKind.UseCombatMedicine);
        shortcutFold = new FoldableContainer { Title = "藥物快捷格", Folded = true, Visible = false };
        shortcutRows = new VBoxContainer();
        AddChild(shortcutFold);
        shortcutFold.AddChild(shortcutRows);
        var gear=new HFlowContainer();AddChild(gear);equipment=new OptionButton();gear.AddChild(equipment);Add(gear,"穿戴",ActionKind.EquipCraftedItem);Add(gear,"卸下",ActionKind.UnequipCraftedItem);
        equipmentLock = new Button { Name = "EquipmentProtection" };
        gear.AddChild(equipmentLock);
        equipmentLock.Pressed += () =>
        {
            if (equipment.Selected < 0 || equipment.Selected >= gearIds.Count) return;
            var world = ReadWorld();
            var actor = world.Characters.Single(item => item.Id == world.ControlledCharacterId);
            string id = gearIds[equipment.Selected];
            EquipmentProtectionChanged?.Invoke(actor.Id, id, !EquipmentProtection.IsProtected(actor, id));
        };
        replacementSlots = new OptionButton { Name = "EquipmentReplacementSlots", Visible = false };
        replaceEquipment = new Button { Name = "ReplaceEquipment", Text = "確認更換", Visible = false };
        gear.AddChild(replacementSlots);
        gear.AddChild(replaceEquipment);
        replacementSlots.ItemSelected += _ => RefreshReplacementButton(ReadWorld());
        replaceEquipment.Pressed += () =>
        {
            int selection = replacementSlots.Selected;
            if (selection < 0 || selection >= equipmentReplacements.Count) return;
            var (item, swap) = equipmentReplacements[selection];
            Requested?.Invoke(Intent(ReadWorld(), ActionKind.EquipCraftedItem, item) with { EquipmentSwap = swap });
        };
        status=new Label {AutowrapMode=TextServer.AutowrapMode.WordSmart};AddChild(status);
        patients.ItemSelected+=_=>Refresh(ReadWorld());recipes.ItemSelected+=_=>Refresh(ReadWorld());equipment.ItemSelected+=_=>Refresh(ReadWorld());
    }
    private void Add(Container row,string name,ActionKind kind)
    {
        var b=new Button {Text=name};row.AddChild(b);controls.Add((b,kind));b.Pressed+=()=>Command(kind);
    }
    private ActionIntent Intent(WorldState w,ActionKind kind,string? item=null)
    {
        string target=kind is ActionKind.MedicalTreatment or ActionKind.TreatSevereInjury&&patients.Selected>=0&&patients.Selected<patientIds.Count?patientIds[patients.Selected]:w.ControlledCharacterId;
        string resource=item??(kind switch {ActionKind.MedicalTreatment=>"herb",ActionKind.TreatSevereInjury=>"severe-injury",ActionKind.CraftLifeItem=>recipes.Selected>=0&&recipes.Selected<recipeIds.Count?recipeIds[recipes.Selected]:"",
            ActionKind.UseMedicine=>"ointment",ActionKind.UseCombatMedicine=>"bleeding-powder",_=>equipment.Selected>=0&&equipment.Selected<gearIds.Count?gearIds[equipment.Selected]:""});
        return new("ui-life:"+w.NextSequence,w.ControlledCharacterId,target,resource,1,0,DecisionSource.Player,kind);
    }
    public void Command(ActionKind kind,string? item=null)=>Requested?.Invoke(Intent(ReadWorld(),kind,item));
    private string? SelectedPouchItem() => pouchItems.Selected >= 0 && pouchItems.Selected < pouchItemIds.Count
        ? pouchItemIds[pouchItems.Selected] : null;

    private void MovePouchItem(ActionKind kind)
    {
        if (SelectedPouchItem() is { } item) Command(kind, item);
    }

    private void RefreshPouch(WorldState world)
    {
        string owner = world.ControlledCharacterId;
        pouchControls.Visible = world.HexMap?.DemoStoragePouch is { } setup &&
            Inventory.Balance(world, owner, setup.ItemId) > 0;
        if (!pouchControls.Visible || world.HexMap?.DemoStoragePouch is not { } rules) return;
        string account = DemoStoragePouchRules.Account(owner);
        pouchCapacity.Text = $"儲物袋 {DemoStoragePouchActions.Stored(world, owner)}／{rules.Capacity}";
        Bind(pouchItems, pouchItemIds, rules.AllowedItems.Select(item =>
        {
            long carried = Inventory.Balance(world, owner, item);
            long stored = Inventory.Balance(world, account, item);
            return (item, $"{world.Items.Single(definition => definition.Id == item).Name}｜身上 {carried}／袋內 {stored}");
        }));
        foreach (var (button, kind) in new[] { (pouchDeposit, ActionKind.StoreInPouch), (pouchWithdrawal, ActionKind.TakeFromPouch) })
        {
            string? error = SelectedPouchItem() is { } item ? ActionValidator.Validate(world, Intent(world, kind, item)) : "請選擇物品。";
            button.Disabled = error is not null;
            button.TooltipText = error ?? "每次移動一件物品，總負重維持原上限。";
        }
    }
    private string? SelectedOintment() => gradedOintments.Selected >= 0 && gradedOintments.Selected < ointmentIds.Count
        ? ointmentIds[gradedOintments.Selected] : null;
    public void SelectRecipe(string id){int n=recipeIds.IndexOf(id);if(n>=0)recipes.Select(n);}
    public void SelectEquipment(string id){int n=gearIds.IndexOf(id);if(n>=0)equipment.Select(n);}
    private static void Bind(OptionButton box,List<string> ids,IEnumerable<(string Id,string Name)> entries)
    {
        var next=entries.ToArray();string? selected=box.Selected>=0&&box.Selected<ids.Count?ids[box.Selected]:null;
        if(ids.SequenceEqual(next.Select(e=>e.Id))){for(int row=0;row<next.Length;row++)box.SetItemText(row,next[row].Name);return;}
        ids.Clear();box.Clear();foreach(var e in next){ids.Add(e.Id);box.AddItem(e.Name);}int n=selected is null?-1:ids.IndexOf(selected);if(n>=0)box.Select(n);
    }
    public void Refresh(WorldState w)
    {
        if(info is null)return;
        if (CookingOnly)
        {
            RefreshCooking(w);
            return;
        }
        if(w.LifeSystem is not {} life){info.Text="此情境尚未啟用生活技能，請建立生活技能測試。";foreach(var c in controls)c.Button.Disabled=true;exceptionalOintment.Hide();gradedOintments.Hide();useGradedOintment.Hide();qiTonic.Hide();spiritTonic.Hide();equipmentLock.Hide();replacementSlots.Hide();replaceEquipment.Hide();shortcutFold.Hide();pouchControls.Hide();return;}
        var a=w.Characters.Single(c=>c.Id==w.ControlledCharacterId);var s=a.LifeSkills??new();var r=w.LifeSkillRules!;
        RefreshPouch(w);
        RefreshTonic(qiTonic, life.TrueQiTonic, "真元");
        RefreshTonic(spiritTonic, life.SpiritTonic, "神元");
        RefreshMedicineShortcuts(w, life, a);

        void RefreshTonic(Button button, ResourceMedicine? tonic, string resource)
        {
            button.Visible = tonic is not null;
            if (tonic is null) return;
            string name = w.Items.Single(item => item.Id == tonic.ItemId).Name;
            button.Text = $"飲用{name}（{Inventory.Balance(w, a.Id, tonic.ItemId)}）";
            string? error = ActionValidator.Validate(w, Intent(w, ActionKind.UseMedicine, tonic.ItemId));
            button.Disabled = error is not null;
            button.TooltipText = error ?? $"在非戰鬥中最多回復 {tonic.Amount} {resource}。";
        }
        gradedOintments.Visible = useGradedOintment.Visible = life.GradedOintments is { Length: > 0 };
        if (life.GradedOintments is { } grades)
        {
            Bind(gradedOintments, ointmentIds, grades.Select(item => (item.ItemId,
                $"{w.Items.Single(definition => definition.Id == item.ItemId).Name}（{Inventory.Balance(w, a.Id, item.ItemId)}）")));
            var chosen = grades.SingleOrDefault(item => item.ItemId == SelectedOintment());
            string? error = chosen is null ? "請選擇一種藥膏。" : ActionValidator.Validate(w, Intent(w, ActionKind.UseMedicine, chosen.ItemId));
            useGradedOintment.Disabled = error is not null;
            useGradedOintment.TooltipText = error ?? $"在非戰鬥中最多恢復 {chosen!.HealthRestored} 氣血。";
        }
        exceptionalOintment.Visible = life.ExceptionalOintment is not null;
        if (life.ExceptionalOintment is { } medicine)
        {
            string name = w.Items.Single(item => item.Id == medicine.ItemId).Name;
            exceptionalOintment.Text = $"使用{name}（{Inventory.Balance(w, a.Id, medicine.ItemId)}）";
            string? error = ActionValidator.Validate(w, Intent(w, ActionKind.UseMedicine, medicine.ItemId));
            exceptionalOintment.Disabled = error is not null;
            exceptionalOintment.TooltipText = error ?? $"在非戰鬥中最多恢復 {medicine.HealthRestored} 氣血。";
        }
        info.Text=$"煉丹：{(w.AlchemyEnabled?"啟用":"停用")}｜{a.Name}｜生命{a.Health}｜重傷{(a.SeverelyInjured?"是":"否")}｜醫術Lv.{LifeSkillCalculator.Level(s,LifeSkillKind.Medicine,r)}／製藥Lv.{LifeSkillCalculator.Level(s,LifeSkillKind.Pharmacy,r)}／鍛造Lv.{LifeSkillCalculator.Level(s,LifeSkillKind.Smithing,r)}\n"+
            string.Join("｜",new[]{"herb","ointment","bleeding-powder","iron-material","beast-hide"}.Select(id=>$"{w.Items.Single(i=>i.Id==id).Name} {Inventory.Balance(w,a.Id,id)}"));
        if (a.DemoInjuries is { Count: > 0 } injuries && life.InjuryRules is { } injuryRules)
            info.Text += "\n" + string.Join("｜", injuries.Select(injury =>
            {
                string location = injury.Kind switch { DemoInjuryKind.Body => "體魄", DemoInjuryKind.Meridians => "經脈", _ => "心神" };
                var grade = injuryRules.Grades.Single(rule => rule.Severity == injury.Severity);
                string recovery = injury.NeedsTreatment ? "需治療" : $"休養剩 {injury.RemainingRestTicks} 刻";
                return $"{location} {grade.Name}（{recovery}）";
            }));
        Bind(patients,patientIds,new[]{a}.Concat(w.Characters.Where(c=>c.Id!=a.Id&&c.RegionId==a.RegionId&&c.DemoLocationId==a.DemoLocationId&&c.HexPosition==a.HexPosition)).Select(c=>(c.Id,c.Name)));
        Bind(recipes,recipeIds,life.Recipes.Select(d=>(d.Id,$"{w.Items.Single(i=>i.Id==d.Output).Name}／{GameTimeDisplay.Duration(w,d.Ticks)}／{string.Join("、",d.Inputs.Select(p=>$"{p.Key}×{p.Value}"))}")));
        Bind(equipment,gearIds,life.Equipment.Where(g=>Inventory.Balance(w,a.Id,g.Id)==1).Select(g=>(g.Id,
            $"{w.Items.Single(i=>i.Id==g.Id).Name} 攻+{g.Attack}防+{g.Defense}｜{EquipmentCondition.Description(w,g.Id)}" +
            (EquipmentProtection.IsProtected(a, g.Id) ? "｜已鎖定" : ""))));
        equipmentLock.Visible = equipment.Selected >= 0 && equipment.Selected < gearIds.Count;
        equipmentLock.Text = equipmentLock.Visible && EquipmentProtection.IsProtected(a, gearIds[equipment.Selected])
            ? "解除鎖定" : "鎖定裝備";
        foreach(var c in controls){string? error=ActionValidator.Validate(w,Intent(w,c.Kind));c.Button.Disabled=error is not null;c.Button.TooltipText=error??"可提交，材料與AP於開始時驗證";}
        RefreshEquipmentReplacements(w, life, a);
        status.Text="工作："+string.Join("；",life.Work.Where(t=>t.Intent.ActorId==a.Id).Select(t=>$"{t.Intent.Kind} 剩"+(t.DueAtSeconds is {} due?$"{Math.Max(0,due-w.Time!.DiscreteEvents!.WorldTime)}秒":GameTimeDisplay.Duration(w,t.DueTick-w.Clock.Tick))))+"\n藥效："+
            string.Join("；",life.Effects.Where(e=>e.ActorId==a.Id).Select(e=>$"下次回復{e.NextHealing(r)}，剩{e.Remaining}次（{(e.NextAtSeconds is {} next?$"下次還有{Math.Max(0,next-w.Time!.DiscreteEvents!.WorldTime)}秒":e.BattleId is null?GameTimeDisplay.Duration(w,1):"戰鬥輪末")}）"));
    }

    private void RefreshCooking(WorldState world)
    {
        var player = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
        var rules = world.Time?.DemoEssence;
        info.Text = rules is null ? "此世界尚未啟用精元與仙廚。" :
            $"仙廚熟練 {player.LifeSkills?.CookingExperience ?? 0}｜精元 {rules.Current(player)}/{rules.Maximum}｜娛樂 {player.DemoEnjoyment}/100";
        Bind(recipes, recipeIds, (world.LifeSystem?.Recipes ?? []).Where(recipe => recipe.Skill == LifeSkillKind.Cooking)
            .Select(recipe => (recipe.Id, $"{NameOf(recipe.Output)}／{GameTimeDisplay.Duration(world, recipe.Ticks)}／" +
                string.Join("、", recipe.Inputs.Select(input => $"{NameOf(input.Key)}×{input.Value}")))));
        Bind(foods, foodIds, (rules?.Food ?? []).Where(food => Inventory.Balance(world, player.Id, food.Key) > 0)
            .Select(food => (food.Key, $"{NameOf(food.Key)} ×{Inventory.Balance(world, player.Id, food.Key)}｜精元 +{food.Value}" +
                (rules!.Effects.GetValueOrDefault(food.Key) is { } effect
                    ? $"｜娛樂 +{effect.Enjoyment}｜修練速度 {effect.TrainingSpeed:P0}，持續 {effect.Seconds / 3600m:0.##} 小時" : ""))));
        string? foodError = foods.Selected < 0 ? "背包沒有可選食物。" :
            ActionValidator.Validate(world, Intent(world, ActionKind.EatFood, foodIds[foods.Selected]));
        foods.Visible = eatFood.Visible = foods.ItemCount > 0;
        eatFood.Disabled = foodError is not null;
        eatFood.TooltipText = foodError ?? "消耗一份食物。";
        var craft = controls.Single();
        string? recipeError = ActionValidator.Validate(world, Intent(world, craft.Kind));
        craft.Button.Disabled = recipeError is not null;
        craft.Button.TooltipText = recipeError ?? "依配方消耗材料與遊戲時間。";
        var selectedRecipe = recipes.Selected < 0 ? null : world.LifeSystem?.Recipes
            .SingleOrDefault(recipe => recipe.Id == recipeIds[recipes.Selected]);
        var availableEffects = selectedRecipe is null || rules is null ? [] :
            (selectedRecipe.CookingGrades?.Select(grade => grade.ItemId) ?? []).Prepend(selectedRecipe.Output)
                .Select(id => rules.Effects.TryGetValue(id, out var effect)
                    ? $"{NameOf(id)}｜精元 +{rules.Food[id]}｜娛樂 +{effect.Enjoyment}｜修練速度 {effect.TrainingSpeed:P0}，{effect.Seconds / 3600m:0.##} 小時"
                    : "").Where(text => text.Length > 0).ToArray();
        string effectStatus = DemoActiveMeal.At(world, player) is { } active
            ? $"目前料理效果 {NameOf(active.FoodId)}｜剩 {active.Until - (world.Time?.DiscreteEvents?.WorldTime ?? 0)} 世界秒"
            : "目前沒有生效的料理效果。";
        status.Text = string.Join("\n", availableEffects.Append(effectStatus)
            .Append(foods.Visible ? "" : "背包沒有可食用的物品。"));

        string NameOf(string id) => world.Items.Single(item => item.Id == id).Name;
    }

    private void RefreshEquipmentReplacements(WorldState world, LifeSystemState life, CharacterState actor)
    {
        int previous = replacementSlots.Selected;
        equipmentReplacements.Clear();
        replacementSlots.Clear();
        string item = Intent(world, ActionKind.EquipCraftedItem).ResourceId;
        if (life.EnableEquipmentSwap && !EquipmentSlots.Contains(actor, item) &&
            life.Equipment.SingleOrDefault(gear => gear.Id == item) is { } gear)
        {
            string? linked = EquipmentSlots.ConflictingHand(actor, gear, life) is { } hand ? EquipmentSlots.Equipped(actor, hand) : null;
            foreach (var slot in EquipmentSlots.Destinations(gear.Slot))
            {
                string? current = EquipmentSlots.Equipped(actor, slot);
                if (current is null && linked is null) continue;
                equipmentReplacements.Add((item, new(slot, current, linked)));
                string removed = string.Join("、", new[] { current, linked }.OfType<string>()
                    .Select(id => world.Items.Single(definition => definition.Id == id).Name));
                replacementSlots.AddItem($"{SlotName(slot)}｜卸下 {removed}");
            }
        }
        replacementSlots.Visible = replaceEquipment.Visible = equipmentReplacements.Count != 0;
        if (equipmentReplacements.Count == 0) return;
        replacementSlots.Select(Math.Clamp(previous, 0, equipmentReplacements.Count - 1));
        RefreshReplacementButton(world);

        static string SlotName(EquipmentSlot slot) => slot switch
        {
            EquipmentSlot.Head => "頭部", EquipmentSlot.UpperBody => "上身", EquipmentSlot.LowerBody => "下身",
            EquipmentSlot.Footwear => "鞋履", EquipmentSlot.MainHand => "主手", EquipmentSlot.OffHand => "副手",
            EquipmentSlot.AccessoryOne => "飾品 1", EquipmentSlot.AccessoryTwo => "飾品 2", _ => slot.ToString()
        };
    }

    private void RefreshReplacementButton(WorldState world)
    {
        int selection = replacementSlots.Selected;
        if (selection < 0 || selection >= equipmentReplacements.Count) return;
        var (item, swap) = equipmentReplacements[selection];
        string? error = ActionValidator.Validate(world, Intent(world, ActionKind.EquipCraftedItem, item) with { EquipmentSwap = swap });
        replaceEquipment.Disabled = error is not null;
        replaceEquipment.TooltipText = error ?? "更換後，卸下的裝備仍會留在背包。";
    }

    private void RefreshMedicineShortcuts(WorldState world, LifeSystemState life, CharacterState actor)
    {
        shortcutFold.Visible = life.MedicineShortcutSlots > 0 && actor.LifeSkills is not null;
        if (!shortcutFold.Visible) return;
        if (shortcuts.Count != life.MedicineShortcutSlots)
        {
            foreach (var child in shortcutRows.GetChildren())
            {
                shortcutRows.RemoveChild(child);
                child.QueueFree();
            }
            shortcuts.Clear();
            for (int slot = 1; slot <= life.MedicineShortcutSlots; slot++)
            {
                int position = slot;
                var row = new HFlowContainer();
                shortcutRows.AddChild(row);
                row.AddChild(new Label { Text = $"快捷格 {position}" });
                var pick = new OptionButton { Name = "MedicineShortcutPick" + position };
                var use = new Button { Name = "MedicineShortcutUse" + position, Text = "使用" };
                var ids = new List<string>();
                row.AddChild(pick);
                row.AddChild(use);
                shortcuts.Add((pick, use, ids));
                pick.ItemSelected += selected =>
                {
                    string? itemId = selected > 0 ? ids[(int)selected] : null;
                    MedicineShortcutChanged?.Invoke(ReadWorld().ControlledCharacterId, position, itemId);
                };
                use.Pressed += () =>
                {
                    var current = ReadWorld();
                    var owner = current.Characters.Single(person => person.Id == current.ControlledCharacterId);
                    if (owner.MedicineShortcuts?.GetValueOrDefault(position) is { } itemId)
                        Requested?.Invoke(Intent(current, ActionKind.UseMedicine, itemId));
                };
            }
        }

        var known = actor.MedicineShortcuts?.Values.ToHashSet(StringComparer.Ordinal) ?? [];
        var items = world.Items.Where(item => life.SupportsMedicine(item.Id))
            .Select(item => (Item: item, Held: Inventory.Balance(world, actor.Id, item.Id)))
            .Where(entry => entry.Held > 0 || known.Contains(entry.Item.Id))
            .Select(entry => (entry.Item.Id, $"{entry.Item.Name}（{entry.Held}）")).Prepend(("", "未設定")).ToArray();
        for (int row = 0; row < shortcuts.Count; row++)
        {
            var (pick, use, ids) = shortcuts[row];
            string? itemId = actor.MedicineShortcuts?.GetValueOrDefault(row + 1);
            Bind(pick, ids, items);
            pick.Select(itemId is null ? 0 : ids.IndexOf(itemId));
            pick.Disabled = !BoardTechniques.CanReconfigure(world, actor.Id);
            string? error = itemId is null ? "先選擇持有的藥物" : ActionValidator.Validate(world, Intent(world, ActionKind.UseMedicine, itemId));
            use.TooltipText = error ?? "使用一份已配置藥物";
            use.Disabled = error is not null;
        }
    }
}
