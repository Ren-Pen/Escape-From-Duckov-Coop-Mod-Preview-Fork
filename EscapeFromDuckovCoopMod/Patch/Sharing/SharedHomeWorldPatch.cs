using Duckov.Economy;
using ItemStatsSystem;
using Saves;
using System.Reflection;

namespace EscapeFromDuckovCoopMod;

[HarmonyPatch]
internal static class SharedHomeSavedFlagPatch
{
    private static MethodBase TargetMethod() => typeof(SavesSystem).GetMethods(BindingFlags.Public | BindingFlags.Static)
        .Single(m => m.Name == "Save" && m.IsGenericMethodDefinition && m.GetParameters().Length == 2)
        .MakeGenericMethod(typeof(bool));
    private static bool Prefix(string realKey, bool value)
    {
        if (!SharedHome.Guest || SharedHome.Applying || !SharedHomeWorld.ValueKey(realKey)) return true;
        if (!SharedHomeLoadouts.Ready && realKey.StartsWith("MultiSceneCore_Visited_")) return false;
        SharedHome.Request("worldFlag", new { key = realKey, value });
        return false;
    }
    private static void Postfix(string realKey)
    {
        if (!SharedHomeSave.Capturing && SharedHomeWorld.ValueKey(realKey)) SharedHome.MarkDirty();
    }
}

[HarmonyPatch(typeof(SaveDataBoolProxy), nameof(SaveDataBoolProxy.Save))]
internal static class SharedHomeWorldFlagPatch
{
    private static bool Prefix(SaveDataBoolProxy __instance)
    {
        if (!SharedHome.Guest || SharedHome.Applying) return true;
        SharedHome.Request("worldFlag", new { __instance.key, __instance.value });
        return false;
    }
    private static void Postfix() => SharedHome.MarkDirty();
}

[HarmonyPatch(typeof(SavesCounter), nameof(SavesCounter.AddCount))]
internal static class SharedHomeCountPatch
{
    private static bool Prefix(string countKey, ref int __result)
    {
        if (!SharedHome.Guest || SharedHome.Applying) return true;
        SharedHome.Request("count", new { key = countKey });
        __result = SavesCounter.GetCount(countKey);
        return false;
    }
    private static void Postfix() => SharedHome.MarkDirty();
}

[HarmonyPatch(typeof(StockShop), "Awake")]
internal static class SharedHomeShopRegisterPatch
{
    private static void Postfix(StockShop __instance) => SharedHomeWorld.Shops.Add(__instance);
}

[HarmonyPatch(typeof(StockShop), "RefreshIfNeeded")]
internal static class SharedHomeShopRefreshPatch
{
    private static bool Prefix(StockShop __instance)
    {
        if (!SharedHome.Guest) return true;
        SharedHomeShopRefresh.Check(__instance, opening: true);
        return false;
    }
    private static void Postfix() => SharedHome.MarkDirty();
}

// Start can otherwise roll a second, local stock list after loading the host's save.
[HarmonyPatch(typeof(StockShop), "Start")]
internal static class SharedHomeShopStartPatch
{
    private static void Prefix(ref bool ___refreshStockOnStart, out bool __state)
    {
        __state = ___refreshStockOnStart && SharedHome.Guest && SharedHomeSave.OverlayActive;
        if (__state) ___refreshStockOnStart = false;
    }

    private static void Finalizer(ref bool ___refreshStockOnStart, bool __state)
    {
        if (__state) ___refreshStockOnStart = true;
    }
}

[HarmonyPatch(typeof(StockShop), nameof(StockShop.TimeSinceLastRefresh), MethodType.Getter)]
internal static class SharedHomeShopClockPatch
{
    private static bool Prefix(long ___lastTimeRefreshedStock, ref TimeSpan __result)
    {
        if (!SharedHomeSave.OverlayActive || !SharedHomePerkClock.TryServerTime(out var now)) return true;
        var elapsed = now - DateTime.FromBinary(___lastTimeRefreshedStock);
        __result = elapsed > TimeSpan.Zero ? elapsed : TimeSpan.Zero;
        return false;
    }
}

[HarmonyPatch(typeof(Duckov.Economy.UI.StockShopView), "FixedUpdate")]
internal static class SharedHomeShopViewPatch
{
    private static float _nextCheck;
    private static void Postfix(Duckov.Economy.UI.StockShopView __instance)
    {
        if (Time.unscaledTime < _nextCheck || Duckov.UI.View.ActiveView != __instance) return;
        _nextCheck = Time.unscaledTime + .5f;
        if (SharedHome.Active) SharedHomeShopRefresh.Check(__instance.Target, opening: false);
    }
}

[HarmonyPatch(typeof(StockShop), nameof(StockShop.Buy))]
internal static class SharedHomeShopBuyPatch
{
    private static bool Prefix(StockShop __instance, int itemTypeID, int amount, ref UniTask<bool> __result)
    {
        if (!SharedHome.Guest || SharedHome.Applying) return true;
        __result = SharedHomeShopPurchase.Request(__instance, itemTypeID, amount);
        return false;
    }
}

[HarmonyPatch(typeof(CraftingManager), nameof(CraftingManager.Craft), typeof(string))]
internal static class SharedHomeCraftPatch
{
    private static bool Prefix(string id, ref UniTask<List<Item>> __result)
    {
        if (!SharedHome.Guest || SharedHome.Applying) return true;
        __result = SharedHomeCrafting.Request(id);
        return false;
    }
}
