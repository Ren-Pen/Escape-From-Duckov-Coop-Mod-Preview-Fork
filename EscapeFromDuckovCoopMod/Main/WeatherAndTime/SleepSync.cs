using Cysharp.Threading.Tasks;
using Duckov.Modding;
using Duckov.Scenes;
using Duckov.UI;
using Duckov.Utilities;
using UnityEngine.UI;

namespace EscapeFromDuckovCoopMod;

[HarmonyPatch]
internal static class SleepSync
{
    private static readonly Dictionary<NetPeer, uint> Handled = new();
    private static readonly Action<float> Step =
        AccessTools.MethodDelegate<Action<float>>(AccessTools.Method(typeof(GameClock), "Step"));
    private static readonly Func<SleepView, float, UniTask> PlaySleep =
        AccessTools.MethodDelegate<Func<SleepView, float, UniTask>>(AccessTools.Method(typeof(SleepView), "Sleep"));
    private static readonly AccessTools.FieldRef<SleepView, Slider> SliderOf =
        AccessTools.FieldRefAccess<SleepView, Slider>("slider");
    private static uint _serial;
    private static EnvSleepRequestRpc _pending;
    private static NetPeer _host;
    private static SleepView _view;
    private static bool _queued;
    private static float _deadline, _busyUntil;
    private static bool _replayingGuest;
    private static int _hostShortcutFrame = -1;
    private static int _failedFrame = -1;

    private static bool AtBase => LevelManager.LevelInited && !SceneLoader.IsSceneLoading &&
        MultiSceneCore.Instance && !MultiSceneCore.Instance.IsLoading &&
        Spectator.AreSameMap(MultiSceneCore.MainSceneID, SceneInfoCollection.BaseSceneID);

    private static bool HasShortcuts =>
        ModManager.IsModActive(new ModInfo { name = "SleepToNextSix" }, out var mod) && mod && mod.isActiveAndEnabled;

    // Play the native transition and fire OnAfterSleep only after approval.
    // The reliable host clock packet precedes the acknowledgement.
    [HarmonyPrefix, HarmonyPatch(typeof(SleepView), "OnConfirmButtonClicked")]
    private static bool Confirm(SleepView __instance, int ___sleepForMinuts, bool ___sleeping)
    {
        var net = NetService.Instance;
        if (net?.networkStarted != true || !AtBase) return true;
        if (___sleeping) return false;
        if (net.IsServer)
        {
            if (Time.unscaledTime < _busyUntil) return false;
            _busyUntil = Time.unscaledTime + 1.5f;
            return true;
        }
        Queue(net, __instance, SleepChoice.Duration, ___sleepForMinuts);
        return false;
    }

    // SleepToNextSix calls StepTimeTil directly and closes the view. Its
    // storm buttons issue several midnight steps and an optional noon step
    // in a single callback. Coalesce them before sending one logical choice.
    [HarmonyPrefix, HarmonyPatch(typeof(GameClock), nameof(GameClock.StepTimeTil))]
    private static bool Shortcut(TimeSpan __0)
    {
        var net = NetService.Instance;
        if (net?.networkStarted != true || View.ActiveView is not SleepView ||
            !AtBase || !HasShortcuts) return true;
        if (net.IsServer)
        {
            // A storm shortcut runs several steps synchronously. Allow that
            // loop and the approved guest replay, but not another local click
            // just after a guest already advanced the clock.
            if (_replayingGuest || _hostShortcutFrame == Time.frameCount) return true;
            if (Time.unscaledTime < _busyUntil) return false;
            _hostShortcutFrame = Time.frameCount;
            _busyUntil = Time.unscaledTime + 1.5f;
            return true;
        }
        if (_failedFrame == Time.frameCount) return false;
        if (__0 == TimeSpan.FromHours(12) && _pending.Token != 0)
        {
            // A second click while awaiting the host must not run the final
            // noon step locally or change the request already on the wire.
            if (_queued && _pending.Choice == SleepChoice.Storm) _pending.Choice = SleepChoice.StormNoon;
            return false;
        }
        if (__0 == TimeSpan.Zero) Queue(net, null, SleepChoice.Storm, 0);
        else if (__0 == TimeSpan.FromHours(6)) Queue(net, null, SleepChoice.Morning, 0);
        else if (__0 == TimeSpan.FromHours(22)) Queue(net, null, SleepChoice.Evening, 0);
        else return true;
        return false;
    }

    private static void Queue(NetService net, SleepView view, SleepChoice choice, int minutes)
    {
        if (_pending.Token != 0) return;
        if (net.connectedPeer?.ConnectionState != ConnectionState.Connected || !GameClock.Instance)
        {
            _failedFrame = Time.frameCount;
            NotifyFailure();
            return;
        }
        if (++_serial == 0) ++_serial;
        _host = net.connectedPeer;
        _view = view;
        _pending = new EnvSleepRequestRpc
        {
            Token = _serial, Choice = choice, Minutes = minutes,
            Day = GameClock.Day, Seconds = (int)GameClock.TimeOfDay.TotalSeconds
        };
        _queued = true;
        _deadline = Time.unscaledTime + 8f;
    }

    internal static void LateUpdate()
    {
        if (_pending.Token == 0) return;
        if (!AtBase || NetService.Instance?.connectedPeer != _host ||
            _host?.ConnectionState != ConnectionState.Connected)
        {
            ClearPending();
            return;
        }
        if (Time.unscaledTime >= _deadline)
        {
            ClearPending();
            NotifyFailure();
            return;
        }
        if (!_queued) return;
        _queued = false;
        CoopSessionLog.Write("Sleep", $"Guest requested {_pending.Choice} minutes={_pending.Minutes}");
        CoopTool.SendRpc(in _pending);
    }

