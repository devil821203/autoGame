using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class EquipmentProtection
{
    public static bool IsProtected(CharacterState actor, string equipmentId) =>
        actor.ProtectedEquipment?.Contains(equipmentId, StringComparer.Ordinal) == true;

    internal static bool IsOwnedInstance(WorldState world, CharacterState actor, string id) =>
        (world.LifeSystem?.Equipment.Any(equipment => equipment.Id == id) == true ||
         world.EquipmentDurability?.LegacyWeapons.Any(equipment => equipment.Id == id) == true) &&
        Inventory.Balance(world, actor.Id, id) == 1;

    internal static bool Blocks(CharacterState actor, ActionIntent intent, bool autonomous)
    {
        if (actor.ProtectedEquipment is not { Count: > 0 }) return false;
        return intent.Kind switch
        {
            ActionKind.Transfer or ActionKind.Sell or ActionKind.PlaceMarketSell or ActionKind.SettlementSell or
                ActionKind.ExternalMarketSell => IsProtected(actor, intent.ResourceId),
            ActionKind.SettlementBarter => intent.BarterPayment is { } payment && IsProtected(actor, payment.Item),
            ActionKind.UnequipCraftedItem => autonomous && IsProtected(actor, intent.ResourceId),
            ActionKind.UnequipWeapon => autonomous && actor.EquippedWeaponId is { } id && IsProtected(actor, id),
            _ => false
        };
    }
}
