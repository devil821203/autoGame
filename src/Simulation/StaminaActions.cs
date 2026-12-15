using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class GrowthScenario
{
    public static WorldState Create(string name = "行者", ulong seed = 12345, GameConfiguration? configuration = null)
    {
        var config = configuration ?? GameConfiguration.Find();
        var world = HexWorldScenario.Create(name, seed, config);
        world.StaminaRules = config.Read<StaminaRules>("characters/stamina.json");
        world.MindsetRules = config.Read<MindsetRules>("characters/mindset.json");
        world.Characters = world.Characters.Select(c => c with { Stamina = new(world.StaminaRules.Maximum), Mindset = world.MindsetRules.Initial }).ToList();
        WorldIntegrity.Validate(world);
        return world;
    }
}

internal static class StaminaActions
{
    internal static string? Validate(WorldState w, ActionIntent i)
    {
        if (w.StaminaRules is not { } rules) return i.Kind != ActionKind.Rest ? null :
            TimeActions.NeedsApRest(w, i.ActorId) && i.TargetId == i.ActorId && i.ResourceId == "stamina" && i.Quantity == 1 && i.DurationTicks == 0 && i.MissionId is null &&
            !w.Time!.ApRestingActors.Contains(i.ActorId) ? null : "Rest unavailable or AP full";
        var actor = w.Characters.Single(c => c.Id == i.ActorId);
        var state = actor.Stamina!;
        if (i.Kind == ActionKind.Rest)
            return i.TargetId != actor.Id || i.ResourceId != "stamina" || i.Quantity != 1 || i.DurationTicks != 0 || i.MissionId is not null ||
                state.Resting || (state.Current == rules.Maximum && (rules.HealthRecoveryPerTick == 0 || actor.Health == 100) &&
                    !TimeActions.NeedsApRest(w, actor.Id) && !DemoMindsetActions.NeedsRest(w, actor) &&
                    !NeedsCultivationRest(w, actor) && !DemoInjuries.NeedsRest(actor)) ||
                w.Scheduled.Any(t => t.Intent.ActorId == actor.Id)
                ? "Cannot rest while busy, already resting or full" : null;
        if (state.Unconscious || state.Resting) return "Actor resting or unconscious";
        return state.Current < StaminaCalculator.Cost(w, actor, i.Kind, rules) ? "Insufficient stamina; rest first" : null;
    }
    internal static void Start(WorldState w, ActionIntent i)
    {
        if (i.Kind == ActionKind.Rest && w.StaminaRules is null && TimeActions.NeedsApRest(w, i.ActorId)) {
            w.Time!.ApRestingActors.Add(i.ActorId); ActionExecutor.Emit(w, i.Id, "RestStarted", i.ActorId); return;
        }
        if (w.StaminaRules is not { } rules) return;
        int index = w.Characters.FindIndex(c => c.Id == i.ActorId);
        var actor = w.Characters[index]; var state = actor.Stamina!;
        if (i.Kind == ActionKind.Rest)
        {
            w.Characters[index] = actor with { Stamina = state with { Resting = true } };
            ActionExecutor.Emit(w, i.Id, "RestStarted", actor.Id);
            return;
        }
    }
    internal static void Complete(WorldState w, ActionIntent i)
    {
        if (w.StaminaRules is not { } rules) return;
        int activityCost = StaminaCalculator.Cost(i.Kind, rules);
        if (activityCost == 0 || w.Events.Any(e => e.ActionId == i.Id && e.Kind == "StaminaSpent")) return;
        int index = w.Characters.FindIndex(c => c.Id == i.ActorId);
        var actor = w.Characters[index]; var state = actor.Stamina!;
        int cost = Math.Min(state.Current, StaminaCalculator.Cost(w, actor, i.Kind, rules));
        if (cost == 0) return;
        int remaining = state.Current - cost;
        w.Characters[index] = actor with { Stamina = state with { Current = remaining, Unconscious = remaining == 0, Resting = remaining == 0 } };
        if (i.Kind is ActionKind.Gather or ActionKind.Brew or ActionKind.SectGather or ActionKind.SectBrew)
            DemoMindsetActions.CompleteWork(w, index, i.Id);
        ActionExecutor.Emit(w, i.Id, "StaminaSpent", $"{actor.Id}:{cost}:{remaining}");
    }
    internal static void Advance(WorldState w, Func<CharacterState, bool>? canRecover = null)
    {
        if (w.StaminaRules is not { } rules) return;
        for (int n = 0; n < w.Characters.Count; n++)
        {
            var actor = w.Characters[n]; var state = actor.Stamina!;
            if (canRecover is not null && !canRecover(actor)) continue;
            Recover(w,n,rules);
        }
    }
    internal static void RecoverActor(WorldState w,string actor)
    {
        if(w.StaminaRules is {} rules)Recover(w,w.Characters.FindIndex(c=>c.Id==actor),rules);
    }
    internal static bool NeedsCultivationRest(WorldState world, CharacterState actor) =>
        NeedsTrueQiRest(world, actor) ||
        (SpiritRecovery(world, actor) is { } spirit && spirit.Next > spirit.Before);

    internal static bool NeedsTrueQiRest(WorldState world, CharacterState actor) =>
        TrueQiRecovery(world, actor) is { } qi && qi.Next > qi.Before;

    private static (decimal Before, decimal Next, decimal Maximum)? TrueQiRecovery(WorldState world, CharacterState actor) =>
        ResourceRecovery(world, actor, actor.MortalCultivation?.DemoLife?.TrueQi, world.DemoAttributes?.TrueQiRestMultiplier,
            DemoAttribute.TrueQi, DemoAttribute.QiRecovery, long.MaxValue);

