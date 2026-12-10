using Godot;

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
            if(playableDemoMenu is not null) playableDemoMenu.Hide();
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            if(!actorDetails.Text.Contains("生命") || actorDetails.Text.Contains("煉丹") || actorDetails.Text.Contains("計畫") || status.Text.Contains("相容步進"))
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
            GD.Print($"PLAYER_PANELS_PASS original={original} adjusted={adjusted} restored_offset={offset}");
            GetTree().Quit();
        }
        catch(Exception error){GD.PushError(error.ToString());GetTree().Quit(1);}
    }
}
