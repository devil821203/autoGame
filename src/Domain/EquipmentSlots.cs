namespace Cultivation.Domain;

public enum EquipmentSlot
{
    Head, UpperBody, LowerBody, Footwear, MainHand, OffHand, AccessoryOne, AccessoryTwo
}

public sealed record EquipmentSwap(EquipmentSlot Destination, string? ExpectedItem, string? ExpectedOtherHand);

public static class EquipmentSlots
{
    // Older snapshots retain their existing source fields. The view has one entry per slot.
    public static string? Equipped(CharacterState actor, EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.MainHand => actor.CraftedWeaponId ?? actor.EquippedWeaponId,
        EquipmentSlot.UpperBody => actor.EquippedArmorId,
        _ => actor.AdditionalEquipment?.GetValueOrDefault(slot)
    };

    public static bool Contains(CharacterState actor, string id) =>
        actor.EquippedWeaponId == id || actor.CraftedWeaponId == id || actor.EquippedArmorId == id ||
        actor.AdditionalEquipment?.ContainsValue(id) == true;

    public static IReadOnlyList<EquipmentSlot> Destinations(string slot) => slot switch
    {
        "weapon" or "two-handed-weapon" => [EquipmentSlot.MainHand],
        "armor" => [EquipmentSlot.UpperBody],
        "head" => [EquipmentSlot.Head],
        "lower-body" => [EquipmentSlot.LowerBody],
        "footwear" => [EquipmentSlot.Footwear],
        "off-hand" => [EquipmentSlot.OffHand],
        "accessory" => [EquipmentSlot.AccessoryOne, EquipmentSlot.AccessoryTwo],
        _ => []
    };

    public static bool OffHandLocked(CharacterState actor, LifeSystemState life) =>
        actor.CraftedWeaponId is { } id && life.Equipment.Any(gear => gear.Id == id && gear.Slot == "two-handed-weapon");

    public static EquipmentSlot? ConflictingHand(CharacterState actor, CraftedEquipment gear, LifeSystemState life) =>
        gear.Slot == "two-handed-weapon" ? EquipmentSlot.OffHand :
        gear.Slot == "off-hand" && OffHandLocked(actor, life) ? EquipmentSlot.MainHand : null;
}
