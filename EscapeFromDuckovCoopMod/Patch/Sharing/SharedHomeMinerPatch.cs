using Duckov.Bitcoins;
using Duckov.UI;
using UnityEngine.EventSystems;

namespace EscapeFromDuckovCoopMod;

[HarmonyPatch(typeof(BitcoinMiner), "UpdateWork")]
internal static class SharedHomeMinerChangedPatch
{
    private static bool Prefix() => !SharedHomeMiner.VisitReadOnly;
    private static void Postfix(BitcoinMiner __instance) => SharedHomeMiner.Track(__instance);
}

[HarmonyPatch(typeof(BitcoinMiner), "Save")]
internal static class SharedHomeMinerSavePatch
{
    private static bool Prefix() => !SharedHomeSave.OverlayActive && !SharedHome.Reloading && !SharedHomeMiner.VisitReadOnly;
}

[HarmonyPatch(typeof(BitcoinMiner), "CreateCoin")]
internal static class SharedHomeMinerProductionPatch
{
    private static bool Prefix(ref UniTask __result)
    {
        if (!SharedHome.Guest) return true;
        __result = UniTask.CompletedTask;
        return false;
    }
}

[HarmonyPatch(typeof(SlotDisplay), "get_Editable")]
internal static class SharedHomeMinerSlotEditPatch
{
    private static void Postfix(SlotDisplay __instance, ref bool __result)
    {
        if ((SharedHome.Guest || SharedHomeMiner.VisitReadOnly) && BitcoinMiner.Instance && __instance.Target?.Master == BitcoinMiner.Instance.Item) __result = false;
    }
}

[HarmonyPatch(typeof(InventoryDisplay), "get_Editable")]
internal static class SharedHomeMinerInventoryEditPatch
{
    private static void Postfix(InventoryDisplay __instance, ref bool __result)
    {
        if ((SharedHome.Guest || SharedHomeMiner.VisitReadOnly) && BitcoinMiner.Instance && __instance.Target == BitcoinMiner.Instance.Item?.Inventory) __result = false;
    }
}

[HarmonyPatch]
internal static class SharedHomeMinerTransferPatch
{
    private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
    {
        foreach (var name in new[] { "OnMinerSlotEntryDoubleClicked", "OnMinerInventoryEntryDoubleClicked" })
            yield return AccessTools.Method(typeof(BitcoinMinerView), name);
    }
    private static bool Prefix() => !SharedHome.Guest && !SharedHomeMiner.VisitReadOnly;
}

[HarmonyPatch(typeof(BitcoinMinerView), "OnPlayerItemsDoubleClicked")]
internal static class SharedHomeMinerInstallPatch
{
    private static bool Prefix(InventoryDisplay __0, InventoryEntry __1, PointerEventData __2)
    {
        if (SharedHomeMiner.VisitReadOnly) return false;
        if (!SharedHome.Guest) return true;
        if (__0 && __1 && __2?.button == PointerEventData.InputButton.Left &&
            __1.Content && __1.Content.InInventory == __0.Target)
            SharedHomeMiner.RequestInstall(__1.Content).Forget();
        return false;
    }
}

[HarmonyPatch(typeof(SlotDisplay), nameof(SlotDisplay.OnDrop))]
internal static class SharedHomeMinerDropPatch
{
    private static bool Prefix(SlotDisplay __instance, PointerEventData __0)
    {
        if (!SharedHome.Guest && !SharedHomeMiner.VisitReadOnly) return true;
        var miner = BitcoinMiner.Instance;
        if (!miner || !miner.Item || __instance.Target?.Master != miner.Item) return true;
        // Consume only a drop on the miner. Leave the item in place until the authoritative reply.
        if (!SharedHomeMiner.VisitReadOnly && __0 != null && !__0.used &&
            __0.button == PointerEventData.InputButton.Left && __0.pointerDrag)
        {
            var source = __0.pointerDrag.GetComponent<IItemDragSource>();
            if (source != null && source.IsEditable())
            {
                __0.Use();
                SharedHomeMiner.RequestInstall(source.GetItem(), __instance.Target).Forget();
            }
        }
        return false;
    }
}
