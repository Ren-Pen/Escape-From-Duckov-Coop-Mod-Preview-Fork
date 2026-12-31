using Duckov.Economy;
using Duckov.Economy.UI;
using Duckov.UI;
using Duckov.Utilities;

namespace EscapeFromDuckovCoopMod;

internal static class SharedHomeShopRefresh
{
    private static readonly AccessTools.FieldRef<StockShop, long> Interval =
        AccessTools.FieldRefAccess<StockShop, long>("refreshAfterTimeSpan");
    private static readonly System.Reflection.MethodInfo RefreshIfNeeded = AccessTools.Method(typeof(StockShop), "RefreshIfNeeded");
    private static StockShop _requested;
    private static float _retryAt;

    // The native countdown only displays a value. Normally ShowUI performs the
    // check, which never happens on the host if only a guest visits this shop.
    internal static void Check(StockShop shop, bool opening)
    {
        if (!shop || shop.Busy || !opening && Interval(shop) <= 0 || shop.NextRefreshETA > TimeSpan.Zero) return;
        if (!SharedHome.Guest)
        {
            RefreshOnHost(shop);
            return;
        }
        if (!SharedHomeSave.OverlayActive || (_requested == shop && Time.unscaledTime < _retryAt)) return;
        if (!SharedHome.Request("shopRefresh", new { merchant = shop.MerchantID })) return;
        _requested = shop;
        _retryAt = Time.unscaledTime + 3f;
        CoopSessionLog.Write("Shop", $"Guest requested refresh merchant={shop.MerchantID}");
    }

    internal static void RefreshOnHost(string merchant)
    {
        if (string.IsNullOrEmpty(merchant)) return;
        var shop = SharedHomeWorld.Shops.FirstOrDefault(s => s && s.MerchantID == merchant);
        if (!shop || shop.Busy) return;
        if (shop.NextRefreshETA > TimeSpan.Zero)
        {
            // Another player may already have triggered this cycle. Resend
            // current stock without rolling it again.
            SharedHomeSave.RepublishShop(shop.MerchantID);
            return;
        }
        RefreshOnHost(shop);
    }

    private static void RefreshOnHost(StockShop shop)
    {
        // Ignore late requests from other guests after the first one restocks.
        // The native method owns the timestamp, probability rolls and game rules.
        if (!shop || shop.Busy || shop.NextRefreshETA > TimeSpan.Zero) return;
        RefreshIfNeeded.Invoke(shop, null);
        RefreshView(shop);
        CoopSessionLog.Write("Shop", $"Refresh checked merchant={shop.MerchantID} remainingSec={shop.NextRefreshETA.TotalSeconds:F1}");
    }

    internal static void RefreshView(StockShop shop)
    {
        if (View.ActiveView is not StockShopView view || !view || view.Target != shop) return;
        if (SharedHome.Guest && _requested == shop && shop.NextRefreshETA > TimeSpan.Zero)
        {
            _requested = null;
            CoopSessionLog.Write("Shop", $"Guest received stock merchant={shop.MerchantID} remainingSec={shop.NextRefreshETA.TotalSeconds:F1}");
        }
        try
        {
            // Stock setters update the tiles, but neither the selected item's
            // stock text nor its purchase button subscribes to those events.
            var pool = AccessTools.Field(typeof(StockShopView), "_entryPool")?.GetValue(view) as PrefabPool<StockShopItemEntry>;
            if (pool == null) return;
            var visible = shop.entries.Where(e => e.Show).ToArray();
            if (pool.ActiveEntries.Select(ui => ui.Target).SequenceEqual(visible))
            {
                if (view.GetSelection())
                {
                    AccessTools.Method(typeof(StockShopView), "RefreshStockText").Invoke(view, null);
                    AccessTools.Method(typeof(StockShopView), "RefreshInteractionButton").Invoke(view, null);
                }
                return;
            }

            // A random listing appeared/disappeared. Rebuild just the merchant
            // tiles, preserving the player's inventory, scroll area and selection.
            var template = (StockShopItemEntry)AccessTools.Field(typeof(StockShopView), "entryTemplate").GetValue(view);
            var parent = template.transform.parent;
            var setup = AccessTools.Method(typeof(StockShopItemEntry), "Setup");
            var previous = view.GetSelection();
            var selected = previous ? previous.Target : null;
            StockShopItemEntry replacement = null;
            pool.ReleaseAll();
            foreach (var entry in visible)
            {
                var tile = pool.Get(parent);
                setup.Invoke(tile, new object[] { view, entry });
                tile.transform.SetAsLastSibling();
                if (entry == selected) replacement = tile;
            }
            if (selected != null) view.SetSelection(replacement);
        }
        catch (Exception error)
        {
            Debug.LogWarning($"[SharedHome] Merchant UI refresh failed: {error}");
        }
    }
}
