using Godot;
using Cultivation.Domain;
using Cultivation.Simulation;

namespace Cultivation.Presentation;

public partial class Main
{
    private void AddPlayerPanels(Container parent,TabContainer tabs)
    {
        var split=new VSplitContainer {CustomMinimumSize=new Vector2(0,560),SizeFlagsVertical=SizeFlags.ExpandFill};
        parent.AddChild(split);
        var details=new FoldableContainer {Title="角色近況"};
        split.AddChild(details);
        var scroll=new ScrollContainer {CustomMinimumSize=new Vector2(0,72),HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled};
        details.AddChild(scroll);
        actorDetails.AutowrapMode=TextServer.AutowrapMode.WordSmart;
        actorDetails.SizeFlagsHorizontal=SizeFlags.ExpandFill;
        scroll.AddChild(actorDetails);
        var tabViewport=new ScrollContainer {CustomMinimumSize=new Vector2(0,320),SizeFlagsVertical=SizeFlags.ExpandFill,HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled};
        split.AddChild(tabViewport);
        tabs.SizeFlagsHorizontal=SizeFlags.ExpandFill;
        tabs.SizeFlagsVertical=SizeFlags.ExpandFill;
        tabViewport.AddChild(tabs);
        int expandedOffset=0;
        details.FoldingChanged+=folded=>
        {
            if(folded){expandedOffset=split.SplitOffsets[0];split.SplitOffsets=[0];}
            else split.SplitOffsets=[expandedOffset];
        };
        if(OS.GetCmdlineUserArgs().Contains("--player-panels-smoke"))
            Callable.From(()=>VerifyPlayerPanels(split,details,tabViewport)).CallDeferred();
    }

    private async void VerifyPlayerPanels(VSplitContainer split,FoldableContainer details,ScrollContainer tabs)
    {
        try
        {
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(r=>r.Id=="wanderer") with {PlayerGoal="計畫尋找本地修行資源"};
            StartPlayableDemo("角色近況測試",73419,role);
            var world=engine.Snapshot();
            var traces=world.Time!.EventDecisions!.Traces;
            string other=world.Characters.First(a=>a.Id!=world.ControlledCharacterId).Id;
            var crystal=world.Currencies!.Single(c=>c.Kind==CurrencyKind.SpiritStone);
            world.Ledger.Add(new(world.NextSequence++,0,"preview:own-funds","$genesis",world.ControlledCharacterId,crystal.ResourceId!,7,"Genesis"));
            world.Ledger.Add(new(world.NextSequence++,0,"preview:other-funds","$genesis",other,crystal.ResourceId!,17,"Genesis"));
            traces[other]=new(other,0,[],true,"other-action",[],"他人未送達的原因");
            traces[world.ControlledCharacterId]=new(world.ControlledCharacterId,0,[],true,"own-action",[],"依本人已知藥價採買");
            engine=new SimulationEngine(world);
            Render();
            if (!actorDetails.Text.Contains($"{crystal.Name} {Inventory.Balance(world,world.ControlledCharacterId,crystal.ResourceId!)}｜") ||
                !actorDetails.Text.Contains($"錢財 {Inventory.Balance(world,world.ControlledCharacterId,"spirit-stone")}｜") ||
                !actorDetails.Text.Contains(role.ActiveGoal) || !actorDetails.Text.Contains("依本人已知藥價採買") ||
                actorDetails.Text.Contains("他人未送達的原因"))
                throw new InvalidOperationException("Player goal or personal decision attribution failed");
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            if(!actorDetails.Text.Contains("生命") || actorDetails.Text.Contains("煉丹熟練") || actorDetails.Text.Contains("財富需求") || status.Text.Contains("相容步進"))
                throw new InvalidOperationException("Player summary includes developer details or lacks health");
            float original=tabs.Size.Y;
            split.SplitOffsets=[(int)details.Size.Y+48];
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            float adjusted=tabs.Size.Y;
            if(original-adjusted<20) throw new InvalidOperationException($"No pane resizing {original}->{adjusted}");
            int offset=split.SplitOffsets[0];
            details.Fold();
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            if(actorDetails.IsVisibleInTree() || tabs.Size.Y<=adjusted || !tabs.IsVisibleInTree())
                throw new InvalidOperationException("Folding the summary did not make space for the active panel");
            details.Expand();
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            if(!actorDetails.IsVisibleInTree() || split.SplitOffsets[0]!=offset)
                throw new InvalidOperationException("Expanding the summary lost its chosen size");
            const string studyId = "training-visibility-probe";
            var player = world.ControlledCharacterId;
            engine.Submit(new(studyId, player, player, "qi", 1, 0, DecisionSource.Player, ActionKind.MeditateQi));
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value);
            var active = engine.Snapshot();
            if (!active.MortalTrainingWork.Any(work => work.Intent.Id == studyId))
                throw new InvalidOperationException("Meditation fixture did not start through the engine");
            var tabContainer = (TabContainer)mortalCultivation.GetParent();
            foreach (Control diagnostic in new Control[] { externalMarket, sectEconomy })
                if (!tabContainer.IsTabHidden(tabContainer.GetTabIdxFromControl(diagnostic)))
                    throw new InvalidOperationException($"Test scenario panel {diagnostic.Name} is accessible in player mode");
            if (tabContainer.IsTabHidden(tabContainer.GetTabIdxFromControl(gameplay)))
                throw new InvalidOperationException("The regular player trading panel is hidden");
            GD.Print("PLAYER_ECONOMY_SCOPE_PASS");
            tabContainer.CurrentTab = tabContainer.GetTabIdxFromControl(mortalCultivation);
            Render();
            characterAttributes.Refresh(active, engine);
            if (!mortalCultivation.DetailsText.Contains("修練中") || !characterAttributes.DisplayText.Contains("修練中") ||
                mortalCultivation.DetailsText.Contains(studyId) || characterAttributes.DisplayText.Contains(studyId) ||
                !MortalCultivationPanel.Describe(active, active.Characters.Single(actor => actor.Id == player)).Contains(studyId))
                throw new InvalidOperationException("Training diagnostic visibility differs from player permissions");
            GD.Print("TRAINING_VISIBILITY_PASS progress=public diagnostics=developer");
            GD.Print($"PLAYER_PANELS_PASS original={original} adjusted={adjusted} restored_offset={offset}");
            GetTree().Quit();
        }
        catch(Exception error){GD.PushError(error.ToString());GetTree().Quit(1);}
    }
}
