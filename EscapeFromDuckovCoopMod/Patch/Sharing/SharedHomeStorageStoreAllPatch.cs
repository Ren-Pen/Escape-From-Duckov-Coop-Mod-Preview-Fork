using Duckov.UI;
using ItemStatsSystem;
using System.Reflection;

namespace EscapeFromDuckovCoopMod;

[HarmonyPatch(typeof(LootView), "OnStoreAllButtonClicked")]
internal static class SharedHomeStorageStoreAllPatch
{
    private static bool Prefix(LootView __instance)
    {
        if (!SharedHome.Guest || SharedHome.Applying || !SharedHomeStorage.IsShared(__instance.TargetInventory)) return true;
        SharedHomeStorageStoreAll.Request().Forget();
        return false;
    }
}

[HarmonyPatch]
internal static class SharedHomeTransactionInputPatch
{
    private static IEnumerable<MethodBase> TargetMethods() => new[]
    {
        AccessTools.Method(typeof(InventoryEntry), nameof(InventoryEntry.OnDrop)),
        AccessTools.Method(typeof(InventoryEntry), nameof(InventoryEntry.OnPointerClick)),
        AccessTools.Method(typeof(InventoryEntry), "OnItemDisplayPointerClicked"),
        AccessTools.Method(typeof(InventoryEntry), "OnDropItemButton"),
        AccessTools.Method(typeof(InventoryEntry), "OnUseItemButton"),
        AccessTools.Method(typeof(InventoryEntry), "OnFastPick"),
        AccessTools.Method(typeof(InventoryEntry), "OnDisplayDoubleClicked"),
        AccessTools.Method(typeof(InventoryEntry), nameof(InventoryEntry.IsEditable))
    };

    // Only block user gestures. Blocking Item.Detach or native inventory
    // callbacks here would also block the receipt itself.
    private static bool Prefix() => !SharedHome.Guest || SharedHome.Applying ||
        (!SharedHomeInventoryTransaction.Busy && !SharedHomeStorageStoreAll.Pending);
}

[HarmonyPatch]
internal static class SharedHomeStorageStoreAllSendPatch
{
    private static IEnumerable<MethodBase> TargetMethods() => new[]
    {
        AccessTools.Method(typeof(ItemUtilities), nameof(ItemUtilities.SendToPlayerStorage)),
        AccessTools.Method(typeof(PlayerStorage), nameof(PlayerStorage.Push))
    };

    [HarmonyPriority(Priority.First)]
    private static bool Prefix() => !SharedHome.Guest || SharedHome.Applying || !SharedHomeStorageStoreAll.Pending;
}
