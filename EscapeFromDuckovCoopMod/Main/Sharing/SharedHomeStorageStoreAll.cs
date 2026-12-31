using Duckov;
using ItemStatsSystem;
using ItemStatsSystem.Data;

namespace EscapeFromDuckovCoopMod;

internal static class SharedHomeStorageStoreAll
{
    internal static bool Pending { get; private set; }

    internal static async UniTaskVoid Request()
    {
        if (Pending || SharedHomeInventoryTransaction.Busy || !SharedHomeStorage.CanTransfer ||
            !SharedHomeLoadouts.Ready || !SharedHomeSafeInventory.Ready) return;
        Pending = true;
        try
        {
            var plan = new DepositPlan(CharacterMainControl.Main.CharacterItem.Inventory);
            if (!plan.FirstItem) return;
            var request = SharedHomeInventoryTransaction.Request("storageStoreAll", new { }, plan);
            if (plan.FirstItem) AudioManager.PlayPutItemSFX(plan.FirstItem);
            await request;
        }
        finally { Pending = false; }
    }

    internal static bool Execute(Item character)
    {
        var storage = PlayerStorage.Inventory;
        if (!character || !character.Inventory || !storage || PlayerStorage.Loading || storage.Loading) return false;
        var source = character.Inventory;
        var last = source.GetLastItemPosition();
        var before = PlayerStorage.IncomingItemBuffer.Count;
        var stored = 0;
        for (var i = 0; i <= last; i++)
        {
            if (source.IsIndexLocked(i)) continue;
            var item = source.GetItemAt(i);
            if (!item) continue;
            if (ItemUtilities.AddAndMerge(storage, item))
            {
                stored++;
                continue;
            }
            // AddAndMerge can fill existing stacks and still return false.
            // Send only the live remainder to the host's pickup locker.
            if (item && !item.IsBeingDestroyed && item.StackCount > 0 &&
                ReferenceEquals(item.InInventory, source) && storage.GetFirstEmptyPosition() < 0)
                PlayerStorage.Push(item, true);
        }
        CoopSessionLog.Write("StoreAll", $"host stored={stored} buffered={PlayerStorage.IncomingItemBuffer.Count - before}");
        return true;
    }

    // A successful store-all only removes unlocked bag entries. Keep the actual
    // equipment, safe, locked items and any unrelated pickups acquired in flight.
    internal sealed class DepositPlan
    {
        private readonly Inventory _bag;
        private readonly List<(int Position, Item Item, string Key)> _sent = new();
        private readonly HashSet<int> _kept = new();
        internal Item FirstItem => _sent.Count == 0 ? null : _sent[0].Item;

        internal DepositPlan(Inventory bag)
        {
            _bag = bag;
            var last = bag.GetLastItemPosition();
            for (var i = 0; i <= last; i++)
            {
                var item = bag.GetItemAt(i);
                if (!item) continue;
                if (bag.IsIndexLocked(i)) _kept.Add(i);
                else _sent.Add((i, item, SharedHomeStorageOperations.Key(item)));
            }
        }

        internal bool TryApply(Inventory bag, ItemTreeData result)
        {
            var remaining = result?.RootData?.inventory;
            if (!bag || !ReferenceEquals(bag, _bag) || bag.Loading || remaining == null ||
                remaining.Count != _kept.Count || !_kept.SetEquals(remaining.Select(e => e.position))) return false;

            // Validate everything before detaching anything. If a stack gained
            // units, use the full transaction path with its pending-item ledger.
            foreach (var (position, item, key) in _sent)
                if (!item || item.IsBeingDestroyed || !ReferenceEquals(bag.GetItemAt(position), item) ||
                    !ReferenceEquals(item.InInventory, bag) || SharedHomeStorageOperations.Key(item) != key) return false;

            SharedHome.Apply(() =>
            {
                bag.Loading = SharedStorageBatch.CanRefreshDisplays;
                try
                {
                    foreach (var (_, item, _) in _sent)
                    {
                        item.Detach();
                        item.DestroyTree();
                    }
                }
                finally
                {
                    bag.Loading = false;
                    SharedStorageBatch.RefreshDisplays(bag);
                }
            });
            CoopSessionLog.Write("StoreAll", $"guest removed={_sent.Count} locked={_kept.Count}");
            return true;
        }
    }
}
