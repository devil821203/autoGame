using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoCombatMedicine
{
    public static int BleedingPowderBonus(WorldState world, CharacterState actor)
    {
        if (world.CombatRules?.DemoChannels?.Medicine is not { } rules || world.LifeSkillRules is not { } life ||
            world.DemoAttributes is not { } attributes ||
            actor.MortalCultivation is not ({ Awakening: QiAwakeningStage.Awakened } or
                { Stage: CultivationStage.Cultivator or CultivationStage.Divinity or CultivationStage.Immortal }))
            return 0;
        var efficiency = attributes.Attributes.Single(attribute => attribute.Id == DemoAttribute.SpiritEfficiency);
        decimal effective = DemoAttributeCalculator.Value(world, actor, efficiency).EffectiveValue;
        decimal points = Math.Clamp(decimal.Floor(effective) - rules.SpiritEfficiencyReference, 0, rules.MaximumBonusPercent);
        decimal percent = Math.Min(rules.MaximumBonusPercent, points * rules.BonusPercentPerPoint);
        return (int)(life.BleedingPowderHealing * percent / 100);
    }

    internal static bool ValidBonus(WorldState world, MedicineEffect effect)
    {
        if (effect.BonusHealing == 0) return true;
        if (effect.BonusHealing < 0 || world.CombatRules?.DemoChannels?.Medicine is not { } rules ||
            world.LifeSkillRules is not { } life ||
            effect.BonusHealing > (long)life.BleedingPowderHealing * rules.MaximumBonusPercent / 100)
            return false;
        return world.Events.Count(item => item.ActionId == effect.Id && item.Kind == "BoardMedicineAmplified" &&
            item.Detail == $"{effect.ActorId}|{effect.BonusHealing}") == 1 &&
            world.Ledger.Count(entry => entry.ActionId == effect.Id && entry.From == effect.ActorId && entry.To == "consumed" &&
                entry.ResourceId == "bleeding-powder" && entry.Reason == "MedicineConsumed" && entry.Quantity == 1) == 1;
    }
}
