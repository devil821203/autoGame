using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private async void CharacterAttributesSmokeTest()
    {
        try
        {
            CreateTimeWorld(); var w=engine.Snapshot(); w.PlayerAutoSchedule=false;
            w.Characters=w.Characters.Select(c=>c.Id=="player" ? c with {Health=70,BaseAttack=17,BaseDefense=9,WealthWeight=3.125}:c).ToList();
            engine=new(w); Render(); characterAttributes.PopupCentered();
            string text=characterAttributes.DisplayText;
            foreach(var label in new[]{"角色ID：player","生命：70","基礎攻擊：17","財富權重：3.125","體力狀態：100","目前生效數值","AP：30／30","目前庫存","精神力、靈力"})
                if(!text.Contains(label))throw new InvalidOperationException("Missing attribute: "+label);
            var stats=CharacterProgression.Stats(w.Characters.Single(c=>c.Id=="player"),w.Advancement);
            if(!text.Contains($"攻擊：{stats.Attack}｜防禦：{stats.Defense}"))throw new InvalidOperationException("Derived attributes differ from core");
            SubmitTracked(new("attribute-rest","player","player","stamina",1,0,DecisionSource.Player,ActionKind.Rest));
            if(!engine.Step().Single().Accepted)throw new InvalidOperationException("Rest rejected"); Render();
            if(!characterAttributes.DisplayText.Contains("生命：80")||!characterAttributes.DisplayText.Contains("AP：29／30"))throw new InvalidOperationException("Live state did not update");
            string digest=WorldCodec.Digest(engine.Snapshot());
            characterAttributes.SelectActor("npc:00"); Render();
            if(characterAttributes.SelectedActorId!="npc:00"||!characterAttributes.DisplayText.Contains("角色ID：npc:00")||engine.Snapshot().ControlledCharacterId!="player")throw new InvalidOperationException("Read-only NPC selection failed");
            characterAttributes.Hide(); Render(); characterAttributes.PopupCentered();
            if(characterAttributes.SelectedActorId!="npc:00"||WorldCodec.Digest(engine.Snapshot())!=digest)throw new InvalidOperationException("Observation changed world or lost selection");
            Save(); Load(); Render();
            if(characterAttributes.SelectedActorId!="player"||!characterAttributes.DisplayText.Contains("生命：80")||WorldCodec.Digest(engine.Snapshot())!=digest)throw new InvalidOperationException("Loaded attributes incorrect");
            engine=new(LifeSkillScenario.Create()); Render();
            foreach(var label in new[]{"醫術：Lv.0","製藥：Lv.0","鍛造：Lv.0","每級 100"})
                if(!characterAttributes.DisplayText.Contains(label))throw new InvalidOperationException("Missing life skill: "+label);
            CreatePlayerDemo();
            if(!characterAttributes.DisplayText.Contains("AP：此情境未啟用")||!characterAttributes.DisplayText.Contains("體力狀態：無／未啟用"))throw new InvalidOperationException("Legacy optional state displayed fake values");
            MeasureHiddenAttributeRefresh();
            var role = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "wanderer");
            engine = new(PlayableDemoScenario.Create("屬性驗收", 73419, role));
            characterAttributes.PopupCentered();
            Render();
            foreach (string label in new[] { "【性】", "【命】", "【炁】", "神障：", "氣血：", "真元：0", "經脈：", "先天悟性：" })
                if (!characterAttributes.DisplayText.Contains(label)) throw new InvalidOperationException("Missing Demo attribute: " + label);
            var sourceToggle = characterAttributes.FindChildren("*", "CheckButton", recursive: true, owned: false)
                .OfType<CheckButton>().Single(button => button.Text == "顯示屬性數值來源");
            string roleDigest = WorldCodec.Digest(engine.Snapshot());
            sourceToggle.ButtonPressed = true;
            if (!characterAttributes.DisplayText.Contains("起始") || !characterAttributes.DisplayText.Contains("根基 +") ||
                WorldCodec.Digest(engine.Snapshot()) != roleDigest) throw new InvalidOperationException("Demo attribute sources did not render read-only");
            GD.Print("DEMO_ATTRIBUTE_SOURCES_PASS aspects=3 locked_qi=true readonly=true");
            var awakened = engine.Snapshot();
            var equipmentWorld = WorldCodec.Clone(awakened);
            string wearer = equipmentWorld.ControlledCharacterId;
            string weaponId = equipmentWorld.Advancement!.WeaponId;
            string weaponName = equipmentWorld.Items.Single(item => item.Id == weaponId).Name;
            if (Inventory.Balance(equipmentWorld, wearer, weaponId) == 0)
                equipmentWorld.Ledger.Add(new(equipmentWorld.NextSequence++, 0, "attribute-smoke-weapon", "$genesis",
                    wearer, weaponId, 1, "Genesis"));
            engine = new(equipmentWorld);
            engine.Submit(new("attribute-smoke-equip", wearer, wearer, weaponId, 1, 0, DecisionSource.Player, ActionKind.EquipWeapon));
            engine.AdvanceTo(2 * DiscreteTime.SecondsPerStep(equipmentWorld));
            Render();
            if (!characterAttributes.DisplayText.Contains($"{weaponName}：固定 +{equipmentWorld.Advancement.WeaponAttack}"))
                throw new InvalidOperationException("The equipped weapon did not appear as an effective attack source");
            GD.Print("DEMO_ATTRIBUTE_WEAPON_SOURCE_PASS equipped=true");
            int actorIndex = awakened.Characters.FindIndex(actor => actor.Id == awakened.ControlledCharacterId);
            var candidate = awakened.Characters[actorIndex];
            awakened.Characters[actorIndex] = candidate with { MortalCultivation = candidate.MortalCultivation! with
            {
                Awakening = QiAwakeningStage.Awakened,
                QiInitiationExperience = awakened.MortalActionRules!.InitiationExperienceRequired
            }};
            var lifeRules = awakened.Time!.DemoLifeRules!;
            awakened.Time.DemoLifeRules = lifeRules with { BaseChance = 1, MaximumChance = 1 };
            engine = new(awakened);
            mortalCultivation.Refresh(awakened);
            var button = mortalCultivation.FindChildren("*", "Button", recursive: true, owned: false)
                .OfType<Button>().Single(control => control.Text == "嘗試首次突破");
            if (button.Disabled || !mortalCultivation.DetailsText.Contains("首次突破成功率"))
                throw new InvalidOperationException("Awakened player could not use the normal breakthrough action");
            button.EmitSignal(Button.SignalName.Pressed);
            engine.AdvanceTo(lifeRules.AttemptActionPoints * DiscreteTime.SecondsPerStep(awakened));
            var ascended = engine.Snapshot();
            mortalCultivation.Refresh(ascended);
            if (ascended.Characters[actorIndex].MortalCultivation?.Stage != CultivationStage.Cultivator ||
                !mortalCultivation.DetailsText.Contains("第一境") || !mortalCultivation.DetailsText.Contains("真元") || button.Visible)
                throw new InvalidOperationException("The first realm and its resources were not shown after the action");
            GD.Print("FIRST_REALM_UI_PASS awakened=true command=true lifespan=true true_qi=true");
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            GD.Print("CHARACTER_ATTRIBUTES_UI_SMOKE_PASS: complete current fields, derived stats, live HP/AP, read-only NPC selector, hidden/reopen, save/load, legacy unset values"); GetTree().Quit();
        }
        catch(Exception error){GD.PrintErr("CHARACTER_ATTRIBUTES_UI_SMOKE_FAIL: "+error);GetTree().Quit(1);}
    }

    private void MeasureHiddenAttributeRefresh()
    {
        characterAttributes.Hide();
        var history = engine.Snapshot();
        string actorId = history.ControlledCharacterId;
        int actor = history.Characters.FindIndex(person => person.Id == actorId);
        history.Characters[actor] = history.Characters[actor] with { Name = "隱藏期間的探針" };
        const int historyRows = 120000, refreshes = 24;
        for (int index = 0; index < historyRows; index++)
            history.Ledger.Add(new(history.NextSequence++, 0, "attribute-history-fixture", "$genesis", actorId, "herb", 1, "Genesis"));
        string previous = characterAttributes.DisplayText;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        for (int index = 0; index < refreshes; index++) ObserveCharacter(history);
        stopwatch.Stop();
        bool skipped = characterAttributes.DisplayText == previous;
        GD.Print(FormattableString.Invariant($"HIDDEN_ATTRIBUTE_REFRESH rows={historyRows} refreshes={refreshes} skipped={skipped} ms={stopwatch.Elapsed.TotalMilliseconds:F2}"));
        if (!skipped) throw new InvalidOperationException("The hidden window rebuilt its attributes");

        var reopened = engine.Snapshot();
        reopened.Characters[actor] = reopened.Characters[actor] with { Name = "重開時的最新角色" };
        engine = new(reopened);
        characterAttributes.PopupCentered();
        if (characterAttributes.SelectedActorId != actorId || !characterAttributes.DisplayText.Contains("重開時的最新角色") ||
            characterAttributes.DisplayText.Contains("隱藏期間的探針"))
            throw new InvalidOperationException("Opening attributes displayed a stale world");
        characterAttributes.Hide();
    }
}