    private static (decimal Before, decimal Next, decimal Maximum)? SpiritRecovery(WorldState world, CharacterState actor) =>
        ResourceRecovery(world, actor, actor.MortalCultivation?.DemoLife?.SpiritEnergy, world.DemoAttributes?.SpiritRestMultiplier,
            DemoAttribute.SpiritEnergy, DemoAttribute.SpiritRecovery, 1_000_000);

    private static (decimal Before, decimal Next, decimal Maximum)? ResourceRecovery(WorldState world, CharacterState actor,
        decimal? stored, decimal? multiplier, DemoAttribute capacity, DemoAttribute recovery, long limit)
    {
        if (world.DemoAttributes is not { } attributes || multiplier is not { } factor || stored is not { } current)
            return null;
        decimal Attribute(DemoAttribute id) => DemoAttributeCalculator.Value(world, actor,
            attributes.Attributes.Single(rule => rule.Id == id)).EffectiveValue;
        decimal maximum = decimal.Clamp(Attribute(capacity), 0, limit);
        if (current >= maximum) return (current, maximum, maximum);
        decimal rate = decimal.Clamp(Attribute(recovery), 0, long.MaxValue) * factor;
        return (current, Math.Min(maximum, current + rate), maximum);
    }

    private static void Recover(WorldState w,int n,StaminaRules rules)
    {
            var actor=w.Characters[n];var state=actor.Stamina!;
            if (!state.Resting || actor.Health == 0 || CombatActions.Active(w, actor.Id) is not null || BoardBattleActions.Participant(w, actor.Id)) return;
            int value = Math.Min(rules.Maximum, state.Current + StaminaCalculator.Recovery(w, actor, rules));
            bool unconscious = state.Unconscious && value <= rules.FatigueThreshold;
            int health = Math.Min(100, actor.Health + StaminaCalculator.HealthRecovery(w, actor, rules));
        DemoMindsetActions.Recover(w, n);
        actor = DemoInjuries.Rest(w, w.Characters[n]);
            bool resting = rules.HealthRecoveryPerTick > 0 ? unconscious || value < rules.Maximum || health < 100
                : state.Unconscious ? unconscious : value < rules.Maximum;
        resting |= TimeActions.NeedsApRest(w, actor.Id) || DemoMindsetActions.NeedsRest(w, actor);
        if (TrueQiRecovery(w, actor) is { } qi && qi.Before != qi.Next)
        {
            var cultivation = actor.MortalCultivation!;
            actor = actor with { MortalCultivation = cultivation with { DemoLife = cultivation.DemoLife! with { TrueQi = qi.Next } } };
            resting |= qi.Next > qi.Before && qi.Next < qi.Maximum;
            ActionExecutor.Emit(w, "stamina:" + actor.Id, qi.Next > qi.Before ? "RestTrueQiRecovered" : "RestTrueQiClamped",
                FormattableString.Invariant($"{actor.Id}:{qi.Before}->{qi.Next}"));
        }
        if (SpiritRecovery(w, actor) is { } spirit && spirit.Before != spirit.Next)
        {
            var cultivation = actor.MortalCultivation!;
            actor = actor with { MortalCultivation = cultivation with { DemoLife = cultivation.DemoLife! with { SpiritEnergy = spirit.Next } } };
            resting |= spirit.Next > spirit.Before && spirit.Next < spirit.Maximum;
            ActionExecutor.Emit(w, "stamina:" + actor.Id, spirit.Next > spirit.Before ? "RestSpiritEnergyRecovered" : "RestSpiritEnergyClamped",
                FormattableString.Invariant($"{actor.Id}:{spirit.Before}->{spirit.Next}"));
        }
            resting |= DemoInjuries.NeedsRest(actor);
            w.Characters[n] = actor with { Health = health, Stamina = state with { Current = value, Unconscious = unconscious, Resting = resting } };
            if(!resting)EventDecisions.Request(w,actor.Id,DecisionTrigger.RestCompleted);
            if (health != actor.Health) ActionExecutor.Emit(w, "stamina:" + actor.Id, "RestHealthRecovered", $"{actor.Id}:{actor.Health}->{health}");
            ActionExecutor.Emit(w, "stamina:" + actor.Id, "RestRecovered", $"{actor.Id}:{state.Current}->{value}");
    }
    internal static void ValidateWorld(WorldState w)
    {
        if (w.StaminaRules is not { } r)
        {
            if (w.Characters.Any(c => c.Stamina is not null)) throw new InvalidDataException("Stamina requires rules");
            return;
        }
        if (r.HealthRecoveryPerTick is < 0 or > 100 || r.Maximum != 100 || r.FatigueThreshold <= 0 || r.FatigueThreshold >= r.Maximum || r.ActivityCost <= 0 || r.ActivityCost >= r.Maximum ||
            !double.IsFinite(r.FatigueMultiplier) || r.FatigueMultiplier is < 0 or > 1 ||
            new[] { r.OutdoorRecovery, r.OrdinaryRecovery, r.HomeBedRecovery, r.UnconsciousRecovery }.Any(v => v <= 0 || v > r.Maximum) ||
            w.Characters.Any(c => c.Stamina is not { } s || s.Current < 0 || s.Current > r.Maximum ||
                (s.Unconscious && (!s.Resting || s.Current > r.FatigueThreshold)) || (s.Current == 0 && !s.Unconscious)))
            throw new InvalidDataException("Invalid stamina state or rules");
    }
}




