using Cultivation.Domain;
using Cultivation.AI;

namespace Cultivation.Simulation;

internal static class MortalTrainingActions
{
    internal static bool Handles(ActionKind kind) => kind is ActionKind.TrainMortalAttribute or ActionKind.MeditateQi;
    internal static string? Validate(WorldState w, ActionIntent i)
    {
        if (w.MortalActionRules is null || w.MortalTrainingRules is null || w.Time is null) return "Mortal cultivation not enabled";
        var a = w.Characters.Single(c => c.Id == i.ActorId);
        if (w.Time.DemoEssence is { } essence && essence.Current(a) < essence.TrainingCost)
            return "精元不足，須取得並食用食物。";
        if (a.MortalCultivation is { Stage: not CultivationStage.Mortal })
            return "突破後保留凡人根基，停止凡人修練";
        if (a.MortalCultivation is null || a.Health <= 0 || CombatActions.Active(w, a.Id) is not null || w.MortalActionRules.BlockSevereInjury && a.SeverelyInjured ||
            a.Stamina is null || a.Stamina.Current < (MethodTraining.IsMethod(i) && w.Methods is { } methods ? methods.Catalog.TrainingRules.StaminaCost : w.MortalTrainingRules.StaminaCostPerAction)) return "Mortal cultivation unavailable or insufficient stamina";
        if (i.TargetId != a.Id || i.Quantity < 1 || i.Quantity > (w.Time.ActionDriven?.TrainingBatchLimit ?? 1) || i.DurationTicks != 0 || i.MissionId is not null ||
            i.BoardTurn is not null || w.Scheduled.Any(t => t.Intent.ActorId == a.Id) || w.LifeSystem?.Work.Any(t => t.Intent.ActorId == a.Id) == true)
            return "Invalid mortal training payload or busy actor";
        if (i.Kind == ActionKind.MeditateQi && !DemoSpiritField.CanMeditate(w, a)) return "目前所在格的靈氣不足。";
        if (MethodTraining.IsMethod(i)) return MethodTraining.Validate(w, i);
        if (i.Kind == ActionKind.MeditateQi) return i.ResourceId == "qi" ? null : "Invalid meditation target";
        return !Enum.TryParse<MortalAttribute>(i.ResourceId, out var target) || !Enum.IsDefined(target) ||
            MortalCultivationCalculator.Aspect(target) == CultivationAspect.Qi ? "Invalid mortal training attribute" : null;
    }

    internal static void Start(WorldState w, ActionIntent i)
    {
        int duration = MethodTraining.IsMethod(i) ? w.Methods!.Catalog.TrainingRules.DurationTicks : w.MortalActionRules!.DurationTicks;
        w.MortalTrainingWork.Add(CreateWork(w, i, duration, checked((int)i.Quantity)));
        if(MethodTraining.Skill(w,i) is { } skill && w.Methods!.Learners.GetValueOrDefault(i.ActorId)?.ContainsKey(skill.Id)!=true)
            ActionExecutor.Emit(w,i.Id,"MethodStudyStarted",MethodTraining.ManualId(skill.Id));
        ActionExecutor.Emit(w, i.Id, "MortalTrainingStarted", $"{i.ActorId}:{i.ResourceId}:{i.Quantity}次:{GameTimeDisplay.Duration(w, checked(duration * i.Quantity))}");
    }

    internal static void Interrupt(WorldState w, string actorId)
    {
        foreach (var work in w.MortalTrainingWork.Where(t => t.Intent.ActorId == actorId).ToArray())
        {
            StopWork(w, work, ActionPhase.Interrupted, "受襲中斷；已付AP不退");
            ActionExecutor.Emit(w, work.Intent.Id, "MortalTrainingInterrupted", $"{actorId}:受襲中斷，無經驗／未扣體力，AP不退");
        }
    }

    internal static void CancelPlayerWork(WorldState world, string actorId)
    {
        foreach (var work in world.MortalTrainingWork.Where(task => task.Intent.ActorId == actorId).ToArray())
        {
            StopWork(world, work, ActionPhase.Cancelled, "本人停止修練；已完成段落保留，已付AP不退");
            if (world.Time?.ActionRuntime is null && world.Time?.DiscreteEvents is { } events &&
                events.Versions.ContainsKey(work.Intent.Id))
                EventScheduler.Cancel(events, work.Intent.Id);
            ActionExecutor.Emit(world, work.Intent.Id, "MortalTrainingCancelled",
                $"{actorId}:剩餘 {work.RemainingIterations} 段未結算");
        }
        foreach (var queued in world.Pending.Where(item => item.Intent.ActorId == actorId && Handles(item.Intent.Kind)).ToArray())
        {
            world.Pending.Remove(queued);
            if (!IntentDeduplication.Contains(world, queued.Intent.Id))
            {
                IntentDeduplication.Record(world, queued.Intent.Id);
                ActionExecutor.Emit(world, queued.Intent.Id, "MortalTrainingCancelled", $"{actorId}:修練未開始，未扣資源");
            }
        }
    }

