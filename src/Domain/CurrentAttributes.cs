namespace Cultivation.Domain;

public static class CurrentAttributeCalculator
{
    public static long Value(WorldState world, CharacterState actor, MortalAttribute attribute) =>
        attribute == MortalAttribute.Comprehension && world.DemoAttributes?.InnateComprehension == true
            ? actor.MortalCultivation!.BaseAttributes.GetValueOrDefault(attribute)
            : Value(actor, attribute);

    public static long Value(CharacterState actor, MortalAttribute attribute)
    {
        var state = actor.MortalCultivation ?? throw new InvalidOperationException("Missing mortal attributes");
        long value = checked(state.BaseAttributes.GetValueOrDefault(attribute) + state.AttributeGrowth.GetValueOrDefault(attribute));
        foreach (var source in actor.CurrentAttributeModifiers.Values)
            value = checked(value + source.GetValueOrDefault(attribute));
        return Math.Max(0, value);
    }
}
