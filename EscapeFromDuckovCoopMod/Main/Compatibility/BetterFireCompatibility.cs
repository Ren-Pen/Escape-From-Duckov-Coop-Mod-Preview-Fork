using System.Reflection;
using UnityEngine.EventSystems;

namespace EscapeFromDuckovCoopMod;

// BetterFire normally reissues the press from its own Update. Another input
// update can overwrite it before a slow semi/bolt gun polls its trigger.
internal static class BetterFireCompatibility
{
    private const string Owner = "DETF_COOP.BetterFire";
    private const float BufferSeconds = 0.18f;
    private static Assembly _plugin;
    private static Harmony _patcher;
    private static int _lastShotFrame = -1;
    private static Press _press;

    private struct Press
    {
        internal MonoBehaviour Plugin;
        internal CharacterMainControl Actor;
        internal InputManager Input;
        internal ItemAgent_Gun Gun;
        internal ItemSetting_Gun Setting;
        internal ItemSetting_Gun.TriggerModes Mode;
        internal int Frame;
        internal float Until;
        internal bool Owned, Submitted;
    }

    internal static void TryInstall(Assembly plugin)
    {
        if (plugin == null || _plugin == plugin) return;
        Uninstall();
        _plugin = plugin;
        try
        {
            var type = plugin.GetType("BetterFire.ModBehaviour", true);
            var button = type.GetNestedType("CancelButton", BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new MissingMemberException("BetterFire.CancelButton");
            MethodInfo Callback(string name, params Type[] args)
            {
                var method = type.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic |
                    BindingFlags.Public | BindingFlags.DeclaredOnly, null, args, null);
                if (method?.ReturnType != typeof(void)) throw new MissingMethodException(type.FullName, name);
                return method;
            }
            var actor = typeof(CharacterMainControl);
            var input = typeof(InputManager);
            var pressed = Callback("OnCancelPressed", actor, input, button, typeof(bool));
            var ensure = Callback("EnsureSemiAutoShot", actor, input);
            var complete = Callback("CompleteCancel", actor, input, typeof(bool));
            var reset = Callback("ResetState");
            _patcher = new Harmony(Owner);
            void Patch(MethodInfo method, string prefix) =>
                _patcher.Patch(method, prefix: new HarmonyMethod(typeof(BetterFireCompatibility), prefix));
            Patch(pressed, nameof(OnPress));
            Patch(ensure, nameof(BeforeEnsure));
            Patch(complete, nameof(BeforeResume));
            Patch(reset, nameof(Clear));
            Patch(AccessTools.Method(typeof(ItemAgent_Gun), nameof(ItemAgent_Gun.UpdateStates)), nameof(BeforeGunUpdate));
            ItemAgent_Gun.OnMainCharacterShootEvent += OnShot;
            CoopSessionLog.Write("Compatibility", "BetterFire sprint semi/bolt input buffer installed (180 ms)");
        }
        catch (Exception ex)
        {
            Uninstall();
            _plugin = plugin;
            CoopSessionLog.Write("Compatibility", $"BetterFire skipped: {ex.GetBaseException().Message}");
        }
    }

    internal static void Uninstall()
    {
        if (_plugin == null) return;
        ItemAgent_Gun.OnMainCharacterShootEvent -= OnShot;
        try { _patcher?.UnpatchAll(Owner); }
        catch (Exception ex) { CoopSessionLog.Write("Compatibility", $"BetterFire cleanup: {ex.Message}"); }
        _patcher = null;
        _plugin = null;
        _lastShotFrame = -1;
        Clear();
    }

    private static void Clear() => _press = default;

    private static bool GameplayReady(CharacterMainControl actor, InputManager input)
    {
        if (NetService.Instance?.networkStarted != true || !actor || actor != CharacterMainControl.Main ||
            !input || input.ControllingCharacter != actor || !LevelManager.Instance || LevelManager.Instance.InputManager != input ||
            !LevelManager.LevelInited || SceneLoader.IsSceneLoading || !Application.isFocused ||
            GameManager.Paused || !InputManager.InputActived || PauseGameplayInput.Blocked ||
            RescueSession.LocalDown || FocusClickGuard.ShouldBlock(0) || Cursor.visible ||
            (EventSystem.current && EventSystem.current.IsPointerOverGameObject())) return false;
        return actor.Health && !actor.Health.IsDead && !actor.Dashing && !actor.CurrentAction && actor.CanUseHand();
    }

