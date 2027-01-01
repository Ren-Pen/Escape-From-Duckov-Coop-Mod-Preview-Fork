using Duckov.UI;
using ItemStatsSystem;

namespace EscapeFromDuckovCoopMod;

[HarmonyPatch(typeof(ItemDecomposeView), "OnDecomposeButtonClick")]
internal static class SharedHomeDecompositionClickPatch
{
    private static bool Prefix(ItemDecomposeView __instance) => !SharedHome.Active ||
        (!SharedHomeInventoryTransaction.Busy && SharedHomeViews.CheckSelection(__instance));
}

[HarmonyPatch(typeof(DecomposeDatabase), nameof(DecomposeDatabase.Decompose))]
internal static class SharedHomeDecompositionPatch
{
    private static bool Prefix(Item item, int count, ref UniTask<bool> __result, out bool __state)
    {
        __state = false;
        if (!SharedHome.Active) return true;
        if (SharedHome.Guest)
        {
            __result = SharedHomeDecomposition.Request(item, count);
            return false;
        }
        if (!item || !SharedHomeStorage.IsShared(item.InInventory)) return true;
        // Native host decomposition may await asset creation with the input
        // still in the same slot. Exclude that exact item from guest requests.
        __state = SharedHomeDecomposition.BeginLocal(item);
        if (__state) return true;
        __result = UniTask.FromResult(false);
        return false;
    }

    private static void Postfix(Item item, bool __state, ref UniTask<bool> __result)
    {
        if (__state) __result = SharedHomeDecomposition.EndLocal(item, __result);
    }
}
