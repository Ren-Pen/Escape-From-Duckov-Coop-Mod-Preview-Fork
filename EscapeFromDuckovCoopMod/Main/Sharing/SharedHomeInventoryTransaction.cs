using ItemStatsSystem;
using ItemStatsSystem.Data;
using Newtonsoft.Json.Linq;
using Saves;
using Object = UnityEngine.Object;

namespace EscapeFromDuckovCoopMod;

internal static class SharedHomeInventoryTransaction
{
    private static readonly Queue<(string Action, JObject Args, NetPeer Peer)> Requests = new();
    private static readonly HashSet<NetPeer> PendingPeers = new();
    private static UniTaskCompletionSource<bool> _completion;
    private static string _token;
    private static string _action;
    private static bool PreserveSafe(string action) => action is "decompose" or "minerInstall";
    private static SharedHomePendingItems _pendingItems;
    private static SharedHomeStorageStoreAll.DepositPlan _deposit;
    private static bool _running;
    private static int _generation;
    private static Item _costCharacter;
    private static Inventory[] _costInventories;
    internal static bool Busy => _completion != null;

    internal static UniTask<bool> Request(string action, object arguments, SharedHomeStorageStoreAll.DepositPlan deposit = null)
    {
        if (Busy || !SharedHomeLoadouts.Ready || !SharedHomeSafeInventory.Ready) return UniTask.FromResult(false);
        var completion = _completion = new UniTaskCompletionSource<bool>();
        try
        {
            _pendingItems = new SharedHomePendingItems(CharacterMainControl.Main.CharacterItem, PetProxy.PetInventory);
            _deposit = deposit;
            _action = action;
            _token = Guid.NewGuid().ToString("N");
            var args = JObject.FromObject(arguments);
            args["token"] = _token;
            args["profile"] = Convert.ToBase64String(SharedHomeLoadouts.Report());
            if (!SharedHome.Request(action, args)) Complete(false);
        }
        catch (Exception error)
        {
            // A serialization error must not permanently suppress periodic loadout reports.
            if (ReferenceEquals(_completion, completion)) Complete(false);
            Debug.LogWarning($"[SharedHome] Could not submit {action}: {error.Message}");
        }
        return completion.Task;
    }

    internal static void Enqueue(string action, JObject args, NetPeer peer)
    {
        if (!PendingPeers.Add(peer)) return;
        Requests.Enqueue((action, args, peer));
        if (!_running) Run(_generation).Forget();
    }

    private static async UniTaskVoid Run(int generation)
    {
        _running = true;
        try
        {
            while (generation == _generation && Requests.Count > 0)
            {
                var request = Requests.Dequeue();
                try { await Execute(request.Action, request.Args, request.Peer, generation); }
                finally { if (generation == _generation) PendingPeers.Remove(request.Peer); }
            }
        }
        finally { if (generation == _generation) _running = false; }
    }

