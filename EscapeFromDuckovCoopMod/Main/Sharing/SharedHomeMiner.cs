using Duckov.Bitcoins;
using Duckov.UI;
using ItemStatsSystem;
using ItemStatsSystem.Data;
using ItemStatsSystem.Items;
using Newtonsoft.Json.Linq;
using Saves;

namespace EscapeFromDuckovCoopMod;

internal static class SharedHomeMiner
{
    private static Item _watched;
    private static int _version;
    private static float _nextPublish;
    private static bool _visitLoading;
    internal static bool VisitReadOnly => SharedHomeSave.Visiting || _visitLoading;
    private static void Changed(Item _) => SharedHome.MarkDirty();

    // The host transaction queue runs Install through FinishInstall synchronously.
    private static (Slot Slot, Item Card, Inventory Source, int Position, bool Storage) _install;

    private static bool Ready(BitcoinMiner miner) => SharedHome.Active && !VisitReadOnly &&
        !SharedHome.Reloading && !SharedHome.Applying && !SceneLoader.IsSceneLoading &&
        LevelManager.LevelInited && LevelManager.Instance && LevelManager.Instance.IsBaseLevel &&
        miner && miner.isActiveAndEnabled && miner.Initialized && !miner.Loading && miner.Item && miner.Item.Slots;

    private static bool ValidCard(Item card, Inventory source) => source && !source.Loading &&
        card && !card.IsBeingDestroyed && card.InInventory == source && card.PluggedIntoSlot == null &&
        !SharedHomeDecomposition.Reserved(card);

    private static Slot FindSlot(Item miner, Item card, int index)
    {
        // -1 is a double-click. A drag must match the exact slot and may never replace another GPU.
        var i = -1;
        foreach (var slot in miner.Slots)
        {
            i++;
            if (index != -1 && i != index) continue;
            if (slot != null && slot.Master == miner && !slot.Content && slot.CanPlug(card)) return slot;
        }
        return null;
    }

    internal static async UniTaskVoid RequestInstall(Item card, Slot target = null)
    {
        var miner = BitcoinMiner.Instance;
        if (!SharedHome.Guest || !Ready(miner) || View.ActiveView is not BitcoinMinerView ||
            !SharedHomeStorage.CanTransfer || SharedHomeStorage.Sorting || SharedHomeStorage.HasPendingTransfers ||
            SharedHomeInventoryTransaction.Busy || !card) return;
        var source = card.InInventory;
        var storage = SharedHomeStorage.IsShared(source);
        if ((!storage && source != CharacterMainControl.Main.CharacterItem.Inventory) || !ValidCard(card, source)) return;
        var position = source.GetIndex(card);
        if (position < 0 || source.GetItemAt(position) != card) return;
        var slot = -1;
        if (target != null)
        {
            slot = 0;
            foreach (var candidate in miner.Item.Slots)
            {
                if (candidate == target) break;
                slot++;
            }
        }
        if (FindSlot(miner.Item, card, slot) == null) return;
        await SharedHomeInventoryTransaction.Request("minerInstall",
            new { storage, position, slot, expected = SharedHomeStorageOperations.Key(card) });
    }

    internal static bool Install(JObject args, Item character)
    {
        var miner = BitcoinMiner.Instance;
        if (_install.Slot != null || !Ready(miner) || !NetService.Instance.IsServer || !character ||
            SharedHomeStorage.Sorting || args?["storage"]?.Type != JTokenType.Boolean ||
            args["position"]?.Type != JTokenType.Integer || args["slot"]?.Type != JTokenType.Integer) return false;
        var storage = (bool)args["storage"];
        var source = storage ? PlayerStorage.Inventory : character.Inventory;
        var position = (int)args["position"];
        if (!source || position < 0 || position >= source.Capacity ||
            storage && (PlayerStorage.Loading || !SharedHomeStorage.IsShared(source))) return false;
        var card = source.GetItemAt(position);
        if (!ValidCard(card, source) || SharedHomeStorageOperations.Key(card) != (string)args["expected"]) return false;
        var slot = FindSlot(miner.Item, card, (int)args["slot"]);
        if (slot == null) return false;

        // Plug detaches from the original inventory. Record the source before any item callbacks run.
        _install = (slot, card, source, position, storage);
        return slot.Plug(card, out _) && slot.Content == card && card.PluggedIntoSlot == slot &&
            !card.InInventory && !source.GetItemAt(position);
    }