    internal static void OnRequest(RpcContext context, EnvSleepRequestRpc request)
    {
        var peer = context.Sender;
        if (!context.IsServer || context.Service.networkStarted != true || request.Token == 0 ||
            peer?.ConnectionState != ConnectionState.Connected || !SharedHomeCompatibility.Allows(peer)) return;
        if (Handled.TryGetValue(peer, out var last) && unchecked((int)(request.Token - last)) <= 0) return;
        Handled[peer] = request.Token;
        var accepted = false;
        try
        {
            if (CanSleep(context.Service, peer, request))
            {
                _busyUntil = Time.unscaledTime + 1.5f;
                _replayingGuest = true;
                try { Advance(request.Choice, request.Minutes); }
                finally { _replayingGuest = false; }
                accepted = true;
                COOPManager.Weather.PublishAfterSleep();
            }
        }
        catch (Exception ex) { CoopSessionLog.Write("Sleep", $"Clock update failed: {ex.Message}"); }
        CoopSessionLog.Write("Sleep", $"Host choice={request.Choice} minutes={request.Minutes} accepted={accepted}");
        var result = new EnvSleepResultRpc { Token = request.Token, Accepted = accepted };
        CoopTool.SendRpcTo(peer, in result);
    }

    private static bool CanSleep(NetService net, NetPeer peer, EnvSleepRequestRpc request)
    {
        if (!AtBase || Time.unscaledTime < _busyUntil || !GameClock.Instance || COOPManager.Weather == null ||
            !net.playerStatuses.TryGetValue(peer, out var status) || status?.IsInGame != true ||
            !Spectator.AreSameMap(status.SceneId, SceneInfoCollection.BaseSceneID)) return false;
        var id = net.GetPlayerId(peer);
        net.remoteCharacters.TryGetValue(peer, out var remote);
        if (string.IsNullOrEmpty(id) || !HealthM.Instance || !HealthM.Instance.IsKnownPlayerAlive(id, remote) ||
            RescueSession.ReadStatus(id).phase != RescuePhase.Standing) return false;

        // A stale request must not advance a second day if the target hour
        // has passed while the packet was in flight or another player slept.
        var now = GameClock.TimeOfDay.TotalSeconds;
        if (request.Day != GameClock.Day || request.Seconds < 0 || request.Seconds >= 86400 ||
            Math.Abs(now - request.Seconds) > 300) return false;
        if (request.Choice == SleepChoice.Duration)
        {
            var view = SleepView.Instance;
            var slider = view ? SliderOf(view) : null;
            return slider && request.Minutes > 0 &&
                request.Minutes >= Mathf.RoundToInt(slider.minValue) &&
                request.Minutes <= Mathf.RoundToInt(slider.maxValue);
        }
        if (request.Minutes != 0) return false;
        return request.Choice switch
        {
            SleepChoice.Morning => (request.Seconds < 6 * 3600) == (now < 6 * 3600),
            SleepChoice.Evening => (request.Seconds < 22 * 3600) == (now < 22 * 3600),
            SleepChoice.Storm or SleepChoice.StormNoon => HasShortcuts,
            _ => false
        };
    }

    private static void Advance(SleepChoice choice, int minutes)
    {
        var clock = GameClock.Instance;
        switch (choice)
        {
            case SleepChoice.Duration:
                Step(minutes * 60f);
                break;
            case SleepChoice.Morning:
            case SleepChoice.Evening:
                clock.StepTimeTil(TimeSpan.FromHours(choice == SleepChoice.Morning ? 6 : 22));
                break;
            case SleepChoice.Storm:
            case SleepChoice.StormNoon:
                // Match the plugin's ten-day cycle using the host's day.
                // Use the game's own day rollover rather than adding 86400s.
                var today = (int)(GameClock.Day % 10);
                var count = today == 9 ? 10 : 9 - today;
                for (var i = 0; i < count; i++) clock.StepTimeTil(TimeSpan.Zero);
                if (choice == SleepChoice.StormNoon) clock.StepTimeTil(TimeSpan.FromHours(12));
                break;
        }
    }

    internal static void OnResult(RpcContext context, EnvSleepResultRpc result)
    {
        if (context.IsServer || _host == null || context.Sender != _host || context.Service?.connectedPeer != _host ||
            result.Token == 0 || result.Token != _pending.Token || _queued) return;
        var view = _view;
        ClearPending();
        if (!AtBase) return;
        CoopSessionLog.Write("Sleep", $"Guest accepted={result.Accepted} day={GameClock.Day} time={GameClock.TimeOfDay}");
        if (!result.Accepted) NotifyFailure();
        else if (view && View.ActiveView == view) PlaySleep(view, 0f).Forget();
    }

    private static void NotifyFailure() => NotificationText.Push(CoopLocalization.Get("ui.sleep.retry"));

    private static void ClearPending()
    {
        _host = null;
        _view = null;
        _pending = default;
        _queued = false;
    }

    internal static void PeerDisconnected(NetPeer peer)
    {
        if (peer == null) return;
        Handled.Remove(peer);
        if (_host == peer) ClearPending();
    }

    internal static void Reset()
    {
        Handled.Clear();
        ClearPending();
        _busyUntil = 0;
        _hostShortcutFrame = -1;
        _replayingGuest = false;
        _failedFrame = -1;
    }
}
