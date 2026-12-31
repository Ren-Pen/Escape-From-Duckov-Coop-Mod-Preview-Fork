using Duckov.UI;
using Duckov.Utilities;
using ItemStatsSystem;
using System.Reflection;

namespace EscapeFromDuckovCoopMod;

// The game's filtered handlers hide and recycle the entire grid on every
// notification. Keep the live page and reconcile it by inventory slot instead.
[HarmonyPatch(typeof(InventoryDisplay))]
internal static class SharedStorageFilterPatch
{
    private static readonly FieldInfo Indices = AccessTools.Field(typeof(InventoryDisplay), "cachedIndexesToDisplay");
    private static readonly FieldInfo Entries = AccessTools.Field(typeof(InventoryDisplay), "entries");
    private static readonly FieldInfo Capacity = AccessTools.Field(typeof(InventoryDisplay), "cachedCapacity");
    private static readonly FieldInfo PageSize = AccessTools.Field(typeof(InventoryDisplay), "itemsEachPage");
    private static readonly FieldInfo Pool = AccessTools.Field(typeof(InventoryDisplay), "_entryPool");
    private static readonly FieldInfo Parent = AccessTools.Field(typeof(InventoryDisplay), "entriesParent");
    private static readonly MethodInfo RefreshCapacity = AccessTools.Method(typeof(InventoryDisplay), "RefreshCapacityText");
    private static readonly MethodInfo CacheIndices = AccessTools.Method(typeof(InventoryDisplay), "CacheIndexesToDisplay");
    private static readonly MethodInfo RefreshGrid = AccessTools.Method(typeof(InventoryDisplay), "RefreshGridLayoutPreferredHeight");
    private static bool _warned;

    [HarmonyPrefix, HarmonyPatch("OnTargetContentChanged")]
    private static bool Content(InventoryDisplay __instance, Inventory __0, int __1) =>
        RunOriginal(__instance, __0, __1);

    [HarmonyPrefix, HarmonyPatch("OnTargetSorted")]
    private static bool Sorted(InventoryDisplay __instance, Inventory __0) =>
        RunOriginal(__instance, __0, null);

    private static bool RunOriginal(InventoryDisplay view, Inventory inventory, int? position)
    {
        if (!view || view.filter == null || !ReferenceEquals(view.Target, inventory) ||
            !SharedHomeStorage.IsShared(inventory) || inventory.Loading || !view.isActiveAndEnabled)
            return true;

        try
        {
            if (RefreshCapacity == null || Capacity?.GetValue(view) is not int capacity || capacity != inventory.Capacity ||
                Indices?.GetValue(view) is not List<int> indices || Entries?.GetValue(view) is not List<InventoryEntry> entries)
                return true;

            // A stack update or an item outside the category never changes
            // pagination. This is also safe during a native asynchronous load.
            if (position is int slot && slot >= 0 && slot < capacity)
            {
                bool visible = indices.BinarySearch(slot) >= 0;
                if (visible == view.filter(inventory.GetItemAt(slot)))
                {
                    RefreshCapacity.Invoke(view, null);
                    if (!visible) return false;
                    foreach (var entry in entries)
                    {
                        if (entry.Index != slot) continue;
                        entry.Setup(view, slot, entry.Disabled);
                        break;
                    }
                    return false;
                }
            }
            else if (SameSlots(view, inventory, indices))
            {
                RefreshCapacity.Invoke(view, null);
                foreach (var entry in entries) RefreshChanged(view, inventory, entry);
                return false;
            }

            return !TryUpdatePage(view, inventory, indices, entries);
        }
        catch (Exception error)
        {
            if (!_warned) Debug.LogWarning($"[StorageFilter] Falling back to the game's grid reload: {error}");
            _warned = true;
            return true;
        }
    }

    private static bool TryUpdatePage(InventoryDisplay view, Inventory inventory, List<int> indices,
        List<InventoryEntry> entries)
    {
        // LoadEntriesTask enumerates the cached list across frames. Never
        // mutate it while the old page is only partially constructed.
        if (PageSize?.GetValue(view) is not int size || size <= 0 || CacheIndices == null || RefreshGrid == null ||
            Pool?.GetValue(view) is not PrefabPool<InventoryEntry> pool ||
            Parent?.GetValue(view) is not Transform parent || !parent)
            return false;

        int first = view.UsePages ? view.SelectedPage * size : 0;
        int count = view.UsePages ? Math.Min(size, indices.Count - first) : indices.Count;
        if (entries.Count != count) return false;
        for (int i = 0; i < count; i++)
            if (!entries[i] || !ReferenceEquals(entries[i].Master, view) || entries[i].Index != indices[first + i])
                return false;

        RefreshCapacity.Invoke(view, null);
        CacheIndices.Invoke(view, null); // Includes native page clamping and page button updates.
        RefreshGrid.Invoke(view, null);
        first = view.UsePages ? view.SelectedPage * size : 0;
        int end = view.UsePages ? Math.Min(first + size, indices.Count) : indices.Count;

        // Both sequences are in physical slot order. Release only entries
        // leaving the page, then insert new cells before the next survivor.
        int cursor = end - 1;
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            var entry = entries[i];
            while (cursor >= first && indices[cursor] > entry.Index) cursor--;
            if (cursor >= first && indices[cursor] == entry.Index) continue;
            entries.RemoveAt(i);
            pool.Release(entry);
        }
        for (int i = first; i < end; i++)
        {
            int offset = i - first;
            int index = indices[i];
            if (offset < entries.Count && entries[offset].Index == index)
            {
                RefreshChanged(view, inventory, entries[offset]);
                continue;
            }
            var entry = pool.Get(parent);
            entry.Setup(view, index, false);
            if (offset < entries.Count)
                entry.transform.SetSiblingIndex(entries[offset].transform.GetSiblingIndex());
            entries.Insert(offset, entry);
        }
        return true;
    }

    private static bool SameSlots(InventoryDisplay view, Inventory inventory, List<int> indices)
    {
        int next = 0;
        for (int i = 0; i < inventory.Capacity; i++)
        {
            if (!view.filter(inventory.GetItemAt(i))) continue;
            if (next >= indices.Count || indices[next++] != i) return false;
        }
        return next == indices.Count;
    }

    private static void RefreshChanged(InventoryDisplay view, Inventory inventory, InventoryEntry entry)
    {
        int index = entry.Index;
        if (!ReferenceEquals(entry.Item, inventory.GetItemAt(index)) || SharedStorageBatch.AppliedInPlace(inventory, index))
            entry.Setup(view, index, entry.Disabled);
    }
}
