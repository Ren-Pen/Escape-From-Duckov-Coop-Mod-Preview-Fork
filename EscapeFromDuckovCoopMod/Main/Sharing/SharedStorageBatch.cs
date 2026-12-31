using ItemStatsSystem;
using System.Reflection;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace EscapeFromDuckovCoopMod;

// Scoped to a synchronous player-storage sort or authoritative snapshot only.
// Never defer across frames, ordinary transfers, or changes to nested inventories.
internal sealed class SharedStorageBatch : IDisposable
{
    [ThreadStatic] private static Inventory _active;
    [ThreadStatic] private static SharedStorageBatch _refreshing;
    private static readonly FieldInfo Sorted = AccessTools.Field(typeof(Inventory), "onInventorySorted");
    private static readonly MethodInfo RefreshCapacity = AccessTools.Method(typeof(Duckov.UI.InventoryDisplay), "RefreshCapacityText");
    private readonly Inventory _inventory;
    private readonly bool _remote;
    private readonly Stopwatch _timer = Stopwatch.StartNew();
    private bool[] _matched;
    private int _reused, _moved, _changed;

    internal static bool Active(Inventory inventory) => ReferenceEquals(_active, inventory) && !ReferenceEquals(inventory, null);

    internal SharedStorageBatch(Inventory inventory, bool remote)
    {
        _inventory = inventory;
        _remote = remote;
        // CachedWeight expects a value even if a callback queries it mid-sort.
        _ = inventory.CachedWeight;
        if (remote && Sorted != null) inventory.Loading = true;
        _active = inventory;
    }

    internal void Changed() => _changed++;
    internal bool Matched(int slot) => _matched != null && _matched[slot];

    // ApplySnapshot can mutate an existing item without changing its reference.
    // Expose the match result only during the synchronous display notification.
    internal static bool AppliedInPlace(Inventory inventory, int slot) =>
        _refreshing != null && ReferenceEquals(_refreshing._inventory, inventory) && !_refreshing.Matched(slot);

    // Compare the exact wire representation, including nested items, wear and
    // mod data. Only the top-level local search flag is irrelevant to storage.
    private static string Key(NetDataWriter writer, ItemSnapshot snapshot)
    {
        writer.Reset();
        ItemTool.WriteItemSnapshot(writer, SharedHomeStorageOperations.WithoutRootInspection(snapshot));
        return Convert.ToBase64String(writer.Data, 0, writer.Length);
    }

    internal void MatchExisting(LootSlotSnapshot[] slots)
    {
        var content = _inventory.Content;
        if (Sorted == null || slots.Length != _inventory.Capacity || content.Count > slots.Length) return;

        // Plan all swaps on a copy before touching the inventory. Each source
        // can be used once, even with many identical stacks or empty slots.
        var layout = new Item[slots.Length];
        content.CopyTo(layout);
        var matched = new bool[slots.Length];
        var wanted = new string[slots.Length];
        var positions = new Dictionary<Item, int>();
        var available = new Dictionary<string, Queue<Item>>(StringComparer.Ordinal);
        var writer = new NetDataWriter();
        try
        {
            for (var i = 0; i < slots.Length; i++)
            {
                var slot = slots[i];
                if (slot.HasItem && slot.Item.TypeId != 0 && slot.Item.Stack > 0)
                    wanted[i] = Key(writer, slot.Item);
                var item = layout[i];
                if (!item) continue;
                if (!ReferenceEquals(item.InInventory, _inventory)) return;
                var key = Key(writer, ItemTool.MakeSnapshot(item));
                if (key == wanted[i])
                {
                    matched[i] = true;
                    continue;
                }
                positions.Add(item, i);
                if (!available.TryGetValue(key, out var queue)) available.Add(key, queue = new Queue<Item>());
                queue.Enqueue(item);
            }
        }
        catch (Exception ex)
        {
            // A custom item could not be snapshotted. Use the regular apply path.
            Debug.LogWarning($"[StorageBatch] match skipped: {ex.Message}");
            return;
        }

        var length = content.Count;
        for (var i = 0; i < slots.Length; i++)
        {
            if (matched[i]) { _reused++; continue; }
            if (wanted[i] == null || !available.TryGetValue(wanted[i], out var queue) || queue.Count == 0) continue;
            var item = queue.Dequeue();
            var from = positions[item];
            if (i != from)
            {
                var displaced = layout[i];
                layout[from] = displaced;
                if (displaced) positions[displaced] = from;
                layout[i] = item;
                length = Math.Max(length, i + 1);
                _moved++;
            }
            matched[i] = true;
            _reused++;
        }

        // Same inventory, same objects and parents. Actual additions, removals
        // and stack changes still go through LootNet's normal item lifecycle.
        if (_moved > 0)
        {
            while (length > 0 && !layout[length - 1]) length--;
            if (content.Count > length) content.RemoveRange(length, content.Count - length);
            while (content.Count < length) content.Add(null);
            for (var i = 0; i < length; i++) content[i] = layout[i];
        }
        _matched = matched;
    }

    internal static bool CanRefreshDisplays => Sorted != null;

    // InventoryDisplay skips all per-slot events while Loading. Use the game's
    // post-sort notification once after a batch, without actually sorting it.
    internal static void RefreshDisplays(Inventory inventory)
    {
        if (!inventory || inventory.Loading || Sorted?.GetValue(inventory) is not Action<Inventory> sorted) return;
        foreach (var handler in sorted.GetInvocationList())
        {
            try
            {
                ((Action<Inventory>)handler)(inventory);
                if (handler.Target is Duckov.UI.InventoryDisplay display && display)
                    RefreshCapacity?.Invoke(display, null);
            }
            catch (Exception error)
            {
                // A stale view must not invalidate an already committed transaction.
                Debug.LogWarning($"[StorageBatch] display refresh failed: {error}");
            }
        }
    }

    public void Dispose()
    {
        if (!Active(_inventory)) return;
        _active = null;
        // Both callers enter only when Loading is false. Also recover on an
        // exception inside the game's native sort.
        _inventory.Loading = false;
        if (!_remote || _changed > 0) _inventory.RecalculateWeight();
        if (_remote && (_moved > 0 || _changed > 0))
        {
            var previous = _refreshing;
            _refreshing = this;
            try { RefreshDisplays(_inventory); }
            finally { _refreshing = previous; }
        }
        CoopSessionLog.Write("StorageBatch", $"action={(_remote ? "apply" : "sort")} capacity={_inventory.Capacity} " +
                  $"reused={_reused} swaps={_moved} changed={_changed} ms={_timer.Elapsed.TotalMilliseconds:F1}");
    }
}
