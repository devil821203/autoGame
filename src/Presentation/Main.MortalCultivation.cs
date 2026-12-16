using Godot;
using Cultivation.Domain;
using Cultivation.Simulation;

namespace Cultivation.Presentation;

public partial class Main
{
    private MortalCultivationPanel mortalCultivation = null!;
    private void CreateMortalCultivationWorld()
        => InitializeCultivationWorld(false);
    private void CreateMethodWorld() => InitializeCultivationWorld(true);
    private void InitializeCultivationWorld(bool methods)
    {
        try
        {
            engine = new(methods ? MethodTrainingScenario.Create(playerName.Text) : MortalCultivationScenario.Create(playerName.Text));
            pump = new(engine, TimeSpan.FromMilliseconds(250), autonomous: true); paused = true;
            developer.ResetHistory(); actors.Clear(); foreach (var a in engine.Snapshot().Characters) actors.AddItem(a.Name);
            var tabs = (TabContainer)mortalCultivation.GetParent(); tabs.CurrentTab = tabs.GetTabIdxFromControl(mortalCultivation);
            notice.Text = methods ? "功法修練測試：在凡人修為頁選擇功法修練；NPC自主評估，熟練及三功分開結算。" : "階段8：修練／打坐1Tick、1AP、1體力、1基礎經驗；疲勞與心境保留小數。"; Render();
        }
        catch (Exception error) { notice.Text = "建立凡人修為情境失敗：" + error.Message; }
    }
    private void VerifyCultivationSkillSelection(WorldState snapshot)
    {
        // Rebuild the live list as if another skill became available while the panel was open.
        var sample = WorldCodec.Clone(snapshot);
        var known = sample.Methods!.Learners[sample.ControlledCharacterId];
        var allSkills = sample.Methods.Catalog.Methods.SelectMany(method => method.Skills).ToArray();
        var options = mortalCultivation.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>()
            .Single(box => Enumerable.Range(0, box.ItemCount).Any(index => box.GetItemText(index) == "青雲拳法"));
        int selected = options.ItemCount - 1;
        string label = options.GetItemText(selected);
        string selectedSkill = allSkills.Single(skill => skill.Name == label).Id;
        options.Select(selected);
        var added = allSkills.First(skill => !known.ContainsKey(skill.Id));
        known.Add(added.Id, 0);
        mortalCultivation.Refresh(sample);
        if (options.GetItemText(options.Selected) != label) throw new InvalidOperationException("Added skill displaced an existing selection");
        known.Remove(selectedSkill);
        mortalCultivation.Refresh(sample);
        var button = mortalCultivation.FindChildren("*", "Button", true, false).OfType<Button>().Single(node => node.Text.StartsWith("修練選定功法"));
        if (options.Selected != -1 || !button.Disabled) throw new InvalidOperationException("Removed skill caused an implicit selection");
        mortalCultivation.Refresh(snapshot);
        GD.Print("METHOD_SELECTION_PASS retained=true removed_requires_selection=true");
    }

