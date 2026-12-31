using System.Reflection;
using Duckov.Modding;
using ItemStatsSystem;

namespace EscapeFromDuckovCoopMod;

internal static class PingItemStyle
{
    private const string ModName = "ItemLevelAndSearchSoundMod";
    // A viewer without the optional mod can still display a sender's rank.
    // Zero is unranked. Ranks 1–7 use the mod's white through red palette.
    private static readonly Color[] Standard =
    {
        new Color32(128, 188, 255, 255), Color.white, new Color32(124, 255, 124, 255),
        new Color32(124, 213, 255, 255), new Color32(208, 172, 255, 255),
        new Color32(255, 220, 36, 255), new Color32(255, 88, 88, 255), new Color32(187, 0, 0, 255)
    };
    private static Type _source;
    private static MethodInfo _level;
    private static Color[] _palette;

    // Only the selected drop has the actual value, tags and display quality.
    // Ask the active mod once at click time, before the item can be picked up.
    internal static byte Level(Item item)
    {
        if (!item) return 0;
        try
        {
            Bind();
            if (_level == null) return 0;
            int rank = Convert.ToInt32(_level.Invoke(null, new object[] { item }));
            return rank is >= 0 and <= 6 ? (byte)(rank + 1) : (byte)0;
        }
        catch (Exception) { return 0; }
    }

    // Called only when a pooled icon gets a different rank, never each frame.
    internal static Color Tint(byte level)
    {
        if (level is < 1 or > 7) return Standard[0];
        try { Bind(); }
        catch (Exception) { return Standard[level]; }
        return (_palette ?? Standard)[level];
    }

    internal static string Title(PingView view) => Title(view.Kind, view.ItemLevel, view.Label);

    internal static string Title(PingKind kind, byte level, string label) =>
        kind == PingKind.Item && level is >= 1 and <= 7 ? "Lv." + level + "  " + label : label;

    private static void Bind()
    {
        var active = ModManager.IsModActive(new ModInfo { name = ModName }, out var mod) &&
                     mod && mod.isActiveAndEnabled ? mod.GetType() : null;
        if (active == _source) return;
        _source = active;
        _level = null;
        _palette = null;
        var util = active?.Assembly.GetType(ModName + ".Util");
        if (util == null) return;
        var level = util.GetMethod("GetItemValueLevel", new[] { typeof(Item) });
        if (level?.IsStatic != true || !level.ReturnType.IsEnum) return;
        _level = level;
        var color = util.GetMethod("GetItemValueLevelColor", new[] { level.ReturnType });
        if (color?.IsStatic != true || color.ReturnType != typeof(Color)) return;
        var palette = new Color[Standard.Length];
        for (int i = 1; i < palette.Length; i++)
        {
            var rank = Enum.ToObject(level.ReturnType, i - 1);
            var tint = (Color)color.Invoke(null, new[] { rank });
            // Inventory backgrounds use transparent tints, including invisible
            // white. Retain the exact RGB, but keep foreground labels legible.
            tint.a = 1f;
            palette[i] = tint;
        }
        _palette = palette;
    }
}
