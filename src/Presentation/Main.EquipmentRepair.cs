using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private HFlowContainer repairRow=null!;
    private OptionButton repairEquipment=null!,repairProviders=null!;
    private Label repairSummary=null!;
    private Button repairSubmit=null!;
    private string[] repairIds=[],repairProviderIds=[];
    private void CreateRepairControls(VBoxContainer panel)
    {
        repairRow=new();panel.AddChild(repairRow);repairRow.AddChild(new Label{Text="R8裝備修理"});
        repairEquipment=new();repairProviders=new();repairRow.AddChild(repairEquipment);repairRow.AddChild(repairProviders);
        repairSubmit=AddButton(repairRow,"送修（自修／委託）",()=>{
            var w = engine.Snapshot();
            var intent = SelectedRepair(w);
            if (intent is null || ActionValidator.Validate(w, intent) is not null)
            {
                RefreshRepair(w);
                notice.Text = repairSubmit.TooltipText;
                return;
            }
            SubmitTracked(intent);
        });
        repairSummary=new(){AutowrapMode=TextServer.AutowrapMode.WordSmart};panel.AddChild(repairSummary);
        repairEquipment.ItemSelected += _ => RefreshRepairEligibility(engine.Snapshot());
        repairProviders.ItemSelected += _ => RefreshRepairEligibility(engine.Snapshot());
    }

    private ActionIntent? SelectedRepair(WorldState world)
    {
        int equipment = repairEquipment.Selected;
        int provider = repairProviders.Selected;
        if (world.Time?.EquipmentRepair is null || equipment < 0 || equipment >= repairIds.Length ||
            provider < 0 || provider >= repairProviderIds.Length) return null;
        return new($"player-repair:{world.NextSequence}", world.ControlledCharacterId, repairProviderIds[provider],
            repairIds[equipment], 1, 0, DecisionSource.Player, ActionKind.RepairEquipment);
    }

    private void RefreshRepairEligibility(WorldState world)
    {
        var intent = SelectedRepair(world);
        var reason = intent is null ? "請選擇裝備與修理者。" : ActionValidator.Validate(world, intent);
        repairSubmit.Disabled = reason is not null;
        repairSubmit.TooltipText = reason switch
        {
            null => "",
            "Own an unequipped, unlocked equipment instance first" => "請先卸下裝備，或等待裝備解鎖。",
            "Equipment already at maximum durability" => "裝備耐久已滿。",
            "Missing repair material or fee" => "修理材料或費用不足。",
            "Repair participant busy" => "送修者或修理者正忙碌。",
            "Repair requires a same-location smith" => "委託修理需要同地的鍛造師。",
            "Repair participants unavailable" => "送修者或修理者目前無法修理。",
            "請選擇裝備與修理者。" => reason,
            _ => "目前無法送修，請確認裝備和修理者的狀態。"
        };
    }

    private static void UpdateRepairOptions(OptionButton options, ref string[] current, string[] next, Func<string, string> label)
    {
        if (current.SequenceEqual(next)) return;
        int index = options.Selected;
        string? selected = index >= 0 && index < current.Length ? current[index] : null;
        bool firstPopulation = current.Length == 0;
        options.Clear();
        foreach (string id in next) options.AddItem(label(id));
        current = next;
        options.Select(selected is not null ? Array.IndexOf(next, selected) : firstPopulation && next.Length > 0 ? 0 : -1);
    }
    private void CreateRepairWorld()
    {
        try{
            var w=EquipmentRepairScenario.Create(playerName.Text);engine=new(w);pump=new(engine,TimeSpan.FromMilliseconds(250),autonomous:true);paused=true;
            developer.ResetHistory();actors.Clear();foreach(var a in w.Characters)actors.AddItem(a.Name);Render();
            notice.Text="R8獨立情境：測試裝備附可追溯歷史磨損；選裝備及自修／鍛造師後送修。材料與費用來自本人庫存。";
        }catch(Exception e){notice.Text="R8建立失敗："+e.Message;}
    }
    private void RefreshRepair(WorldState w)
    {
        var state=w.Time?.EquipmentRepair;repairRow.Visible=repairSummary.Visible=state is not null;
        if(state is null)
        {
            repairEquipment.Clear();
            repairProviders.Clear();
            repairIds = repairProviderIds = [];
            RefreshRepairEligibility(w);
            return;
        }
        string owner=w.ControlledCharacterId;
        string[] ids=w.EquipmentDurability!.LegacyWeapons.Select(g=>g.Id).Concat(w.LifeSystem!.Equipment.Select(g=>g.Id)).Where(id=>Inventory.Balance(w,owner,id)==1).Order(StringComparer.Ordinal).ToArray();
        UpdateRepairOptions(repairEquipment, ref repairIds, ids, id => id);
        for(int n=0;n<ids.Length;n++)repairEquipment.SetItemText(n,w.Items.Single(i=>i.Id==ids[n]).Name+" "+EquipmentCondition.Description(w,ids[n]));
        var player=w.Characters.Single(a=>a.Id==owner);
        bool restricted=journal.PlayerKnowledgeOnly;
        string[] providers=w.Characters.Where(a=>a.Id==owner||a.TestProfession==TestProfession.Smith &&
            (!restricted || EquipmentRepairActions.SameLocation(player,a))).Select(a=>a.Id).ToArray();
        UpdateRepairOptions(repairProviders, ref repairProviderIds, providers,
            id => w.Characters.Single(a=>a.Id==id).Name+(id==owner?"（自修）":"（鍛造師，須同地）"));
        RefreshRepairEligibility(w);
        var work=state.Work.Where(t=>!restricted || t.Intent.ActorId==owner || t.Intent.TargetId==owner);
        var receipts=state.Receipts.Where(t=>!restricted || t.OwnerId==owner || t.WorkerId==owner).ToArray();
        var r=state.Rules;repairSummary.Text=$"修理{r.DurationMinutes}分鐘／{r.ActionPoints}AP，恢復{r.RestoredDurability}耐久；武器{r.MaterialQuantity}鐵料、防具{r.MaterialQuantity}獸皮，委託另付{r.ServiceFee}錢財。須先卸下裝備。\n"+
            string.Join("\n",work.Select(t=>$"修理中：{t.Intent.ActorId}／{t.Intent.ResourceId}，完成時間{t.DueAt}秒"))+$"\n完成修理{receipts.Count(t=>t.Completed)}次；中斷{receipts.Count(t=>!t.Completed)}次。";
    }
    private void RepairSmokeTest()
    {
        try{
            CreateRepairWorld();if(engine.Snapshot().Time?.EquipmentRepair is null)throw new Exception(notice.Text);
            var w=engine.Snapshot();string id=w.EquipmentDurability!.LegacyWeapons.First(g=>Inventory.Balance(w,w.ControlledCharacterId,g.Id)==1).Id;
            int before=EquipmentCondition.Remaining(w,id)!.Value;
            repairEquipment.Select(Array.IndexOf(repairIds,id));repairProviders.Select(Array.IndexOf(repairProviderIds,w.ControlledCharacterId));repairSubmit.EmitSignal(Button.SignalName.Pressed);
            if(EquipmentCondition.Remaining(engine.Snapshot(),id)!=Math.Min(w.EquipmentDurability.Rules.Maximum,before+w.Time!.EquipmentRepair!.Rules.RestoredDurability))throw new Exception(notice.Text);
            Render();
            var display=engine.Snapshot();
            var player=display.Characters.Single(a=>a.Id==display.ControlledCharacterId);
            int other=display.Characters.FindIndex(a=>a.Id!=player.Id && a.MonsterKind==MonsterKind.None);
            var smith=display.Characters[other] with {TestProfession=TestProfession.Smith, RegionId=player.RegionId,
                DemoLocationId=player.DemoLocationId, HexPosition=player.HexPosition};
            display.Characters[other]=smith;
            RefreshRepair(display);
            if(!repairProviderIds.Contains(smith.Id))throw new Exception("在場鍛造師未出現");
            repairProviders.Select(Array.IndexOf(repairProviderIds, smith.Id));
            RefreshRepair(display);
            if (SelectedRepair(display)?.TargetId != smith.Id)
                throw new InvalidOperationException("Refreshing repair lost the selected local smith");
            var equipped = display.Characters.IndexOf(player);
            display.Characters[equipped] = player with { EquippedWeaponId = id };
            repairProviders.Select(Array.IndexOf(repairProviderIds, player.Id));
            RefreshRepair(display);
            if (!repairSubmit.Disabled || repairSubmit.TooltipText != "請先卸下裝備，或等待裝備解鎖。")
                throw new InvalidOperationException($"Equipped gear was not blocked with the expected reason: {repairSubmit.TooltipText}");
            display.Characters[equipped] = player;
            repairProviders.Select(Array.IndexOf(repairProviderIds, smith.Id));
            display.Characters[other]=smith with {RegionId="remote-repair-fixture"};
            var receipts=display.Time!.EquipmentRepair!.Receipts;
            receipts.Add(receipts.Last() with {OwnerId=smith.Id, WorkerId=smith.Id, Completed=false});
            RefreshRepair(display);
            if(repairProviderIds.Contains(smith.Id)==journal.PlayerKnowledgeOnly ||
                !repairSummary.Text.Contains(journal.PlayerKnowledgeOnly?"中斷0次":"中斷1次"))
                throw new Exception("異地鍛造師或第三方回條範圍錯誤");
            if (!repairSubmit.Disabled || journal.PlayerKnowledgeOnly && repairProviders.Selected != -1)
                throw new InvalidOperationException("Remote smith silently redirected or enabled the request");
            GD.Print("EQUIPMENT_REPAIR_SELECTION_PASS preserved=true equipped_blocked=true unavailable_blocked=true");
            GD.Print($"EQUIPMENT_REPAIR_UI_SMOKE_PASS playerKnowledgeOnly={journal.PlayerKnowledgeOnly}: paid repair, local smith, third-party receipts");GetTree().Quit();
        }catch(Exception e){GD.PrintErr("EQUIPMENT_REPAIR_UI_SMOKE_FAIL: "+e);GetTree().Quit(1);}
    }
}
