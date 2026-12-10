using System.Text.Json.Nodes;
using Cultivation.AI;
using Cultivation.Domain;
using Cultivation.Simulation;

internal static class BatchMeasurementTests
{
    private sealed class FailingPlanner : IActionPlanner
    {
        public IReadOnlyList<ScoredAction> Evaluate(LocalObservation observation) => observation.Tick >= 1
            ? throw new InvalidOperationException("Intentional batch rollback probe") : [];
    }
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    static string Projection(WorldState w)
    {
        var copy=WorldCodec.Clone(w);copy.Performance=null;copy.AiUpdates.Clear();
        copy.Events.RemoveAll(e=>e.Kind is "Decision" or "DecisionBudget" or "PlanInvalidated" or "PartyWaiting");
        var node=JsonNode.Parse(WorldCodec.Serialize(copy))!;
        void Clean(JsonNode? n){if(n is JsonObject o){o.Remove("DecisionDetail");foreach(var p in o.ToArray())Clean(p.Value);}else if(n is JsonArray a)foreach(var c in a)Clean(c);}
        Clean(node);return node.ToJsonString();
    }
    public static IEnumerable<(string Name,Action Body)> Cases=>new(string,Action)[]{
        ("Long history snapshots preserve every ledger row, event and processed ID with independent lists",()=>{
            var original=DemoWorld.Create();
            for(int i=0;i<20000;i++)
            {
                string id=$"history:{i}";
                original.Events.Add(new(original.NextSequence++,i,id,"Decision","日常工作"));
                original.Ledger.Add(new(original.NextSequence++,i,id,"$genesis","player","herb",1,"Genesis"));
                original.ProcessedIntentIds.Add(id);
            }
            WorldCodec.Clone(DemoWorld.Create());
            long before=GC.GetAllocatedBytesForCurrentThread();
            var baseline=System.Text.Json.JsonSerializer.Deserialize<WorldState>(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(original))!;
            long baselineBytes=GC.GetAllocatedBytesForCurrentThread()-before;
            before=GC.GetAllocatedBytesForCurrentThread();
            var copy=WorldCodec.Clone(original);
            long cloneBytes=GC.GetAllocatedBytesForCurrentThread()-before;
            Check(WorldCodec.Digest(copy)==WorldCodec.Digest(baseline),"Clone altered persisted data");
            copy.Events.Clear();copy.Ledger.Clear();copy.ProcessedIntentIds.Clear();
            Check(original.Events.Count>=20000 && original.Ledger.Count>=20000 && original.ProcessedIntentIds.Count>=20000,"Clone mutated original lists");
            Console.WriteLine($"D11_CLONE managed_allocated_bytes baseline={baselineBytes} current={cloneBytes} history_rows_each=20000");
        }),
        ("Decision trace clones isolate reasons, candidates and both knowledge arrays",()=>{
            var world=MarketOrderTests.Fresh();
            var decisions=world.Time!.EventDecisions!;
            string actor=world.ControlledCharacterId;
            var quote=new MarketQuote("market","herb",4,3,8,0,"fixture");
            var trace=new DecisionTrace(actor,0,[DecisionTrigger.Startup],true,"Buy",
                [new(ActionKind.Buy,"market",1,"fixture",null)],"fixture")
            {
                Knowledge=[new(actor,"valley","town",quote,0,10,1,"fixture")],
                LocalKnowledge=[new(DecisionKnowledgeKind.Sight,"town","fixture",0,10,1)]
            };
            decisions.Traces[actor]=trace;
            var copy=WorldCodec.Clone(world);
            Check(WorldCodec.Digest(copy)==WorldCodec.Digest(world),"Decision clone changed world digest");
            var cloned=copy.Time!.EventDecisions!.Traces[actor];
            cloned.Reasons[0]=DecisionTrigger.IdleRetry;
            cloned.Candidates[0]=cloned.Candidates[0] with {Score=0};
            cloned.Knowledge[0]=cloned.Knowledge[0] with {ExpiresAt=1};
            cloned.LocalKnowledge[0]=cloned.LocalKnowledge[0] with {SubjectId="away"};
            copy.Time.EventDecisions.Traces.Clear();
            Check(decisions.Traces[actor].Reasons[0]==DecisionTrigger.Startup && trace.Candidates[0].Score==1 &&
                trace.Knowledge[0].ExpiresAt==10 && trace.LocalKnowledge[0].SubjectId=="town","Snapshot mutation leaked");
        }),
        ("Validated batch rollback restores all state and diagnostics on a failed later tick",()=>{
            var e=new SimulationEngine(MortalCultivationScenario.Create(),new FailingPlanner());string before=WorldCodec.Digest(e.Snapshot());bool failed=false;
            try{e.StepValidatedBatch(10,10);}catch(InvalidOperationException error)when(error.Message.Contains("rollback probe")){failed=true;}
            Check(failed&&WorldCodec.Digest(e.Snapshot())==before&&e.LastDiagnostics is null,"Batch exposed partially committed state");
        }),
        ("Validated batches match original per tick world exactly",()=>{
            var w=MortalCultivationScenario.Create();var ordinary=new SimulationEngine(w);var batched=new SimulationEngine(w);
            for(int n=0;n<120;n++)ordinary.Step(true);
            Check(batched.StepValidatedBatch(120,120)==120,"Batch step count wrong");
            Check(WorldCodec.Digest(ordinary.Snapshot())==WorldCodec.Digest(batched.Snapshot()),"Batch changed world outcomes");
        }),
        ("Measurement diagnostics and full rate LOD preserve economic and growth state",()=>{
            var w=MortalCultivationScenario.Create();var baseline=new SimulationEngine(w);
            var settings=GameConfiguration.Find().Read<Cultivation.Headless.SpecialistLongRunReport.Settings>("testing/specialists-long-run.json");
            var instrumented=WorldCodec.Clone(w);instrumented.Performance=settings.Performance;var measured=new SimulationEngine(instrumented);
            for(int n=0;n<240;n++)baseline.Step(true);
            var archived=new List<WorldEvent>();
            measured.StepValidatedBatch(120,120,validateEveryTick:false);archived.AddRange(measured.ArchiveMeasurementEvents(60));
            measured.StepValidatedBatch(240,120,validateEveryTick:false);archived.AddRange(measured.ArchiveMeasurementEvents(120));
            var result=measured.Snapshot();result.Events=result.Events.Concat(archived).OrderBy(e=>e.Sequence).ToList();
            Check(Projection(baseline.Snapshot())==Projection(result),"Measurement changed simulation outcomes");
        })
    };
}
