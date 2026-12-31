using Duckov.MiniMaps.UI;
using Duckov.UI;
using UnityEngine.EventSystems;

namespace EscapeFromDuckovCoopMod;

internal static partial class SquadPings
{
    private const float HoldSeconds = .38f;
    private static PingMark _held;
    private static float _pressTime;
    private static bool _onMap;
    private static Vector2 _firstScreen;

    internal static float HoldProgress(PingView view) =>
        _held != null && view.Mark == _held ? Mathf.Clamp01((Time.unscaledTime - _pressTime) / HoldSeconds) : 0;

    private static void ClearPress()
    {
        _first = default;
        _held = null;
    }

    private static bool ProcessInput(NetService net, PlayerStatus local, LevelManager level, float now)
    {
        if (!Application.isFocused)
        {
            ClearPress();
            return false;
        }
        bool map = View.ActiveView is MiniMapView;
        if (_onMap != map)
        {
            _onMap = map;
            ClearPress();
        }
        var key = PingSettings.Key;
        var reply = PingSettings.ReplyKey;
        bool pressed = Input.GetKeyDown(key);
        bool deleting = Input.GetKeyDown(KeyCode.Delete);
        bool quick = reply != KeyCode.None && reply != key && Input.GetKeyDown(reply);
        if (!pressed && !deleting && !quick && _held == null) return false;
        if (!CanPing(level, map))
        {
            ClearPress();
            return false;
        }
        if (deleting || quick)
        {
            ClearPress();
            // Visible is sorted by urgency, not creation time. Del always removes
            // the most recent visible point of our own, one per press.
            PingMark latest = null;
            foreach (var view in Visible)
            {
                if (view.Mine != deleting) continue;
                if (latest == null || view.Mark.Created > latest.Created) latest = view.Mark;
            }
            if (latest == null) return false;
            return Respond(net, local, latest, deleting ? PingAction.Cancel : PingAction.Acknowledge, now);
        }
        if (pressed)
        {
            var screen = map ? (Vector2)Input.mousePosition : level.InputManager.AimScreenPoint;
            if (BeginPress(net, local, screen, now, map)) return true;
        }
        if (_held == null) return false;
        // Lock the reply to the original marker even if the list reorders.
        // Losing the marker cannot redirect a release to another player.
        bool valid = false;
        foreach (var view in Visible)
            if (view.Mark == _held) { valid = true; break; }
        bool released = Input.GetKeyUp(key);
        if (!valid || !released && !Input.GetKey(key))
        {
            _held = null;
            return false;
        }
        bool longPress = now - _pressTime >= HoldSeconds;
        if (!longPress && !released) return false;
        var held = _held;
        _held = null;
        return Respond(net, local, held, longPress ? PingAction.Decline : PingAction.Acknowledge, now);
    }

    private static bool CanPing(LevelManager level, bool map)
    {
        if (!map && (!level.InputManager || !InputManager.InputActived) ||
            Dialogues.DialogueUI.Active || PauseMenu.Instance && PauseMenu.Instance.Shown ||
            Spectator.Instance && Spectator.Instance._spectatorActive || RescueSession.LocalDown) return false;
        var events = EventSystem.current;
        if (!events) return !map;
        var selected = events.currentSelectedGameObject;
        if (selected && selected.activeInHierarchy &&
            (selected.GetComponentInParent<TMPro.TMP_InputField>() || selected.GetComponentInParent<UnityEngine.UI.InputField>()))
            return false;
        return map || !Cursor.visible || Cursor.lockState == CursorLockMode.Locked || !events.IsPointerOverGameObject();
    }

    // Only team replies defer the action to release. Placement and cancellation
    // take effect immediately, without waiting for the double-click window.
    private static bool BeginPress(NetService net, PlayerStatus local, Vector2 screen, float now, bool map)
    {
        var previous = _first;
        ClearPress();
        int index = PingHud.HitTest(screen);
        var hit = index >= 0 && index < Visible.Count ? Visible[index].Mark : null;
        var secondTap = previous.Id != 0 && now <= _secondTapUntil;
        if (map && (hit != null || secondTap) && !PingMap.CanPoint(screen)) return false;
        SquadPingRpc message;
        if (secondTap &&
            (hit == null || hit.Message.Owner == local.EndPoint && hit.Message.Id == previous.Id) &&
            (screen - _firstScreen).sqrMagnitude <= Mathf.Pow(40f * Screen.height / 1080f, 2))
        {
            message = previous;
            if (message.Urgent) message.Id = NextId();
            message.Kind = PingKind.Danger;
            message.ItemTypeId = 0;
            message.ItemLevel = 0;
            message.LandmarkKey = null;
        }
        else if (hit != null)
        {
            if (hit.Message.Owner == local.EndPoint)
                return Respond(net, local, hit, PingAction.Cancel, now);
            _held = hit;
            _pressTime = now;
            return false;
        }
        else
        {
            message = new SquadPingRpc { Owner = local.EndPoint, Scene = local.SceneId, Action = PingAction.Place };
            if (map)
            {
                if (!PingMap.TryPick(screen, out message.Position)) return false;
                message.Kind = PingKind.Move;
            }
            else if (!PingTargeting.TryPick(screen, out message.Position, out message.Kind, out message.ItemTypeId,
                         out message.LandmarkKey, out message.ItemLevel)) return false;
            message.Id = NextId();
        }
        if (!Send(net, local, message, now)) return false;
        if (message.Kind != PingKind.Danger)
        {
            _first = message;
            _firstScreen = screen;
            _secondTapUntil = now + .25f;
        }
        return true;
    }

    private static bool Respond(NetService net, PlayerStatus local, PingMark mark, PingAction action, float now)
    {
        var message = mark.Message;
        if (action == PingAction.Acknowledge && mark.Replies.Contains(local.EndPoint) ||
            action == PingAction.Decline && mark.DeclinedBy.Contains(local.EndPoint)) return false;
        message.Action = action;
        message.Responder = local.EndPoint;
        return Send(net, local, message, now);
    }

    private static bool Send(NetService net, PlayerStatus player, SquadPingRpc message, float now)
    {
        if (!Accept(net, player, message, now)) return false;
        if (net.IsServer) Relay(net, null, message);
        else CoopTool.SendRpc(message);
        return true;
    }
}
