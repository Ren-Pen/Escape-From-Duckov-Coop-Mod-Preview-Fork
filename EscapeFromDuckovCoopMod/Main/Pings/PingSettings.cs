using System;
using UnityEngine;

namespace EscapeFromDuckovCoopMod;

internal static class PingSettings
{
    internal static bool Enabled => CoopAISettings.ActiveGeneral.EnablePings;
    internal static bool Sound => CoopAISettings.ActiveGeneral.PingSound;
    internal static float NormalSeconds => CoopAISettings.ActiveGeneral.PingSeconds;
    internal static float DangerSeconds => CoopAISettings.ActiveGeneral.DangerPingSeconds;
    internal static KeyCode Key => CoopAISettings.ActiveGeneral.PingKey;
    internal static KeyCode ReplyKey => CoopAISettings.ActiveGeneral.PingReplyKey;
    internal static string KeyCaption => Caption(Key);

    // Avoid capturing input while the settings panel is open. The keyboard
    // alternatives are unbound in the game's default control scheme.
    private static readonly KeyCode[] Keys =
        { KeyCode.Mouse2, KeyCode.Mouse3, KeyCode.Mouse4, KeyCode.G, KeyCode.B, KeyCode.H, KeyCode.Z, KeyCode.None };

    internal static KeyCode NormalizeKey(KeyCode key) =>
        key != KeyCode.None && Array.IndexOf(Keys, key) >= 0 ? key : KeyCode.Mouse2;

    internal static KeyCode NormalizeReply(KeyCode key, KeyCode ping) =>
        key != ping && Array.IndexOf(Keys, key) >= 0 ? key : KeyCode.None;

    internal static KeyCode NextKey(KeyCode current, KeyCode other, bool reply)
    {
        int count = reply ? Keys.Length : Keys.Length - 1;
        int index = (Array.IndexOf(Keys, current) + 1) % count;
        return Keys[index] == other ? Keys[(index + 1) % count] : Keys[index];
    }

    // Also used in the hover HUD. Keep captions allocation-free and follow
    // the active language without caching strings across language changes.
    internal static string Caption(KeyCode key) => key switch
    {
        KeyCode.Mouse2 => CoopLocalization.Get("ui.settings.hud.mouseMiddle"),
        KeyCode.Mouse3 => CoopLocalization.Get("ui.settings.hud.mouseSide1"),
        KeyCode.Mouse4 => CoopLocalization.Get("ui.settings.hud.mouseSide2"),
        KeyCode.G => "G",
        KeyCode.B => "B",
        KeyCode.H => "H",
        KeyCode.Z => "Z",
        _ => CoopLocalization.Get("ui.settings.hud.pingKeyOff")
    };
}