    internal static void FinishInstall(bool success)
    {
        var (slot, card, source, position, storage) = _install;
        _install = default;
        if (slot == null || success || !card) return;
        try
        {
            if (slot.Content == card)
            {
                // A notification can throw after the slot has already released the card.
                try { slot.Unplug(); }
                catch (Exception error) { Debug.LogError($"[SharedHome] Miner unplug failed: {error}"); }
            }
            if (!card || card.ParentObject) return;
            // A bag card belongs to the temporary profile clone. Never send that copy to host storage.
            if (!storage) { card.DestroyTree(); return; }
            if (!source || position >= source.Capacity || source.GetItemAt(position) || !source.AddAt(card, position))
            {
                if (source && source == PlayerStorage.Inventory && !card.ParentObject)
                    PlayerStorage.Push(card, true);
                else Debug.LogError("[SharedHome] Could not restore miner card to its original storage.");
            }
        }
        catch (Exception error) { Debug.LogError($"[SharedHome] Miner install rollback failed: {error}"); }
    }

    internal static void Track(BitcoinMiner miner)
    {
        var item = SharedHome.Active ? miner.Item : null;
        if (_watched != item)
        {
            if (_watched) _watched.onItemTreeChanged -= Changed;
            _watched = item;
            if (_watched) _watched.onItemTreeChanged += Changed;
        }
        if (!item || Time.unscaledTime < _nextPublish) return;
        _nextPublish = Time.unscaledTime + 10f;
        SharedHome.MarkDirty();
    }

    internal static void Reload(HashSet<string> changed)
    {
        if (changed != null && !changed.Contains(BitcoinMiner.SaveKey)) return;
        _visitLoading = SharedHomeSave.Visiting;
        Refresh(BitcoinMiner.Instance, ++_version).Forget();
    }

    private static async UniTaskVoid Refresh(BitcoinMiner miner, int version)
    {
        Item item = null;
        try
        {
            await UniTask.WaitUntil(() => !miner || version != _version ||
                !miner.Loading && (miner.Initialized || _visitLoading && !miner.isActiveAndEnabled));
            if (!miner || version != _version || !miner.Initialized) return;
            var cache = ES3File.cachedFiles[SavesSystem.CurrentFilePath];
            var data = cache.KeyExists(BitcoinMiner.SaveKey) ? cache.Load(BitcoinMiner.SaveKey) : null;
            if (data == null)
            {
                if (!_visitLoading) return;
                SharedHome.Apply(() =>
                {
                    ItemTool.ApplySnapshot(miner.Item, new ItemSnapshot { TypeId = miner.Item.TypeID, Stack = 1 });
                    AccessTools.Field(typeof(BitcoinMiner), "work").SetValue(miner, 0d);
                    AccessTools.Field(typeof(BitcoinMiner), "cachedPerformance").SetValue(miner, 0f);
                    AccessTools.Field(typeof(BitcoinMiner), "lastUpdateDateTimeRaw").SetValue(miner, DateTime.UtcNow.ToBinary());
                });
                return;
            }
            var type = data.GetType();
            item = await ItemTreeData.InstantiateAsync((ItemTreeData)AccessTools.Field(type, "itemData").GetValue(data));
            if (!miner || version != _version || !item) return;
            var snapshot = ItemTool.MakeSnapshot(item);
            SharedHome.Apply(() =>
            {
                ItemTool.ApplySnapshot(miner.Item, snapshot);
                foreach (var name in new[] { "work", "cachedPerformance", "lastUpdateDateTimeRaw" })
                    AccessTools.Field(typeof(BitcoinMiner), name).SetValue(miner, AccessTools.Field(type, name).GetValue(data));
            });
        }
        finally
        {
            if (version == _version) _visitLoading = false;
            if (item) item.DestroyTree();
        }
    }
}