    private static void StopWork(WorldState world, MortalTrainingWork work, ActionPhase phase, string reason)
    {
        world.MortalTrainingWork.Remove(work);
        Finish(world, work.Intent, phase, reason);
        ReleaseBusyTime(world, work.Intent.ActorId);
    }
    private static void ReleaseBusyTime(WorldState w, string actorId)
    {
        if (w.Time is null) return;
        int n = w.Time.Budgets.FindIndex(b => b.ActorId == actorId);
        if (n >= 0) w.Time.Budgets[n] = w.Time.Budgets[n] with { BusyThroughTick = w.Clock.Tick };
    }

    internal static void Complete(WorldState w, string? eventActionId = null)
    {
        foreach (var work in w.MortalTrainingWork.Where(t => eventActionId is null ? t.DueTick <= w.Clock.Tick : t.Intent.Id == eventActionId).OrderBy(t => t.DueTick).ToArray())
        {
            ActionLifecycle.RequireRunning(w,work.Intent.Id);
            var i = work.Intent; int n = w.Characters.FindIndex(c => c.Id == i.ActorId); var a = w.Characters[n];
            w.MortalTrainingWork.Remove(work);
            var methodRules = MethodTraining.IsMethod(i) ? w.Methods!.Catalog.TrainingRules : null;
            int staminaCost = methodRules?.StaminaCost ?? w.MortalTrainingRules!.StaminaCostPerAction;
            var essence = w.Time?.DemoEssence;
            if (methodRules is not null && MethodTraining.Validate(w,i) is not null ||
                a.Health <= 0 || a.SeverelyInjured || BoardBattleActions.Participant(w, a.Id) || CombatActions.Active(w, a.Id) is not null ||
                a.Stamina!.Current < staminaCost || essence is not null && essence.Current(a) < essence.TrainingCost)
            { ReleaseBusyTime(w, a.Id); Finish(w, i, ActionPhase.Interrupted, "結算資格失效"); ActionExecutor.Emit(w, i.Id, "MortalTrainingInterrupted", a.Id); continue; }
            decimal energyGrowth = 1;
            if (i.Kind == ActionKind.MeditateQi && !DemoSpiritField.PayMeditation(w, a, i.Id, out energyGrowth))
            {
                ReleaseBusyTime(w, a.Id);
                Finish(w, i, ActionPhase.Interrupted, "目前所在格的靈氣不足。");
                ActionExecutor.Emit(w, i.Id, "MortalTrainingInterrupted", a.Id);
                continue;
            }
            var s = a.MortalCultivation!; var r = w.MortalTrainingRules!; var options = w.MortalActionRules!;
            decimal multiplier = options.ApplyGrowthModifiers ? (decimal)CharacterGrowthCalculator.Modifiers(w, a).CombinedMultiplier : 1;
            multiplier *= energyGrowth;
            if (w.Time?.DemoVitalityRules is { } vitality && DemoBreakthroughActions.Life(w, a) is { } lifespan)
                multiplier *= vitality.TrainingMultiplier(lifespan);
            decimal gain = checked((methodRules?.BaseCultivationExperience ?? r.ExperiencePerAction) * multiplier);
            if (essence is not null)
            {
                a = a with { DemoEssence = essence.Current(a) - essence.TrainingCost };
                gain *= essence.ConversionRate * (DemoActiveMeal.At(w, a)?.Effect.ConversionEfficiency ?? 1);
                ActionExecutor.Emit(w, i.Id, "TrainingEssenceSpent", $"{a.Id}:精元 -{essence.TrainingCost}｜剩餘 {a.DemoEssence}");
            }
            if (i.Kind == ActionKind.TrainMortalAttribute)
                s = MortalCultivationCalculator.GainAttributeExperience(s, Enum.Parse<MortalAttribute>(MethodTraining.Target(w, i)), gain, r);
            else if (s.Awakening == QiAwakeningStage.Unaware)
            {
                decimal progress = Math.Min(options.InitiationExperienceRequired, checked(s.QiInitiationExperience + gain));
                s = s with { QiInitiationExperience = progress, Awakening = progress >= options.InitiationExperienceRequired ? QiAwakeningStage.Eligible : QiAwakeningStage.Unaware };
            }
            else if (s.Awakening == QiAwakeningStage.Eligible)
            {
                var rng = new SeededRandom(w.RandomState);
                bool success = rng.NextUInt32() / ((decimal)uint.MaxValue + 1) < w.QiAwakeningRules!.SuccessProbabilityPerCompletedMeditation;
                w.RandomState = rng.State;
                s = s with { AwakeningAttempts = checked(s.AwakeningAttempts + 1), Awakening = success ? QiAwakeningStage.Awakened : s.Awakening,
                    QiExperience = success ? w.QiAwakeningRules.ExperienceAfterAwakening : s.QiExperience };
                ActionExecutor.Emit(w, i.Id, "QiAwakeningAttempt", $"{a.Id}:{(success ? "得炁成功" : "未得炁")}:{s.AwakeningAttempts}");
            }
            else
            {
                decimal remaining = checked(s.QiExperience + gain); long level = s.QiLevel;
                var growth = new Dictionary<MortalAttribute, long>(s.AttributeGrowth);
                var rng = new SeededRandom(w.RandomState);
                var weights = options.QiAttributeWeights
                    .Where(weight => weight.Key != MortalAttribute.Comprehension || w.DemoAttributes?.InnateComprehension != true)
                    .OrderBy(weight => weight.Key).ToArray();
                decimal totalWeight = weights.Sum(weight => weight.Value);
                while (remaining >= MortalCultivationCalculator.Threshold(level, r))
                {
                    remaining -= MortalCultivationCalculator.Threshold(level, r); level = checked(level + 1);
                    decimal roll = rng.NextUInt32() / ((decimal)uint.MaxValue + 1) * totalWeight;
                    var target = weights[^1].Key;
                    foreach (var weight in weights)
                    { if (roll < weight.Value) { target = weight.Key; break; } roll -= weight.Value; }
                    growth[target] = checked(growth.GetValueOrDefault(target) + r.AttributePointsPerLevel);
                }
                w.RandomState = rng.State; s = s with { QiLevel = level, QiExperience = remaining, AttributeGrowth = growth };
            }
            int stamina = a.Stamina!.Current - staminaCost;
            foreach (var growth in s.AttributeGrowth.Where(p => p.Value > a.MortalCultivation!.AttributeGrowth.GetValueOrDefault(p.Key)))
                ActionExecutor.Emit(w, i.Id, "MortalAttributeImproved", $"{a.Id}:{growth.Key}:+{growth.Value - a.MortalCultivation!.AttributeGrowth.GetValueOrDefault(growth.Key)}");
            w.Characters[n] = a with { MortalCultivation = s, Stamina = a.Stamina with { Current = stamina, Resting = stamina == 0, Unconscious = stamina == 0 } };
            if (methodRules is not null)
            {
                var skill = MethodTraining.Skill(w, i)!;
                var learners=w.Methods!.Learners;
                if(!learners.TryGetValue(a.Id,out var learned)) learners[a.Id]=learned=[];
                if(learned.TryAdd(skill.Id,0))
                    ActionExecutor.Emit(w,i.Id,"MethodLearnedFromManual",skill.Name);
                decimal skillGain = checked(methodRules.BaseSkillProficiency * multiplier);
                learned[skill.Id] = checked(learned[skill.Id] + skillGain);
                ActionExecutor.Emit(w, i.Id, "MethodTrainingCompleted", $"{a.Id}:{skill.Id}:熟練+{skillGain}:累計{learned[skill.Id]}:層{MethodTraining.Layer(w, a.Id, skill.Id)}");
            }
            ActionExecutor.Emit(w, i.Id, "MortalTrainingCompleted", $"{a.Id}:{i.ResourceId}:經驗{gain}:體力-{staminaCost}:性{s.SpiritLevel}/命{s.BodyLevel}/炁{s.QiLevel}");
            if (i.Kind == ActionKind.MeditateQi)
                DemoMindsetActions.CompleteMeditation(w, n, i.Id);
            else
                DemoMindsetActions.CompleteWork(w, n, i.Id, training: true);
            ActionLifecycle.Checkpoint(w,i.Id,staminaCost);
            if (work.RemainingIterations > 1) {
                if (essence is not null && essence.Current(a) < essence.TrainingCost) {
                    ReleaseBusyTime(w, a.Id);
                    Finish(w, i, ActionPhase.Interrupted, "精元不足，已完成段落保留。");
                    ActionExecutor.Emit(w, i.Id, "MortalTrainingInterrupted", $"{a.Id}:精元不足，中止剩餘修練");
                } else if (stamina < staminaCost || stamina == 0) {
                    ReleaseBusyTime(w, a.Id);
                    Finish(w, i, ActionPhase.Interrupted, "體力不足，已付AP不退");
                    ActionExecutor.Emit(w, i.Id, "MortalTrainingInterrupted", $"{a.Id}:體力不足，中止剩餘{work.RemainingIterations - 1}次，已付AP不退");
                } else {
                    int duration = methodRules?.DurationTicks ?? options.DurationTicks;
                    w.MortalTrainingWork.Add(CreateWork(w, work.Intent, duration, work.RemainingIterations - 1));
                }
            }
            else Finish(w, i, ActionPhase.Completed, "全部修練段落完成");
        }
    }

