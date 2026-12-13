using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoBreakthroughActions
{
    private const string ResourceId = "first-realm";

    public static ActionIntent Intent(WorldState world, string id) =>
        new(id, world.ControlledCharacterId, world.ControlledCharacterId, ResourceId,
            1, 0, DecisionSource.Player, ActionKind.FirstRealmBreakthrough);

    internal static void EnableFresh(WorldState world, GameConfiguration config)
    {
        var rules = config.Read<DemoCultivationLifeRules>(DemoCultivationLifeRules.ConfigurationPath);
        rules.Validate();
        world.Time!.DemoLifeRules = rules;
        world.Time.DemoVitalityRules = config.Read<DemoVitalityRules>(DemoVitalityRules.ConfigurationPath);
        world.Time.Costs[ActionKind.FirstRealmBreakthrough] = rules.AttemptActionPoints;
        const ulong lifeStream = 0xBDF880793F82BC85;
        var random = new SeededRandom((world.HexMap!.Regional!.Seed ^ lifeStream) | 1);
        for (int i = 0; i < world.Characters.Count; i++)
        {
            var actor = world.Characters[i];
            if (actor.MortalCultivation is not { } state) continue;
            int age = rules.MinimumAge + (int)(random.NextUInt32() % (uint)(rules.MaximumAge - rules.MinimumAge + 1));
            int lifespan = rules.MortalMinimumYears +
                (int)(random.NextUInt32() % (uint)(rules.MortalMaximumYears - rules.MortalMinimumYears + 1));
            world.Characters[i] = actor with { MortalCultivation = state with { DemoLife = new(1 - age, lifespan, 0, lifespan) } };
        }
    }

    public static DemoLifeSpan? Life(WorldState world, CharacterState actor) =>
        world.Time?.DemoLifeRules is { } rules && actor.MortalCultivation is { DemoLife: { } life } state
            ? life.At(CalendarCalculator.Date(world.Clock.Tick, world.Time.Rules).Year, state.Stage, rules)
            : null;

    internal static string? Validate(WorldState world, ActionIntent intent)
    {
        if (world.Time?.DemoLifeRules is not { } rules || world.DemoAttributes is null ||
            intent.TargetId != intent.ActorId || intent.ResourceId != ResourceId || intent.Quantity != 1 ||
            intent.DurationTicks != 0 || intent.MissionId is not null)
            return "首次突破未啟用或指令無效";
        var actor = world.Characters.Single(person => person.Id == intent.ActorId);
        if (actor.MortalCultivation is not { Stage: CultivationStage.Mortal, Awakening: QiAwakeningStage.Awakened, DemoLife: not null })
            return "凡人得炁後可首次突破";
        if (actor.Health < rules.MinimumHealth || actor.SeverelyInjured || Life(world, actor) is { NaturalDeath: true } ||
            world.Scheduled.Any(work => work.Intent.ActorId == actor.Id))
            return "狀態不足，無法突破";
        return null;
    }

    internal static void Resolve(WorldState world, ActionIntent intent)
    {
        int index = world.Characters.FindIndex(actor => actor.Id == intent.ActorId);
        var actor = world.Characters[index];
        var state = actor.MortalCultivation!;
        var rules = world.Time!.DemoLifeRules!;
        var random = new SeededRandom(world.RandomState);
        decimal chance = rules.SuccessChance(state);
        bool succeeded = random.NextUInt32() / ((decimal)uint.MaxValue + 1) < chance;
        world.RandomState = random.State;
        if (succeeded)
        {
            var life = state.DemoLife!;
            state = state with { Stage = CultivationStage.Cultivator, DemoLife = life with
            {
                VitalityLimit = checked(life.VitalityLimit + rules.FirstRealmYears - life.MortalBaseYears)
            }};
            actor = actor with { MortalCultivation = state };
            var qiRule = world.DemoAttributes!.Attributes.Single(rule => rule.Id == DemoAttribute.TrueQi);
            var trueQi = DemoAttributeCalculator.Value(actor, qiRule).EffectiveValue;
            world.Characters[index] = actor with
            {
                MortalCultivation = state with { DemoLife = state.DemoLife with { TrueQi = trueQi } }
            };
        }
        else world.Characters[index] = actor with { Health = Math.Max(1, actor.Health - rules.FailureHealthCost) };
        ActionExecutor.Emit(world, intent.Id, succeeded ? "FirstRealmBreakthroughSucceeded" : "FirstRealmBreakthroughFailed",
            FormattableString.Invariant($"{actor.Id}:{chance}"));
    }
}
