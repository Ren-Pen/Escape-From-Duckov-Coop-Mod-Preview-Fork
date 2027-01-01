using Duckov.Economy;
using Duckov.UI;
using ItemStatsSystem;
using ItemStatsSystem.Data;
using Newtonsoft.Json.Linq;

namespace EscapeFromDuckovCoopMod;

// The native method credits the local main character before detaching the
// input. A guest cannot run it on a warehouse replica (Detach is blocked).
internal sealed class SharedHomeDecomposition
{
    private readonly List<Item> _outputs = new();
    private Inventory _source;
    private Item _item;
    private string _expected;
    private int _position, _count, _before;
    private long _money;
    private bool _warehouse, _taken;
    private static readonly HashSet<Item> HostInputs = new();

    private static bool Ready => SharedHome.Active && !SharedHome.Applying && !SharedHome.Reloading &&
        !SharedHomeSave.Visiting && !SceneLoader.IsSceneLoading && LevelManager.LevelInited &&
        SharedHomeStorage.CanTransfer && !SharedHomeStorage.Sorting;

    internal static bool BeginLocal(Item item) => HostInputs.Add(item);
    internal static bool Reserved(Item item) => item && HostInputs.Contains(item);

    internal static async UniTask<bool> EndLocal(Item input, UniTask<bool> operation)
    {
        try { return await operation; }
        finally { HostInputs.Remove(input); SharedHomeViews.Invalidate(); }
    }

    internal static async UniTask<bool> Request(Item item, int count)
    {
        try
        {
            if (!Ready || SharedHomeInventoryTransaction.Busy || SharedHomeStorage.HasPendingTransfers ||
                !item || item.IsBeingDestroyed || !item.InInventory || count < 1 || count > item.StackCount) return false;
            var source = item.InInventory;
            var storage = SharedHomeStorage.IsShared(source);
            if (!storage && source != CharacterMainControl.Main.CharacterItem.Inventory) return false;
            var position = source.GetIndex(item);
            if (position < 0 || source.GetItemAt(position) != item) return false;
            var display = ItemUIUtilities.SelectedItemDisplayRaw;
            var capacity = CharacterMainControl.Main.CharacterItem.Inventory.Capacity;
            var accepted = await SharedHomeInventoryTransaction.Request("decompose",
                new { storage, position, count, capacity, expected = SharedHomeStorageOperations.Key(item) });
            if (accepted && display && ItemUIUtilities.SelectedItemDisplayRaw == display &&
                View.ActiveView is ItemDecomposeView && (!item || !item.InInventory || item.IsBeingDestroyed))
                ItemUIUtilities.Select(null);
            return accepted;
        }
        catch (Exception error)
        {
            // Let the original view clear its busy indicator even after a rejected request.
            Debug.LogWarning($"[SharedHome] Decompose request failed: {error}");
            return false;
        }
        finally { SharedHomeViews.Invalidate(); }
    }

    private bool Matches() => Ready && _source && !_source.Loading && _item && !_item.IsBeingDestroyed &&
        (!_warehouse || _source == PlayerStorage.Inventory) && _position < _source.Capacity &&
        _source.GetItemAt(_position) == _item && _item.InInventory == _source && !HostInputs.Contains(_item) &&
        _item.StackCount == _before && SharedHomeStorageOperations.Key(_item) == _expected;

