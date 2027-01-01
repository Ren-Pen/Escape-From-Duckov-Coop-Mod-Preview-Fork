using Duckov.BlackMarkets;
using Duckov.BlackMarkets.UI;
using Duckov.UI;
using ItemStatsSystem;
using Newtonsoft.Json.Linq;
using Entry = Duckov.BlackMarkets.BlackMarket.DemandSupplyEntry;

namespace EscapeFromDuckovCoopMod;

internal static class SharedHomeBlackMarket
{
    private static BlackMarket _trading;
    internal static bool Busy => _trading;

    // Buy awaits item creation before decrementing Remaining. The local host
    // does not go through the guest queue, so guard both entry points here.
    internal static bool Begin(BlackMarket market, Entry entry, bool buy, ref UniTask<bool> result, out bool locked)
    {
        locked = false;
        if (!SharedHome.Active) return true;
        if (Busy || SharedHome.Applying || !market || entry == null || entry.Remaining <= 0)
        {
            result = UniTask.FromResult(false);
            return false;
        }
        if (SharedHome.Guest)
        {
            result = Request(market, entry, buy);
            return false;
        }
        _trading = market;
        locked = true;
        return true;
    }

    internal static async UniTask<bool> Finish(BlackMarket market, UniTask<bool> trade)
    {
        try { return await trade; }
        finally
        {
            if (ReferenceEquals(_trading, market)) _trading = null;
            SharedHome.MarkDirty();
            SharedHomeViews.Invalidate();
        }
    }

    private static UniTask<bool> Request(BlackMarket market, Entry entry, bool buy)
    {
        var index = (buy ? market.Supplies : market.Demands).IndexOf(entry);
        if (index < 0) return UniTask.FromResult(false);
        return SharedHomeInventoryTransaction.Request(buy ? "blackBuy" : "blackSell",
            new { index, type = entry.ItemID, price = entry.TotalPrice, amount = entry.SellCost.items[0].amount,
                remaining = entry.Remaining });
    }

    internal static UniTask<bool> Trade(JObject args, Item character, Inventory safe, bool buy)
    {
        var market = BlackMarket.Instance;
        if (!market) return UniTask.FromResult(false);
        var entries = buy ? market.Supplies : market.Demands;
        var index = (int)args["index"];
        if (index < 0 || index >= entries.Count) return UniTask.FromResult(false);
        var entry = entries[index];
        if (entry.Remaining <= 0 || entry.Remaining != (int)args["remaining"] ||
            entry.ItemID != (int)args["type"] || entry.TotalPrice != (int)args["price"] ||
            entry.SellCost.items[0].amount != (long)args["amount"]) return UniTask.FromResult(false);
        // Pay synchronously against the guest's items, never the host's bag.
        // The native buy still delivers goods to the shared pickup locker.
        return SharedHomeInventoryTransaction.WithInventories(character, safe,
            () => buy ? market.Buy(entry) : market.Sell(entry));
    }

    internal static void Reload(BlackMarket market)
    {
        if (!market) return;
        if (!SharedHome.Guest || View.ActiveView is not BlackMarketView view || !view || view.Target != market)
        {
            SharedHomeSave.Load(market);
            return;
        }
        // Load replaces both lists' entries without firing the native UI events.
        // At the refresh cap even a timer-only save can replace every reference.
        var demands = market.Demands.ToArray();
        var supplies = market.Supplies.ToArray();
        SharedHomeSave.Load(market);
        try
        {
            var demandChanged = !ReuseUnchanged(market, "demands", demands);
            var supplyChanged = !ReuseUnchanged(market, "supplies", supplies);
            AccessTools.Method(typeof(BlackMarketView), "RefreshRefreshButton").Invoke(view, null);
            if (demandChanged) RefreshPanel<DemandPanel>(view, "demandPanel");
            if (supplyChanged) RefreshPanel<SupplyPanel>(view, "supplyPanel");
            if (demandChanged || supplyChanged)
                CoopSessionLog.Write("HomeView", $"market demandChanged={demandChanged} supplyChanged={supplyChanged} chances={market.RefreshChance}");
        }
        catch (Exception error) { Debug.LogWarning($"[SharedHome] Black market view update failed: {error}"); }
    }

    private static bool ReuseUnchanged(BlackMarket market, string field, Entry[] previous)
    {
        if (AccessTools.Field(typeof(BlackMarket), field)?.GetValue(market) is not List<Entry> current ||
            previous.Length != current.Count) return false;
        var batch = AccessTools.Field(typeof(Entry), "batchCount");
        var price = AccessTools.Field(typeof(Entry), "priceFactor");
        if (batch == null || price == null) return false;
        for (var i = 0; i < current.Count; i++)
        {
            var old = previous[i];
            var next = current[i];
            if (old.ItemID != next.ItemID || old.Remaining != next.Remaining ||
                !Equals(batch.GetValue(old), batch.GetValue(next)) ||
                !Equals(price.GetValue(old), price.GetValue(next))) return false;
        }
        // Retain the exact binding used by OnEntryClicked / IndexOf.
        for (var i = 0; i < current.Count; i++) current[i] = previous[i];
        return true;
    }

    private static void RefreshPanel<T>(BlackMarketView view, string field) where T : MonoBehaviour
    {
        // Hidden panels refresh themselves in OnEnable.
        var panel = (T)AccessTools.Field(typeof(BlackMarketView), field).GetValue(view);
        if (panel && panel.isActiveAndEnabled) AccessTools.Method(typeof(T), "Refresh").Invoke(panel, null);
    }

    internal static void RefreshCosts(BlackMarketView view)
    {
        foreach (var cost in view.GetComponentsInChildren<CostDisplay>()) cost.ForceRefresh();
        SharedHomeViews.RefreshAmounts(view);
        foreach (var row in view.GetComponentsInChildren<DemandPanel_Entry>())
            if (row.Target != null) AccessTools.Method(typeof(DemandPanel_Entry), "Refresh").Invoke(row, null);
        foreach (var row in view.GetComponentsInChildren<SupplyPanel_Entry>())
            if (row.Target != null) AccessTools.Method(typeof(SupplyPanel_Entry), "Refresh").Invoke(row, null);
    }
}
