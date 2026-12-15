using Cultivation.Simulation;
using Cultivation.Domain;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private void CreateEventDecisionWorld()
    {
        CreateActionLifecycleWorld();var world=engine.Snapshot();EventDecisions.EnableFresh(world);
        engine=new(world);pump=new(engine,TimeSpan.FromMilliseconds(250),autonomous:true);paused=true;Render();
        notice.Text="R3 事件決策測試：狀態列可查看待決策數量及目前控制角色的最近決策。";
    }
    private void RenderEventDecisionStatus(WorldState world)
    {
        if (world.Time?.EventDecisions is not { } decisions) return;
        if (decisions.Traces.TryGetValue(world.ControlledCharacterId, out var trace))
        {
            string reasons = string.Join("、", trace.Reasons);
            string sources = string.Join("、", trace.Knowledge.Select(f => f.Source)
                .Concat(trace.LocalKnowledge.Select(f => f.Source)).Distinct(StringComparer.Ordinal));
            string choice = trace.SelectedAction ?? "無";
            status.Text = $"R3最近決策 {trace.AtSeconds} 秒｜觸發 {reasons}｜選擇 {choice}｜候選 {trace.Candidates.Length}\n" +
                $"資訊來源 {sources}\n" + status.Text;
        }
        status.Text = $"R3待決策 {decisions.Ready.Count}｜評估 {decisions.Evaluations}｜Planner {decisions.PlannerCalls}\n" + status.Text;
    }
    private static string? EventDecisionDetails(WorldState world, string actorId)
    {
        if (world.Time?.EventDecisions is not { } decisions || !decisions.Traces.TryGetValue(actorId, out var trace))
            return null;
        var market = trace.Knowledge.Select(f =>
            $"{f.Quote.ResourceId}｜{f.Source}｜買 {f.Quote.BuyPrice}／賣 {f.Quote.SellPrice}｜{f.ObservedAt}～{f.ExpiresAt} 秒");
        var local = trace.LocalKnowledge.Select(f =>
            $"{f.SubjectId}｜{f.Source}｜{f.ObservedAt}～{f.ExpiresAt} 秒｜{f.Detail}");
        var candidates = trace.Candidates.Select(c =>
            $"{AutonomousCategoryName(AutonomousActionCategories.For(c.Kind))}｜{c.Kind} {c.TargetId}｜{c.Score:F3}｜{c.Rejected ?? "可執行"}｜{c.Reason}");
        return string.Join("\n", new[]
        {
            $"R3 決策 {trace.AtSeconds} 秒｜{string.Join("、", trace.Reasons)}｜選擇 {trace.SelectedAction ?? "無"}"
        }.Concat(market).Concat(local).Concat(candidates));
    }
    private static string AutonomousCategoryName(AutonomousActionCategory category) => category switch
    {
        AutonomousActionCategory.Survival => "生存",
        AutonomousActionCategory.Treatment => "治療",
        AutonomousActionCategory.Rest => "休息",
        AutonomousActionCategory.Mindset => "心境",
        AutonomousActionCategory.Cultivation => "修練",
        AutonomousActionCategory.Learning => "學習",
        AutonomousActionCategory.Work => "工作",
        AutonomousActionCategory.Gathering => "採集",
        AutonomousActionCategory.Crafting => "製作",
        AutonomousActionCategory.Trade => "交易",
        AutonomousActionCategory.Combat => "戰鬥",
        AutonomousActionCategory.Exploration => "探索",
        AutonomousActionCategory.Social => "社交",
        AutonomousActionCategory.Management => "管理",
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };
    private void EventDecisionSmokeTest()
    {
        try
        {
            CreateEventDecisionWorld();
            engine.SetPlayerAutonomy(true);
            var world = engine.Snapshot();
            // The player request follows the NPC startup requests in the shared FIFO.
            for (int step = 0; step <= world.Characters.Count &&
                !world.Time!.EventDecisions!.Traces.ContainsKey(world.ControlledCharacterId); step++)
            {
                engine.AdvanceTo(world.Time.DiscreteEvents!.WorldTime + DiscreteTime.SecondsPerStep(world), true);
                world = engine.Snapshot();
            }
            Render();
            if(world.Time!.EventDecisions!.Evaluations==0||!status.Text.Contains("R3待決策")||!status.Text.Contains("R3最近決策") ||
                !log.Text.Contains("R3 決策"))
                throw new Exception("Missing R3 evaluations or trace UI");
            var npc = world.Time.EventDecisions.Traces.Values.First(trace => trace.Evaluated && trace.ActorId != world.ControlledCharacterId);
            characterJournal.SelectActor(npc.ActorId);
            string first = $"決策｜{npc.AtSeconds} 秒";
            if (!characterJournal.DisplayText.Contains(first) || !characterJournal.DisplayText.Contains(npc.Detail))
                throw new Exception("The developer journal lost a real NPC decision");
            string observed = characterJournal.DisplayText;
            characterJournal.Observe(world, engine);
            if (characterJournal.DisplayText != observed)
                throw new Exception("Refreshing the journal duplicated a decision");
            for (int turns = 0; turns < 24 &&
                world.Time!.EventDecisions!.Traces[npc.ActorId].AtSeconds == npc.AtSeconds; turns++)
            {
                engine.AdvanceTo(engine.WorldTimeSeconds!.Value + DiscreteTime.SecondsPerStep(world), true);
                world = engine.Snapshot();
                characterJournal.Observe(world, engine);
            }
            long latest = world.Time!.EventDecisions!.Traces[npc.ActorId].AtSeconds;
            if (latest == npc.AtSeconds || !characterJournal.DisplayText.Contains(first) ||
                !characterJournal.DisplayText.Contains($"決策｜{latest} 秒"))
                throw new Exception("The developer journal did not retain distinct observed decisions");
            GD.Print("NPC_DECISION_JOURNAL_PASS");
            engine=new(WorldCodec.Clone(world));engine.Step(true);Render();WorldIntegrity.Validate(engine.Snapshot());
            GD.Print("EVENT_DECISIONS_UI_SMOKE_PASS: explicit mode, targeted evaluation, counters, snapshot continuation");GetTree().Quit();
        }
        catch(Exception error){GD.PrintErr("EVENT_DECISIONS_UI_SMOKE_FAIL: "+error);GetTree().Quit(1);}
    }
}