    private static bool Usable(ItemAgent_Gun gun, CharacterMainControl actor)
    {
        return gun && gun.isActiveAndEnabled && gun.Holder == actor && gun.Item && gun.Item.Durability > 0f &&
               gun.GunItemSetting && !gun.GunItemSetting.LoadingBullets && !gun.BulletEmpty &&
               gun.BurstCount == 1 && gun.GunState is ItemAgent_Gun.GunStates.ready or ItemAgent_Gun.GunStates.shootCooling;
    }

    // Called only by BetterFire's non-UI press handler, before it cancels
    // actions or changes sprint input. Held fire, aim and releases never arm.
    private static void OnPress(MonoBehaviour __instance, CharacterMainControl __0, InputManager __1, bool __3)
    {
        if (!__3) return;
        Clear();
        if (!__instance.isActiveAndEnabled || !GameplayReady(__0, __1) || !__0.Running) return;
        var gun = __0.GetGun();
        if (!Usable(gun, __0)) return;
        var mode = gun.GunItemSetting.currentTriggerMode;
        if (mode is not (ItemSetting_Gun.TriggerModes.semi or ItemSetting_Gun.TriggerModes.bolt)) return;
        _press = new Press
        {
            Plugin = __instance, Actor = __0, Input = __1, Gun = gun, Setting = gun.GunItemSetting,
            Mode = mode, Frame = Time.frameCount, Until = Time.unscaledTime + BufferSeconds
        };
    }

    // Take over this one pending edge instead of running two input queues.
    // Leave BetterFire alone if it already scheduled a settings retry.
    private static bool BeforeEnsure(MonoBehaviour __instance, Coroutine ____ensureSemiAutoShotCoroutine)
    {
        if (_press.Plugin != __instance || _press.Frame != Time.frameCount) return true;
        if (____ensureSemiAutoShotCoroutine != null)
        {
            Clear();
            return true;
        }
        if (_lastShotFrame == Time.frameCount) Clear();
        else _press.Owned = true;
        return false;
    }

    private static bool Pending()
    {
        if (!_press.Owned) return false;
        if (Time.unscaledTime <= _press.Until && _press.Plugin && _press.Plugin.isActiveAndEnabled &&
            GameplayReady(_press.Actor, _press.Input) && _press.Actor.GetGun() == _press.Gun &&
            Usable(_press.Gun, _press.Actor) && _press.Gun.GunItemSetting == _press.Setting &&
            _press.Setting.currentTriggerMode == _press.Mode) return true;
        Clear();
        return false;
    }

    // BetterFire retries CompleteCancel each Update while both buttons are up.
    // Avoid resuming sprint on a quick tap until the gun sees the press or it expires.
    private static bool BeforeResume(MonoBehaviour __instance, bool __2) =>
        !__2 || _press.Plugin != __instance || !Pending();

    private static void BeforeGunUpdate(ItemAgent_Gun __instance, bool ___triggerThisFrame, bool ___triggerBuffer)
    {
        if (!_press.Owned || _press.Gun != __instance || !Pending() || _press.Submitted ||
            Time.frameCount == _press.Frame || _press.Actor.Running || ___triggerThisFrame || ___triggerBuffer ||
            __instance.GunState != ItemAgent_Gun.GunStates.ready) return;

        // One edge through the native character checks. The gun still owns
        // the entire shot, including durability, cooldown, pellets and RPCs.
        _press.Submitted = true;
        _press.Input.SetTrigger(true, true, false);
    }

    private static void OnShot(ItemAgent_Gun gun)
    {
        _lastShotFrame = Time.frameCount;
        if (_press.Gun == gun) Clear();
    }
}