    private static void Finish(WorldState world, ActionIntent intent, ActionPhase phase, string reason)
    {
        ActionLifecycle.Finish(world, intent.Id, phase, reason);
        if (phase == ActionPhase.Completed) ActionPlans.Advance(world, intent);
        else ActionPlans.Invalidate(world, intent, reason);
    }

    private static MortalTrainingWork CreateWork(WorldState w, ActionIntent intent, int duration, int remaining)
    {
        if (w.Time?.DiscreteEvents is not { } events) return new(intent, checked(w.Clock.Tick + duration), remaining);
        long step = DiscreteTime.SecondsPerStep(w);
        long due = checked(events.WorldTime + SegmentSeconds(w, intent.ActorId, duration));
        long projected = checked(due / step + (due % step == 0 ? 0 : 1));
        return new(intent, projected, remaining, due);
    }

    internal static long SegmentSeconds(WorldState world, string actorId, int ticks)
    {
        var actor = world.Characters.Single(person => person.Id == actorId);
        decimal speed = DemoActiveMeal.At(world, actor)?.Effect.TrainingSpeed ?? 1;
        return checked((long)decimal.Ceiling(ticks * DiscreteTime.SecondsPerStep(world) / speed));
    }

    internal static IEnumerable<ScoredAction> Evaluate(WorldState w, CharacterState a, DecisionSource source)
    {
        if (w.MortalActionRules is not { } options || a.MortalCultivation is not { } s) yield break;
        foreach (var candidate in MethodTraining.Evaluate(w, a, source)) yield return candidate;
        if (a.PrimaryTrainingMethodId is not null) yield break;
        // All candidates are later filtered through the common validator. No direct state edits.
        foreach (var target in Enum.GetValues<MortalAttribute>().Where(t => MortalCultivationCalculator.Aspect(t) != CultivationAspect.Qi))
        {
            double score = options.AiTrainingUtility * a.GrowthWeight / (1 + (double)s.AttributeGrowth.GetValueOrDefault(target));
            yield return new(new ActionIntent($"mortal:{a.Id}:{w.Clock.Tick}:{target}", a.Id, a.Id, target.ToString(), 1, 0, source, ActionKind.TrainMortalAttribute), score, "依成長志向與既有屬性成長評估修練");
        }
        yield return new(new ActionIntent($"meditate:{a.Id}:{w.Clock.Tick}", a.Id, a.Id, "qi", 1, 0, source, ActionKind.MeditateQi),
            options.AiTrainingUtility * a.GrowthWeight / (1 + (double)s.QiLevel), "打坐以累積入門／正式炁功，得炁依實際機率");
    }
}

public static class MortalCultivationScenario
{
    public static WorldState Create(string name = "行者", GameConfiguration? configuration = null)
    {
        var config = configuration ?? GameConfiguration.Find();
        var w = MedicineOnlyProfile.ApplyFresh(TimeScenario.Create(name, config), config);
        var r = MortalCultivationConfiguration.Read(config);
        w.MortalTrainingRules = r.Training; w.QiAwakeningRules = r.Awakening;
        w.MortalActionRules = config.Read<MortalActionRules>("cultivation/mortal-actions.json");
        w.Characters = w.Characters.Select(c => c.MonsterKind != MonsterKind.None ? c : c with { MortalCultivation = new()
        { BaseAttributes = Enum.GetValues<MortalAttribute>().ToDictionary(a => a, _ => w.MortalActionRules.InitialAttributeValue) } }).ToList();
        WorldIntegrity.Validate(w); return w;
    }
}
