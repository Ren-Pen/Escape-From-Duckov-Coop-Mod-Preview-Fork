using UnityEngine.InputSystem;
using HarmonyLib;

namespace EscapeFromDuckovCoopMod;

/// <summary>
/// Swallows left mouse clicks for a short window after the game window regains focus,
/// so returning from the desktop (or a long load) does not fire the weapon on the
/// first click that only meant to focus the window.
/// </summary>
public static class FocusClickGuard
{
    public const float DefaultSuppressSeconds = 1.2f;

    private static float _suppressUntil = -999f;

    private static bool Enabled => CoopAISettings.ActiveGeneral.FocusClickGuardEnabled;

    public static void NotifyFocusRegained()
    {
        if (!Enabled) return;
        _suppressUntil = Time.unscaledTime + DefaultSuppressSeconds;
    }

    public static bool ShouldBlock(int button)
    {
        if (button != 0) return false;
        if (MModUI.PointerOverVoteCancel()) return true;
        if (!Enabled) return false;
        if (Time.unscaledTime >= _suppressUntil) return false;
        return CharacterMainControl.Main != null;
    }
}

// Multiplayer keeps GameManager.Paused false. Restore the original local input
// restriction without pausing the simulation or disabling the UI action map.
[HarmonyPatch(typeof(InputManager), nameof(InputManager.InputActived), MethodType.Getter)]
internal static class PauseGameplayInput
{
    private static int _closedFrame = -1;

    internal static bool Blocked
    {
        get
        {
            if (_closedFrame >= 0)
            {
                if (_closedFrame == Time.frameCount) return true;
                _closedFrame = -1;
            }
            if (MModUI.Instance && MModUI.Instance.IsChatTyping()) return true;
            // Show/Close also covers child menus that hide the root fade group.
            var mod = ModBehaviourF.Instance;
            return mod && mod.Pausebool && mod.networkStarted;
        }
    }

    internal static void Open()
    {
        FocusTriggerGuard.BlockHeldTrigger();
        var control = CharacterInputControl.Instance;
        if (!control || !control.inputManager) return;
        control.inputManager.SetTrigger(false, false, false);
        control.inputManager.SetAdsInput(false);
    }

    internal static void Close() => _closedFrame = Time.frameCount;

    private static void Postfix(ref bool __result)
    {
        if (__result && Blocked) __result = false;
    }
}

// CharacterInputControl caches press/release edges for Update, including the
// release that would otherwise activate a held item's skill after resuming.
[HarmonyPatch(typeof(CharacterInputControl), "Update")]
internal static class PauseMouseState
{
    [HarmonyPriority(Priority.First)]
    private static void Prefix(ref bool ___mouseKeyboardTriggerInput, ref bool ___mouseKeyboardTriggerInputThisFrame,
        ref bool ___mouseKeyboardTriggerReleaseThisFrame, ref bool ___adsInput, ref Vector2 ___mouseDelta, ref float ___scollY)
    {
        if (!PauseGameplayInput.Blocked) return;
        ___mouseKeyboardTriggerInput = ___mouseKeyboardTriggerInputThisFrame = ___mouseKeyboardTriggerReleaseThisFrame = false;
        ___adsInput = false;
        ___mouseDelta = Vector2.zero;
        ___scollY = 0f;
    }
}

// Filter the managed gameplay callback. Patching Unity's native mouse getters
// can fail with invalid IL and would also consume clicks intended for the UI.
[HarmonyPatch(typeof(CharacterInputControl), nameof(CharacterInputControl.OnPlayerTriggerInputUsingMouseKeyboard))]
internal static class FocusTriggerGuard
{
    private static bool _blockedPress;

    internal static void BlockHeldTrigger() => _blockedPress = true;

    private static bool Prefix(InputAction.CallbackContext __0)
    {
        var paused = PauseGameplayInput.Blocked;
        if (__0.started)
            _blockedPress = paused ||
                (__0.control is { device: Mouse mouse } control && control == mouse.leftButton && FocusClickGuard.ShouldBlock(0));
        if (!_blockedPress && !paused) return true;
        if (__0.canceled) _blockedPress = false;
        return false;
    }
}

internal sealed class FocusClickGuardRunner : MonoBehaviour
{
    private bool _wasFocused = true;

    private void Update()
    {
        var focused = Application.isFocused;
        if (focused && !_wasFocused) FocusClickGuard.NotifyFocusRegained();
        _wasFocused = focused;
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        if (hasFocus) FocusClickGuard.NotifyFocusRegained();
    }

    private void OnApplicationPause(bool paused)
    {
        if (!paused) FocusClickGuard.NotifyFocusRegained();
    }
}