    private static async UniTask Execute(string action, JObject args, NetPeer peer, int generation)
    {
        var token = (string)args["token"];
        if (string.IsNullOrEmpty(token) || token.Length > 64) return;
        Item character = null;
        GameObject safeObject = null;
        byte[] result = null;
        SharedHomeDecomposition decomposition = null;
        var installing = false;
        bool Current() => generation == _generation && SharedHome.Active && peer.ConnectionState == ConnectionState.Connected;
        try
        {
            if (!Current()) return;
            var profile = new ES3File(Convert.FromBase64String((string)args["profile"]));
            var context = profile.Load<string>("context");
            var tree = profile.Load<ItemTreeData>("character");
            var profileKey = SharedHomeLoadouts.TransactionKey(peer, context);
            if (profileKey == null ||
                tree?.entries == null || tree.entries.Count == 0 || tree.entries.Count > 10000) return;
            character = await ItemTreeData.InstantiateAsync(tree);
            if (!Current() || !character || character.GetAllChildren().Count != tree.entries.Count) return;
            Inventory safe = null;
            // Installing a card and dismantling an item cannot spend anything
            // from the safe. Leave its serialized contents completely alone.
            if (!PreserveSafe(action))
            {
                safeObject = new GameObject("SharedTransactionSafe");
                safe = safeObject.AddComponent<Inventory>();
                var safeData = profile.KeyExists(SharedHomeSafeInventory.ProfileKey)
                    ? profile.Load<InventoryData>(SharedHomeSafeInventory.ProfileKey) : new InventoryData();
                safe.SetCapacity(Math.Max(safeData.capacity, safeData.entries.Count == 0 ? 0 : safeData.entries.Max(e => e.inventoryPosition) + 1));
                foreach (var entry in safeData.entries)
                {
                    var item = await ItemTreeData.InstantiateAsync(entry.itemTreeData);
                    if (!item || item.GetAllChildren().Count != entry.itemTreeData.entries.Count ||
                        safe.GetItemAt(entry.inventoryPosition) || !safe.AddAt(item, entry.inventoryPosition))
                    {
                        if (item && !item.ParentObject) item.DestroyTree();
                        throw new InvalidOperationException("Transaction safe inventory could not load");
                    }
                }
                if (!Current()) return;
                if (safeData.lockedIndexes != null) safe.lockedIndexes.AddRange(safeData.lockedIndexes);
            }
            bool success;
            switch (action)
            {
                case "decompose":
                    decomposition = new SharedHomeDecomposition();
                    success = await decomposition.Prepare(args, character, Current);
                    break;
                case "minerInstall":
                    installing = true;
                    success = SharedHomeMiner.Install(args, character);
                    break;
                case "blackBuy":
                case "blackSell":
                    success = await SharedHomeBlackMarket.Trade(args, character, safe, action == "blackBuy");
                    break;
                case "costTaker": success = SharedHomeCostTakers.Execute(args, character, safe, peer, Current); break;
                case "craft": success = await SharedHomeCrafting.Execute(args, character, safe, Current); break;
                case "perkBegin": success = await SharedHomePerkUpgrade.Execute(args, character, safe, Current); break;
                case "shopBuyPersonal": success = await SharedHomeShopPurchase.BuyPersonal(args, character, safe, peer); break;
                case "storageStoreAll": success = SharedHomeStorageStoreAll.Execute(character); break;
                case "atm": success = await SharedHomeAtm.Execute(args, character, safe, Current); break;
                default: return;
            }
            if (!success || generation != _generation || !SharedHome.Active) return;
            var updated = ItemTreeData.FromItem(character);
            if (decomposition != null && updated.entries.Count > 10000) return;
            profile.Save("character", updated);
            if (safe) profile.Save(SharedHomeSafeInventory.ProfileKey, InventoryData.FromInventory(safe));
            var bytes = profile.LoadRawBytes();
            if (decomposition != null && (!Current() || !SharedHomeTransfer.FitsReceipt(token, bytes) ||
                !decomposition.TakeSource())) return;
            if (Current())
            {
                if (!SharedHomeLoadouts.TryApplyReport(peer, bytes)) return;
            }
            else if (SharedHomeCharacterContext.IsTemporary(context)) SharedHomeTemporaryLoadouts.Save(profileKey, bytes);
            else SavesSystem.Save(profileKey, bytes);
            result = bytes;
            SharedHome.MarkDirty();
        }
        catch (Exception error) { Debug.LogError($"[SharedHome] {action} transaction failed: {error}"); }
        finally
        {
            if (installing) SharedHomeMiner.FinishInstall(result != null);
            decomposition?.Finish(result != null);
            if (result != null) NotifyItems();
            if (action is "decompose" or "minerInstall" or "blackBuy" or "blackSell" or "craft")
                CoopSessionLog.Write("HomeTransaction", $"host action={action} committed={result != null}");
            if (character) character.DestroyTree();
            if (safeObject) { safeObject.GetComponent<Inventory>().DestroyAllContent(); Object.Destroy(safeObject); }
            if (action == "costTaker" && result == null) SharedHomeCostTakers.CancelPending(args, peer);
            if (Current())
            {
                var writer = new NetDataWriter();
                writer.Put(token); writer.Put(result != null);
                if (result != null) CorpsePayload.Write(writer, result);
                SharedHome.SendPrivate(12, writer.CopyData(), peer);
            }
        }
    }

