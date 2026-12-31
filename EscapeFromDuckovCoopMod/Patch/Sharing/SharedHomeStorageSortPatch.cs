using ItemStatsSystem;

namespace EscapeFromDuckovCoopMod;

[HarmonyPatch(typeof(Inventory), nameof(Inventory.Sort), new Type[0])]
internal static class SharedHomeStorageSortPatch
{
    private static bool Prefix(Inventory __instance, ref SharedStorageBatch __state)
    {
        if (NetService.Instance?.networkStarted != true || !ReferenceEquals(__instance, PlayerStorage.Inventory)) return true;
        var shared = SharedHomeStorage.IsShared(__instance);
        if (shared && SharedHome.Guest)
        {
            // Never run a local sort against the host's storage, even during a reload.
            if (SharedHomeStorage.Hold(__instance)) SharedHome.Request("storageSort", new { });
            return false;
        }
        if (__instance.Loading || PlayerStorage.Loading || SharedStorageBatch.Active(__instance)) return true;
        __state = new SharedStorageBatch(__instance, remote: false);
        if (shared) SharedHomeStorage.BeginSort();
        return true;
    }

    private static Exception Finalizer(Exception __exception, SharedStorageBatch __state)
    {
        if (__state != null)
        {
            try { __state.Dispose(); }
            finally { if (SharedHomeStorage.Sorting) SharedHomeStorage.EndSort(); }
        }
        return __exception;
    }
}

[HarmonyPatch(typeof(Inventory), nameof(Inventory.RecalculateWeight))]
internal static class StorageWeightPatch
{
    private static bool Prefix(Inventory __instance) => !SharedStorageBatch.Active(__instance);
}
