using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;
namespace Cultivation.Presentation;
public partial class Main
{
    private void LifeSkillsSmokeTest()
    {
        try
        {
            CreateLifeSkillWorld();var w=engine.Snapshot();w.PlayerAutoSchedule=false;w.LifeSystem!.EnableEquipmentSwap=true;engine=new(w);Render();
            if(w.LifeSystem is null||!lifeSkills.DisplayText.Contains("製藥Lv.0"))throw new InvalidOperationException("Life scenario missing");
            long initialOintment=Inventory.Balance(w,"player","ointment");
            lifeSkills.SelectRecipe("ointment");lifeSkills.Command(ActionKind.CraftLifeItem);for(int n=0;n<3;n++)engine.Step();Render();
            if(Inventory.Balance(engine.Snapshot(),"player","ointment")!=initialOintment+1)throw new InvalidOperationException("Pharmacy UI failed");
            lifeSkills.SelectRecipe("iron-sword");lifeSkills.Command(ActionKind.CraftLifeItem);for(int n=0;n<4;n++)engine.Step();Render();
            var gear=engine.Snapshot().LifeSystem!.Equipment.Single();lifeSkills.SelectEquipment(gear.Id);lifeSkills.Command(ActionKind.EquipCraftedItem);engine.Step();Render();
            if(engine.Snapshot().Characters.Single(c=>c.Id=="player").CraftedWeaponId!=gear.Id)throw new InvalidOperationException("Equip UI failed");
            var protection = (Button)lifeSkills.FindChild("EquipmentProtection", true, false);
            if (!protection.Visible || protection.Text != "鎖定裝備") throw new InvalidOperationException("Equipment protection is unavailable");
            protection.EmitSignal(BaseButton.SignalName.Pressed);
            if (!EquipmentProtection.IsProtected(engine.Snapshot().Characters.Single(c => c.Id == "player"), gear.Id) ||
                protection.Text != "解除鎖定") throw new InvalidOperationException("Equipment protection was not applied");
            w=engine.Snapshot();w.Characters=w.Characters.Select(c=>c.Id=="player"?c with {Health=0,SeverelyInjured=true}:c).ToList();engine=new(w);Render();
            lifeSkills.Command(ActionKind.TreatSevereInjury);for(int n=0;n<5;n++)engine.Step();Render();
            if(engine.Snapshot().Characters.Single(c=>c.Id=="player") is not {Health:20,SeverelyInjured:false})throw new InvalidOperationException("Severe medical UI failed");
            string digest=WorldCodec.Digest(engine.Snapshot());Save();Load();Render();
            characterAttributes.PopupCentered();
            if(WorldCodec.Digest(engine.Snapshot())!=digest||!characterAttributes.DisplayText.Contains("製藥：Lv.0｜熟練 10")||!characterJournal.DisplayText.Contains("開始觀察"))throw new InvalidOperationException("Life save or attributes failed");
            characterAttributes.Hide();
            lifeSkills.SelectRecipe("iron-sword");
            lifeSkills.Command(ActionKind.CraftLifeItem);
            for (int n = 0; n < 4; n++) engine.Step();
            Render();
            var spare = engine.Snapshot().LifeSystem!.Equipment.Single(item => item.Id != gear.Id);
            lifeSkills.SelectEquipment(spare.Id);
            Render();
            var slots = (OptionButton)lifeSkills.FindChild("EquipmentReplacementSlots", true, false);
            var replace = (Button)lifeSkills.FindChild("ReplaceEquipment", true, false);
            if (!slots.Visible || slots.ItemCount != 1 || !slots.GetItemText(0).Contains("主手") || !replace.Visible || replace.Disabled)
                throw new InvalidOperationException("Equipment replacement controls did not name the occupied hand.");
            replace.EmitSignal(BaseButton.SignalName.Pressed);
            engine.Step();
            Render();
            var replaced = engine.Snapshot();
            if (replaced.Characters.Single(item => item.Id == "player").CraftedWeaponId != spare.Id ||
                Inventory.Balance(replaced, "player", gear.Id) != 1 || Inventory.Balance(replaced, "player", spare.Id) != 1 ||
                !EquipmentProtection.IsProtected(replaced.Characters.Single(item => item.Id == "player"), gear.Id))
                throw new InvalidOperationException("The confirmed equipment swap changed custody or removed the prior protection.");
            GD.Print("LIFE_EQUIPMENT_SWAP_PASS");
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "pharmacist");
            var demo = PlayableDemoScenario.Create("藥膏介面驗收", 73419, role);
            int actorIndex = demo.Characters.FindIndex(actor => actor.Id == demo.ControlledCharacterId);
            string actorId = demo.ControlledCharacterId;
            demo.Characters[actorIndex] = demo.Characters[actorIndex] with { Health = 20 };
            var grade = demo.LifeSystem!.GradedOintments!.Single(item => item.Quality == MedicineQuality.Crude);
            demo.Ledger.Add(new(demo.NextSequence++, 0, "graded-medicine-ui-dose", "$genesis", actorId, grade.ItemId, 1, "Genesis"));
            engine = new(demo);
            Render();
            var choices = (OptionButton)lifeSkills.FindChild("GradedOintments", true, false);
            var useGrade = (Button)lifeSkills.FindChild("UseGradedOintment", true, false);
            if (!choices.Visible || choices.ItemCount != 3) throw new InvalidOperationException("Graded medicine choices missing.");
            choices.Select(0);
            choices.EmitSignal(OptionButton.SignalName.ItemSelected, 0);
            if (useGrade.Disabled) throw new InvalidOperationException("The held medicine could not be selected.");
            useGrade.EmitSignal(BaseButton.SignalName.Pressed);
            var healed = engine.Snapshot();
            if (healed.Characters[actorIndex].Health != 20 + grade.HealthRestored || Inventory.Balance(healed, actorId, grade.ItemId) != 0)
                throw new InvalidOperationException("The selected grade did not consume one real dose and apply its effect.");
            var pharmacist = healed.Characters[actorIndex];
            var cultivation = pharmacist.MortalCultivation!;
            var spirit = healed.LifeSystem!.SpiritTonic!;
            var qi = healed.LifeSystem.TrueQiTonic!;
            healed.Characters[actorIndex] = pharmacist with { MortalCultivation = cultivation with
                { DemoLife = cultivation.DemoLife! with { SpiritEnergy = 0 } } };
            foreach (string item in new[] { spirit.ItemId, qi.ItemId })
                healed.Ledger.Add(new(healed.NextSequence++, 0, "restorative-ui-dose", "$genesis", actorId, item, 1, "Genesis"));
            engine = new(healed);
            Render();
            var drinkSpirit = (Button)lifeSkills.FindChild("UseSpiritTonic", true, false);
            var drinkQi = (Button)lifeSkills.FindChild("UseTrueQiTonic", true, false);
            if (!drinkSpirit.Visible || drinkSpirit.Disabled || !drinkQi.Visible || !drinkQi.Disabled)
                throw new InvalidOperationException("Medicine buttons do not reflect the mortal resource state.");
            drinkSpirit.EmitSignal(BaseButton.SignalName.Pressed);
            var refreshed = engine.Snapshot();
            var reserve = refreshed.Characters[actorIndex].MortalCultivation!.DemoLife!;
            if (reserve.SpiritEnergy is null or <= 0 || reserve.TrueQi is not null ||
                Inventory.Balance(refreshed, actorId, spirit.ItemId) != 0 || Inventory.Balance(refreshed, actorId, qi.ItemId) != 1)
                throw new InvalidOperationException("Spirit medicine UI did not consume the selected dose or changed true Qi.");
            GD.Print("LIFE_RESOURCE_MEDICINES_PASS");
            VerifyStoragePouchUi();
            GD.Print("LIFE_EQUIPMENT_PROTECTION_PASS");
            GD.Print("LIFE_MEDICINE_GRADES_PASS");
            GD.Print("LIFE_SKILLS_UI_SMOKE_PASS: scenario, severe treatment, pharmacy, smithing, quality equipment, equip, attributes, journal, save/load");GetTree().Quit();
        }
        catch(Exception e){GD.PrintErr("LIFE_SKILLS_UI_SMOKE_FAIL: "+e);GetTree().Quit(1);}
    }

    private void VerifyStoragePouchUi()
    {
        var config = GameConfiguration.Find();
        var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
        var demo = PlayableDemoScenario.Create("儲物袋介面驗收", 73419, role, config);
        string actorId = demo.ControlledCharacterId;
        int actorIndex = demo.Characters.FindIndex(actor => actor.Id == actorId);
        demo.Characters[actorIndex] = demo.Characters[actorIndex] with
        {
            HexPosition = demo.HexMap!.Regional!.Regions[0].Town,
            DemoLocationId = "town"
        };
        demo.Ledger.Add(new(demo.NextSequence++, 0, "pouch-ui-hide", "$genesis", actorId, "beast-hide", 1, "Genesis"));
        demo.Ledger.Add(new(demo.NextSequence++, 0, "pouch-ui-wood", "$genesis", actorId, "wood", 1, "Genesis"));
        engine = new(demo);
        var tabs = lifeSkills.GetParent<TabContainer>();
        tabs.CurrentTab = tabs.GetTabIdxFromControl(lifeSkills);
        Render();
        var row = (HFlowContainer)lifeSkills.FindChild("StoragePouch", true, false);
        if (row.Visible) throw new InvalidOperationException("Pouch controls appeared without the physical item.");
        var setup = config.Read<DemoStoragePouchSetup>(DemoStoragePouchSetup.ConfigurationPath);
        lifeSkills.SelectRecipe(setup.Recipe.Id);
        lifeSkills.Command(ActionKind.CraftLifeItem);
        Render();
        if (!row.Visible || Inventory.Balance(engine.Snapshot(), actorId, setup.Item.Id) != 1)
            throw new InvalidOperationException($"The real crafting action did not expose the pouch controls: {notice.Text}");
        var items = (OptionButton)lifeSkills.FindChild("PouchItems", true, false);
        var deposit = (Button)lifeSkills.FindChild("PouchDeposit", true, false);
        var withdraw = (Button)lifeSkills.FindChild("PouchWithdrawal", true, false);
        int wood = Array.IndexOf(setup.Rules.AllowedItems, "wood");
        items.Select(wood);
        items.EmitSignal(OptionButton.SignalName.ItemSelected, wood);
        if (deposit.Disabled || !withdraw.Disabled) throw new InvalidOperationException("Empty pouch controls did not reflect custody.");
        deposit.EmitSignal(BaseButton.SignalName.Pressed);
        Render();
        if (withdraw.Disabled || DemoStoragePouchActions.Stored(engine.Snapshot(), actorId) != 1)
            throw new InvalidOperationException("The pouch button did not record a real deposit.");
        string digest = WorldCodec.Digest(engine.Snapshot());
        Save(); Load(); Render();
        if (!row.Visible || WorldCodec.Digest(engine.Snapshot()) != digest)
            throw new InvalidOperationException("The pouch controls or deposit did not survive save/load.");
        withdraw.EmitSignal(BaseButton.SignalName.Pressed);
        Render();
        if (DemoStoragePouchActions.Stored(engine.Snapshot(), actorId) != 0 || !withdraw.Disabled)
            throw new InvalidOperationException("The pouch button did not record a real withdrawal.");
        GD.Print("LIFE_STORAGE_POUCH_PASS");
    }
}
