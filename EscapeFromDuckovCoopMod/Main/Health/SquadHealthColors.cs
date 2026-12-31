using Duckov.UI;
using UnityEngine.UI;

namespace EscapeFromDuckovCoopMod;

[HarmonyPatch]
internal static class SquadHealthColors
{
    internal static readonly Color Green = new Color32(100, 230, 154, 255);
    private static Image _localFill;
    private static Color _original;

    // The personal HUD keeps its prefab color across joins and disconnects.
    [HarmonyPostfix, HarmonyPatch(typeof(HealthHUD), "Update")]
    private static void Local(Image ___fillImage, CharacterMainControl ___characterMainControl)
    {
        if (NetService.Instance?.networkStarted != true || !___characterMainControl ||
            ___characterMainControl != CharacterMainControl.Main || !___fillImage)
        {
            if (_localFill && _localFill.color == Green) _localFill.color = _original;
            _localFill = null;
            return;
        }

        if (_localFill != ___fillImage)
        {
            _localFill = ___fillImage;
            _original = _localFill.color;
        }
        if (_localFill.color != Green) _localFill.color = Green;
    }

    // Refresh first restores the native gradient, including on pool reuse by
    // enemies. Leave the damage trail, hurt flash and death indicator intact.
    [HarmonyPostfix, HarmonyPatch(typeof(HealthBar), "Refresh")]
    private static void Overhead(HealthBar __instance, Image ___fill)
    {
        var net = NetService.Instance;
        if (net?.networkStarted != true || !___fill || !__instance.target) return;
        var actor = __instance.target.TryGetCharacter();
        if (!actor || actor.Health != __instance.target) return;
        if (actor == CharacterMainControl.Main ||
            (actor.GetComponent<RemoteReplicaTag>() && !actor.GetComponent<RemoteAIReplicaTag>() &&
             net.TryGetPlayerId(actor, out _)))
            ___fill.color = Green;
    }
}
