using Duckov.UI;
using ItemStatsSystem;
using Newtonsoft.Json.Linq;
using SodaCraft.StringUtilities;
using UnityEngine.UI;

namespace EscapeFromDuckovCoopMod;

internal static class SharedHomeCrafting
{
    // Keep private UI bindings out of the host's transaction path.
    private static class Display
    {
        internal static readonly List<CraftView_ListEntry> Recipes = new();
        internal static readonly Action<CraftView_ListEntry> RefreshRecipe =
            AccessTools.MethodDelegate<Action<CraftView_ListEntry>>(AccessTools.Method(typeof(CraftView_ListEntry), "Refresh"));
        internal static readonly AccessTools.FieldRef<CraftView, CostDisplay> Cost =
            AccessTools.FieldRefAccess<CraftView, CostDisplay>("costDisplay");
        internal static readonly AccessTools.FieldRef<CraftView, Image> Button =
            AccessTools.FieldRefAccess<CraftView, Image>("buttonImage");
        internal static readonly AccessTools.FieldRef<CraftView, Color> Enough =
            AccessTools.FieldRefAccess<CraftView, Color>("crafableColor");
        internal static readonly AccessTools.FieldRef<CraftView, Color> Missing =
            AccessTools.FieldRefAccess<CraftView, Color>("notCraftableColor");
    }

    internal static void RefreshOpenView(CraftView view)
    {
        if (!SharedHome.Active || !view || View.ActiveView != view || !view.isActiveAndEnabled) return;

        // Reuse the current filter, rows and selection. RefreshDetails would
        // destroy the preview item and start a new asynchronous load.
        try
        {
            view.GetComponentsInChildren(false, Display.Recipes);
            foreach (var row in Display.Recipes)
                if (row && row.isActiveAndEnabled && row.Master == view) Display.RefreshRecipe(row);

            var selected = view.GetSelection();
            if (!selected || selected.Master != view) return;
            var button = Display.Button(view);
            if (button) button.color = selected.Formula.cost.Enough ? Display.Enough(view) : Display.Missing(view);

            SharedHomeViews.RefreshCost(Display.Cost(view));
        }
        finally
        {
            Display.Recipes.Clear();
        }
    }

    internal static async UniTask<List<Item>> Request(string id)
    {
        if (!CraftingFormulaCollection.TryGetFormula(id, out var formula) ||
            !await SharedHomeInventoryTransaction.Request("craft", new { id })) return null;
        var view = (CraftView)AccessTools.Property(typeof(CraftView), "Instance").GetValue(null);
        if (view)
        {
            var format = (string)AccessTools.Property(typeof(CraftView), "NotificationFormat").GetValue(view);
            NotificationText.Push(format.Format(new { itemDisplayName = ItemAssetsCollection.GetMetaData(formula.result.id).DisplayName }));
        }
        // Shared output already belongs to the warehouse; it must not be created again locally.
        return new List<Item>();
    }

    internal static async UniTask<bool> Execute(JObject args, Item character, Inventory safe, Func<bool> current)
    {
        var id = (string)args["id"];
        if (!current() || !CraftingManager.Instance || !CraftingManager.UnlockedFormulaIDs.Contains(id)) return false;
        CoopSessionLog.Write("Craft", $"Started formula={id}");
        var task = SharedHomeInventoryTransaction.WithInventories(character, safe, () => CraftingManager.Instance.Craft(id));
        var items = await task;
        CoopSessionLog.Write("Craft", $"Finished formula={id} success={items != null}");
        return items != null;
    }
}