    private async void MortalCultivationSmokeTest()
    {
        try
        {
            bool methodSmoke = OS.GetCmdlineUserArgs().Contains("--method-smoke");
            if (methodSmoke) CreateMethodWorld(); else CreateMortalCultivationWorld();
            var w = engine.Snapshot();
            if (w.MortalActionRules is null || !mortalCultivation.DetailsText.Contains("智力：10")) throw new Exception("Mortal panel/scenario missing");
            if (methodSmoke)
            {
                engine.Submit(new("method-ui-smoke", w.ControlledCharacterId, w.ControlledCharacterId, "method:QingyunFist", 1, 0,
                    DecisionSource.Player, ActionKind.TrainMortalAttribute));
                engine.Step(); Render(); w = engine.Snapshot();
                if (w.Methods!.Learners[w.ControlledCharacterId]["QingyunFist"] != 1 || !mortalCultivation.DetailsText.Contains("青雲拳法：熟練1"))
                    throw new Exception("Method panel training/proficiency missing");
                VerifyCultivationSkillSelection(w);
                var picker = mortalCultivation.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>()
                    .Single(node => Enumerable.Range(0, node.ItemCount).Any(i => node.GetItemText(i) == "青雲拳法"));
                int entry = Enumerable.Range(0, picker.ItemCount).Single(i => picker.GetItemText(i) == "青雲拳法");
                picker.Select(entry);
                picker.EmitSignal(OptionButton.SignalName.ItemSelected, entry);
                var primary = (Button)mortalCultivation.FindChild("PrimaryTrainingMethod", true, false);
                if (!primary.Visible || primary.Disabled || primary.Text != "設為主修")
                    throw new InvalidOperationException("A learned skill could not select its method for autonomous training.");
                primary.EmitSignal(Button.SignalName.Pressed);
                w = engine.Snapshot();
                var actual = w.Characters.Single(actor => actor.Id == w.ControlledCharacterId);
                if (actual.PrimaryTrainingMethodId is null || primary.Text != "取消主修" ||
                    !mortalCultivation.DetailsText.Contains("自主修練主修："))
                    throw new InvalidOperationException("The primary method did not update through the normal panel.");
                var queued = new ActionIntent("method-ui-stop", actual.Id, actual.Id, "method:QingyunFist", 1, 0,
                    DecisionSource.Player, ActionKind.TrainMortalAttribute);
                engine.Submit(queued);
                Render();
                var stop = (Button)mortalCultivation.FindChild("StopTraining", true, false);
                if (!stop.Visible || stop.Disabled)
                    throw new InvalidOperationException("The training panel did not let the player stop a queued session.");
                stop.EmitSignal(Button.SignalName.Pressed);
                w = engine.Snapshot();
                if (stop.Visible || w.Pending.Any(item => item.Intent.Id == queued.Id) ||
                    w.Methods!.Learners[actual.Id]["QingyunFist"] != 1 ||
                    w.Events.Count(item => item.ActionId == queued.Id && item.Kind == "MortalTrainingCancelled") != 1)
                    throw new InvalidOperationException("The panel did not stop the queued session or preserve completed work.");
                GD.Print("METHOD_PRIMARY_UI_PASS");
                GD.Print("METHOD_CANCEL_UI_PASS");
            }
            else if (OS.GetCmdlineUserArgs().Contains("--mortal-long-smoke"))
            {
                for (int tick = 0; tick < 120; tick++) { engine.Step(true); Render(); }
                w = engine.Snapshot();
                if (w.Clock.Tick <= 67 || !w.PartyLoot.Any(l => l.ResourceId == w.RecoveryResourceId)) throw new Exception("Long run did not cover tick67 party medicine loot");
                GD.Print($"MORTAL_LONG_UI Tick={w.Clock.Tick} PartyMedicineLoot={w.PartyLoot.Count(l => l.ResourceId == w.RecoveryResourceId)}");
            }
            else
            {
                mortalCultivation.Request(false); engine.Step(); Render(); w = engine.Snapshot();
                if (w.Characters.Single(a => a.Id == w.ControlledCharacterId).MortalCultivation!.Experience.GetValueOrDefault(MortalAttribute.Intelligence) != 1) throw new Exception("Training UI command failed");
            }
            characterAttributes.Refresh(w, engine);
            string digest = WorldCodec.Digest(w); Save(); Load(); Render();
            if (WorldCodec.Digest(engine.Snapshot()) != digest) throw new Exception("Mortal save/load changed state");
            if(methodSmoke)
            {
                var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).First();
                var demo=PlayableDemoScenario.Create("秘籍驗收",73419,role);
                string manual=MethodTraining.ManualId("LiuxiSword");
                string den=demo.HexMap!.NodeHistory!.Single(node=>node.Kind==HexWorldNodeKind.MonsterDen).Id;
                demo.Ledger.Add(new(demo.NextSequence++,0,"ui-manual-fixture",den,demo.ControlledCharacterId,manual,1,"FixtureTransfer"));
                engine=new(demo);
                mortalCultivation.Refresh(demo);
                var skills=mortalCultivation.FindChildren("*","OptionButton",true,false).OfType<OptionButton>()
                    .Single(box=>Enumerable.Range(0,box.ItemCount).Any(n=>box.GetItemText(n).Contains("研讀秘籍")));
                int entry=Enumerable.Range(0,skills.ItemCount).Single(n=>skills.GetItemText(n).Contains("柳溪劍法"));
                skills.Select(entry);
                var study=mortalCultivation.FindChildren("*","Button",true,false).OfType<Button>().Single(b=>b.Text=="修練選定功法（主角）");
                study.EmitSignal(Button.SignalName.Pressed);
                if(engine.Snapshot().Methods!.Learners[demo.ControlledCharacterId].GetValueOrDefault("LiuxiSword")<=0)
                    throw new Exception("Manual selection did not complete the first lesson");
                GD.Print("DEMO_MANUAL_UI_PASS");
            }
            characterAttributes.Hide(); characterJournal.Hide();
            var tree = GetTree();
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            GD.Print(methodSmoke ? "METHOD_TRAINING_UI_SMOKE_PASS" : "MORTAL_CULTIVATION_UI_SMOKE_PASS"); tree.Quit();
        }
        catch (Exception e) { GD.PrintErr("MORTAL_CULTIVATION_UI_SMOKE_FAIL: " + e); GetTree().Quit(1); }
    }
}