    private static void NotifyItems()
    {
        // A UI subscriber must not turn a committed inventory change into a disconnect.
        SharedHomeViews.Invalidate();
        try { (AccessTools.Field(typeof(ItemUtilities), "OnPlayerItemOperation").GetValue(null) as Action)?.Invoke(); }
        catch (Exception error) { Debug.LogWarning($"[SharedHome] Item display update failed: {error}"); }
    }

    internal static T WithInventories<T>(Item character, Inventory safe, Func<T> action)
    {
        // Native material checks and payment run synchronously, before any awaited item creation.
        _costCharacter = character;
        _costInventories = new[] { PlayerStorage.Inventory, character.Inventory, safe };
        try { return action(); }
        finally { _costCharacter = null; _costInventories = null; }
    }

    internal static bool TryFindItems(Predicate<Item> predicate, out List<Item> items)
    {
        items = null;
        if (_costInventories == null) return false;
        items = _costInventories.Where(inv => inv).SelectMany(inv => inv.FindAll(predicate))
            .Where(item => !SharedHomeDecomposition.Reserved(item)).ToList();
        return true;
    }

    internal static bool ReturnDetachedItem(Item item, bool dontMerge)
    {
        if (!_costCharacter) return false;
        if (!_costCharacter.TryPlug(item, emptyOnly: true) &&
            !(dontMerge ? _costCharacter.Inventory.AddItem(item) : _costCharacter.Inventory.AddAndMerge(item)))
            ItemUtilities.SendToPlayerStorage(item);
        return true;
    }

    internal static void Receive(byte[] bytes) => ApplyReply(bytes, _generation).Forget();

    private static async UniTaskVoid ApplyReply(byte[] bytes, int generation)
    {
        var reader = new NetPacketReader(bytes, 0, bytes.Length);
        var token = reader.GetString();
        if (!Busy || token != _token) return;
        var accepted = reader.GetBool();
        try
        {
            if (!accepted) return;
            var profile = new ES3File(CorpsePayload.Read(reader));
            bool Current() => generation == _generation && _token == token && SharedHome.Guest &&
                SharedHomeLoadouts.MatchesContext(profile.Load<string>("context"));
            if (!Current()) { accepted = false; return; }
            var main = CharacterMainControl.Main;
            var result = profile.Load<ItemTreeData>("character");
            if (_deposit == null || !_deposit.TryApply(main.CharacterItem.Inventory, result))
            {
                if (_deposit != null) CoopSessionLog.Write("StoreAll", "guest full reconciliation");
                var heldSlot = main.CurrentHoldItemAgent?.Item?.PluggedIntoSlot?.Key;
                await SharedHomeEquipment.LoadInto(result, main.CharacterItem, Current, _pendingItems);
                if (!Current()) { accepted = false; return; }
                if (heldSlot != null) main.ChangeHoldItem(main.CharacterItem.Slots.GetSlot(heldSlot)?.Content);
                if (!PreserveSafe(_action)) await SharedHomeSafeInventory.Restore(profile, Current, _pendingItems);
                if (!Current()) { accepted = false; return; }
            }
            NotifyItems();
        }
        catch (Exception error)
        {
            accepted = false;
            Debug.LogError($"[SharedHome] Inventory receipt could not apply: {error}");
            if (generation == _generation) NetService.Instance.StopNetwork();
        }
        finally
        {
            if (generation == _generation && _token == token)
            {
                if (_action is "decompose" or "minerInstall" or "blackBuy" or "blackSell" or "craft")
                    CoopSessionLog.Write("HomeTransaction", $"guest action={_action} applied={accepted}");
                Complete(accepted);
                if (accepted) SharedHomeLoadouts.Flush();
            }
        }
    }

    private static void Complete(bool result)
    {
        var completion = _completion;
        _completion = null;
        _token = null;
        _pendingItems = null;
        _deposit = null;
        _action = null;
        completion?.TrySetResult(result);
    }

    internal static void Reset()
    {
        _generation++;
        Requests.Clear(); PendingPeers.Clear(); _running = false;
        Complete(false);
    }
}