    internal async UniTask<bool> Prepare(JObject args, Item character, Func<bool> current)
    {
        if (!Ready || !character.Inventory || args["storage"]?.Type != JTokenType.Boolean) return false;
        // ItemTreeData contains positions but not the actual equipped bag's limit.
        var capacity = (int)args["capacity"];
        if (capacity < 0 || capacity > 16384 || character.Inventory.GetLastItemPosition() >= capacity) return false;
        character.Inventory.SetCapacity(capacity);
        _warehouse = (bool)args["storage"];
        _source = _warehouse ? PlayerStorage.Inventory : character.Inventory;
        _position = (int)args["position"];
        _expected = (string)args["expected"];
        _count = (int)args["count"];
        if (!_source || _position < 0 || _position >= _source.Capacity || _count < 1) return false;
        _item = _source.GetItemAt(_position);
        if (!_item) return false;
        _before = _item.StackCount;
        if (_count > _before || (!_item.Stackable && _count != 1) || !Matches()) return false;
        var formula = DecomposeDatabase.GetDecomposeFormula(_item.TypeID);
        if (!formula.valid) return false;

        // Mirror Cost.Return's stack splitting, but do not credit the host or
        // expose outputs to a real inventory during asynchronous instantiation.
        _money = checked(formula.result.money * _count);
        if (_money != 0 && !EconomyManager.Instance) return false;
        foreach (var entry in formula.result.items ?? Array.Empty<Cost.ItemEntry>())
        {
            var remaining = checked(entry.amount * _count);
            while (remaining > 0)
            {
                if (!current() || !Ready || _outputs.Count >= 10000) return false;
                var output = await ItemAssetsCollection.InstantiateAsync(entry.id);
                if (!output) return false;
                _outputs.Add(output);
                if (output.Stackable) output.StackCount = (int)Math.Min(remaining, output.MaxStackCount);
                if (output.StackCount <= 0) return false;
                remaining -= output.StackCount;
                output.FromInfoKey = "UI_ItemDecompose";
            }
        }
        if (!current() || !Matches()) return false;

        // Only the temporary profile is edited here. Keep the warehouse
        // original intact (including attachments) until serialization succeeds.
        var generatedCount = _outputs.Count;
        if (_count == _before && (_item.Slots && _item.Slots.Any(s => s?.Content) ||
            _item.Inventory && _item.Inventory.Any(i => i)))
        {
            var tree = _warehouse ? ItemTreeData.FromItem(_item) : null;
            var container = _warehouse ? await ItemTreeData.InstantiateAsync(tree) : _item;
            if (!container) return false;
            try
            {
                if (!current() || !Matches() || _warehouse && container.GetAllChildren().Count != tree.entries.Count) return false;
                if (container.Slots)
                    foreach (var slot in container.Slots)
                        if (slot?.Content) ReturnChild(character, slot.Content);
                if (container.Inventory)
                    foreach (var child in container.Inventory.Where(i => i).ToArray()) ReturnChild(character, child);
            }
            finally { if (_warehouse && container) container.DestroyTree(); }
        }
        if (!_warehouse)
        {
            if (_count == _before) { _item.Detach(); _item.DestroyTree(); }
            else _item.StackCount -= _count;
        }
        for (var i = 0; i < generatedCount; i++)
        {
            var output = _outputs[i];
            if (!output || output.IsBeingDestroyed || output.StackCount <= 0) return false;
            character.Inventory.AddAndMerge(output);
        }
        return true;
    }

    private void ReturnChild(Item character, Item child)
    {
        child.Detach();
        _outputs.Add(child);
        if (!character.TryPlug(child, emptyOnly: true) && child && !child.IsBeingDestroyed &&
            !child.ParentObject && child.StackCount > 0) character.Inventory.AddItem(child);
    }

    // No await between this check, the authoritative debit and the profile write.
    internal bool TakeSource()
    {
        if (!_warehouse) return true;
        if (!Matches()) return false;
        _taken = true;
        if (_count == _before)
        {
            _item.Detach();
            return !_item.ParentObject && !_source.GetItemAt(_position);
        }
        _item.StackCount = _before - _count;
        return _item.StackCount == _before - _count;
    }

    internal void Finish(bool committed)
    {
        try
        {
            if (_taken && _item)
            {
                if (_count < _before)
                {
                    if (!committed) _item.StackCount = _before;
                }
                else if (!_item.ParentObject)
                {
                    if (committed) _item.DestroyTree();
                    else if (!_source || _source.GetItemAt(_position) || !_source.AddAt(_item, _position))
                        PlayerStorage.Push(_item, true);
                }
            }
            // Anything attached to the temporary profile is already in the
            // receipt. Only the unmerged remainder goes to storage / locker.
            foreach (var output in _outputs)
            {
                if (!output || output.ParentObject || output.IsBeingDestroyed || output.StackCount <= 0) continue;
                if (committed) PlayerStorage.Push(output);
                else output.DestroyTree();
            }
            if (committed && _money != 0) EconomyManager.Add(_money);
        }
        catch (Exception error) { Debug.LogError($"[SharedHome] Decomposition cleanup failed: {error}"); }
    }
}
