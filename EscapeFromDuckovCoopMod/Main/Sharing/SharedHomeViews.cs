using Duckov.BlackMarkets.UI;
using Duckov.UI;
using ItemStatsSystem;

namespace EscapeFromDuckovCoopMod;

internal static class SharedHomeViews
{
    private static bool _dirty;
    private static Item _selected;
    private static int _stack;
    private static readonly List<ItemAmountDisplay> Amounts = new();

    internal static void Init()
    {
        ItemUtilities.OnPlayerItemOperation += Invalidate;
        ItemUIUtilities.OnSelectionChanged += SelectionChanged;
    }

    internal static void Reset()
    {
        _dirty = false;
        _selected = null;
        _stack = 0;
    }

    private static void SelectionChanged()
    {
        _selected = SharedHome.Active && View.ActiveView is ItemDecomposeView ? ItemUIUtilities.SelectedItem : null;
        _stack = _selected ? _selected.StackCount : 0;
    }

    // A receipt, a money delta and warehouse slots can arrive independently.
    // Wait until the native inventory callbacks and temporary cost scope unwind.
    internal static void Invalidate() => _dirty = true;

    internal static void Tick()
    {
        if (!_dirty || SharedHome.Reloading || SharedHome.Applying || SharedHomeInventoryTransaction.Busy ||
            PlayerStorage.Loading || PlayerStorage.Inventory && PlayerStorage.Inventory.Loading) return;
        _dirty = false;
        var view = View.ActiveView;
        if (!view || !view.isActiveAndEnabled) return;
        try
        {
            switch (view)
            {
                case CraftView craft: SharedHomeCrafting.RefreshOpenView(craft); break;
                case BlackMarketView market: SharedHomeBlackMarket.RefreshCosts(market); break;
                case ItemDecomposeView split: RefreshDecomposition(split); break;
                default: return;
            }
            CoopSessionLog.Write("HomeView", $"updated={view.GetType().Name}");
        }
        catch (Exception error) { Debug.LogWarning($"[SharedHome] Open view update failed: {error}"); }
    }

    internal static void RefreshCost(CostDisplay cost)
    {
        if (!cost || !cost.isActiveAndEnabled) return;
        // ForceRefresh only updates backgrounds. The numbers belong to the child displays.
        cost.ForceRefresh();
        RefreshAmounts(cost);
    }

    internal static void RefreshAmounts(Component root)
    {
        try
        {
            root.GetComponentsInChildren(false, Amounts);
            var refresh = AccessTools.Method(typeof(ItemAmountDisplay), "Refresh");
            foreach (var amount in Amounts)
                if (amount && amount.isActiveAndEnabled) refresh.Invoke(amount, null);
        }
        finally { Amounts.Clear(); }
    }

    internal static bool CheckSelection(ItemDecomposeView view)
    {
        var selected = ItemUIUtilities.SelectedItem;
        if (!selected || selected.IsBeingDestroyed || !selected.InInventory || !ReferenceEquals(selected, _selected))
        {
            // A recycled grid cell must not let a second click dismantle its new occupant.
            if (ItemUIUtilities.SelectedItemDisplayRaw) ItemUIUtilities.Select(null);
            else if (!ReferenceEquals(_selected, null)) AccessTools.Method(typeof(ItemDecomposeView), "Refresh").Invoke(view, null);
            _selected = null;
            return false;
        }
        return true;
    }

    private static void RefreshDecomposition(ItemDecomposeView view)
    {
        if (!CheckSelection(view)) return;
        var selected = _selected;
        if (_stack != selected.StackCount)
        {
            var slider = (DecomposeSlider)AccessTools.Field(typeof(ItemDecomposeView), "countSlider").GetValue(view);
            var count = Mathf.Clamp(slider.Value, 1, selected.StackCount);
            _stack = selected.StackCount;
            slider.SetMinMax(1, _stack);
            slider.Value = count;
            AccessTools.Method(typeof(ItemDecomposeView), "RefreshResult").Invoke(view, new object[] { selected, count });
        }
        RefreshCost((CostDisplay)AccessTools.Field(typeof(ItemDecomposeView), "resultDisplay").GetValue(view));
    }
}
