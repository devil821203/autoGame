using Cultivation.Domain;

namespace Cultivation.AI;

public sealed record LifeObservation(CharacterState Actor,long Tick,DecisionSource Source,
    IReadOnlyDictionary<string,long> Stock,IReadOnlyList<CharacterState> PresentPatients,
    IReadOnlyList<LifeRecipe> Recipes,IReadOnlyList<CraftedEquipment> OwnedEquipment,
    SpecialMedicine? ExceptionalOintment = null)
{
    public IReadOnlyList<SpecialMedicine>? GradedOintments { get; init; }
    public ResourceMedicine? TrueQiTonic { get; init; }
    public decimal TrueQiCapacity { get; init; }
    public ResourceMedicine? SpiritTonic { get; init; }
    public decimal SpiritCapacity { get; init; }
    public string? UnavailableRecipeId { get; init; }
    public IReadOnlyDictionary<string, long>? ProcessingStockTargets { get; init; }
}
public static class LifeUtility
{
    private static bool NeedsTreatment(CharacterState patient) =>
        patient.SeverelyInjured || patient.DemoInjuries?.Any(injury => injury.NeedsTreatment) == true;

    public static IEnumerable<ScoredAction> Evaluate(LifeObservation o)
    {
        var a=o.Actor;
        ScoredAction Offer(ActionKind kind,string target,string item,double score,string why)=>new(
            new($"life-ai:{a.Id}:{o.Tick}:{kind}:{item}",a.Id,target,item,1,0,o.Source,kind),score,why);
        if(NeedsTreatment(a))yield return Offer(ActionKind.TreatSevereInjury,a.Id,"severe-injury",100,"自身重傷，優先評估醫術療程與材料");
        foreach(var p in o.PresentPatients.Where(p=>p.Id==a.Id||!p.Hostile&&p.OrganizationId==a.OrganizationId))
        {
            if(NeedsTreatment(p))yield return Offer(ActionKind.TreatSevereInjury,p.Id,"severe-injury",20*a.SocialWeight,"依同地可見重傷需求協助治療");
            else if(p.Health is >0 and <80)yield return Offer(ActionKind.MedicalTreatment,p.Id,"herb",(100-p.Health)*a.SocialWeight/5,"依同地可見缺血與社交偏好提供醫療");
        }
        if(a.Health is >0 and <70)
        {
            if (o.Stock.GetValueOrDefault("ointment") > 0)
                yield return Offer(ActionKind.UseMedicine,a.Id,"ointment",(100-a.Health)/3.0,"自用現有藥膏恢復生命");
            else
            {
                var alternatives = (o.GradedOintments ?? []).Concat(o.ExceptionalOintment is { } exceptional ? [exceptional] : []);
                int missing = 100 - a.Health;
                var suitable = alternatives.Where(item => o.Stock.GetValueOrDefault(item.ItemId) > 0)
                    .OrderByDescending(item => Math.Min(item.HealthRestored, missing)).ThenBy(item => item.HealthRestored)
                    .ThenBy(item => item.ItemId, StringComparer.Ordinal).FirstOrDefault();
                if (suitable is not null)
                    yield return Offer(ActionKind.UseMedicine, a.Id, suitable.ItemId, missing / 3.0, "自用已持有且適合氣血缺口的藥膏");
            }
        }
        if (o.TrueQiTonic is { } tonic && o.Stock.GetValueOrDefault(tonic.ItemId) > 0 &&
            a.MortalCultivation?.DemoLife?.TrueQi is { } current && o.TrueQiCapacity - current >= tonic.Amount)
            yield return Offer(ActionKind.UseMedicine, a.Id, tonic.ItemId, 10, "使用已持有的回炁飲補足真元");
        bool NeedsSpiritMedicine(ResourceMedicine medicine) =>
            a.MortalCultivation?.DemoLife?.SpiritEnergy is { } spirit && o.SpiritCapacity - spirit >= medicine.Amount;
        if (o.SpiritTonic is { } spiritTonic && o.Stock.GetValueOrDefault(spiritTonic.ItemId) > 0 && NeedsSpiritMedicine(spiritTonic))
            yield return Offer(ActionKind.UseMedicine, a.Id, spiritTonic.ItemId, 10, "使用已持有的養神飲補足神元");
        bool SlotAvailable(string equipmentSlot) =>
            (equipmentSlot != "two-handed-weapon" || EquipmentSlots.Equipped(a, EquipmentSlot.OffHand) is null) &&
            (equipmentSlot != "off-hand" || !o.OwnedEquipment.Any(gear => gear.Id == a.CraftedWeaponId && gear.Slot == "two-handed-weapon")) &&
            EquipmentSlots.Destinations(equipmentSlot).Any(slot => EquipmentSlots.Equipped(a, slot) is null);

        foreach(var g in o.OwnedEquipment)
            if (!EquipmentSlots.Contains(a, g.Id) && SlotAvailable(g.Slot))
                yield return Offer(ActionKind.EquipCraftedItem,a.Id,g.Id,8*a.CombatDrive,"穿用已持有裝備提升安全，不消耗新材料");
        foreach(var r in o.Recipes)
        {
            if (r.ManualOnly || r.Id == o.UnavailableRecipeId) continue;
            bool graded = o.GradedOintments?.Any(grade => grade.ItemId == r.Output) == true;
            bool qiMedicine = o.TrueQiTonic?.ItemId == r.Output;
            bool spiritMedicine = o.SpiritTonic?.ItemId == r.Output;
            if (qiMedicine && a.MortalCultivation?.DemoLife?.TrueQi is null ||
                spiritMedicine && !NeedsSpiritMedicine(o.SpiritTonic!)) continue;
            if ((graded || qiMedicine || spiritMedicine) &&
                o.Stock.GetValueOrDefault("ointment") < (o.Recipes.FirstOrDefault(recipe => recipe.Output == "ointment")?.DesiredStock ?? 2))
                continue;
            long stockTarget = r.DesiredStock ?? (r.Output == "ointment" ? 2 : 1);
            if (r.DesiredStock is not null)
                stockTarget = Math.Max(stockTarget, o.ProcessingStockTargets?.GetValueOrDefault(r.Output) ?? 0);
            bool need=r.Slot=="weapon"?a.EquippedWeaponId is null&&a.CraftedWeaponId is null&&!o.OwnedEquipment.Any(g=>g.Slot=="weapon"):
                r.Slot=="armor"?a.EquippedArmorId is null&&!o.OwnedEquipment.Any(g=>g.Slot=="armor"):
                r.Slot is { } slot ? SlotAvailable(slot) && !o.OwnedEquipment.Any(g => g.Slot == slot) :
                o.Stock.GetValueOrDefault(r.Output) + (r.CookingGrades?.Sum(grade => o.Stock.GetValueOrDefault(grade.ItemId)) ?? 0) < stockTarget;
            if(!need||r.Inputs.Any(p=>o.Stock.GetValueOrDefault(p.Key)<p.Value))continue;
            double benefit=r.Slot is not null?(4*a.CombatDrive+a.GrowthWeight):(2*a.Caution+a.GrowthWeight);
            string reason = r.DesiredStock is null ? "依自身備藥／裝備缺口、材料、風險及工期評估生活製作" :
                "依既有原料、備料需求與工期評估加工";
            yield return Offer(ActionKind.CraftLifeItem,a.Id,r.Id,benefit/r.Ticks,reason);
        }
    }
}
