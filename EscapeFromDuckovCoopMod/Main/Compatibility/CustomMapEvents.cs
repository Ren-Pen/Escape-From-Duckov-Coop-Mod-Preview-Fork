using System.Collections;
using System.Reflection;
using Duckov.Scenes;

namespace EscapeFromDuckovCoopMod;

internal static partial class CustomMapCompatibility
{
    private static MethodInfo _labCurrent, _spawnSubjects, _callSubjects, _openDoorway;
    private static MethodInfo _altarCurrent, _ring, _portalCurrent, _useDevice, _shut;
    private static FieldInfo _rung, _device, _exitPoint, _charge, _phase, _wakings, _openUntil;
    private static bool _eventsReady, _applying;
    private static float _nextPoll, _nextError;
    // Loading a subscene or reconnecting can briefly clear Ready without
    // destroying the lab. Only a different lab instance gets another roll.
    private static Component _releasedLab;
    private static Raid _raid;

    private sealed class Raid
    {
        internal LevelManager Level;
        internal NetPeer Host;
        internal Component Lab, Portal;
        internal InteractableBase Altar, Device;
        internal Vector3 Exit;
        internal int Id;
        internal float NextSync, LastCheck;
        internal CustomMapAction Pending;
        internal CustomMapEventRpc Last;
    }

    private static void BindInteractions()
    {
        const string lab = "UndergroundArea", altar = "HollowAltarBell", portal = "HollowPortal";
        FieldInfo Field(string type, string name) =>
            MapType(type).GetField(name, Declared) ?? throw new MissingFieldException(type, name);
        _labCurrent = Method(lab, "get_Current");
        _callSubjects = Method(lab, "CallTestSubjects");
        _openDoorway = Method("NavGraphBuilder", "OpenDoorway");
        _altarCurrent = Method(altar, "get_Current");
        _ring = Method(altar, "OnInteractFinished");
        _rung = Field(altar, "rung");
        _portalCurrent = Method(portal, "get_Current");
        _useDevice = Method("HollowPortal+Device", "OnInteractFinished");
        _shut = Method(portal, "Shut");
        _device = Field(portal, "device");
        _exitPoint = Field(portal, "exitPoint");
        _charge = Field(portal, "charge");
        _phase = Field(portal, "phase");
        _wakings = Field(portal, "wakings");
        _openUntil = Field(portal, "openUntil");

        Prefix(_ring, nameof(BeforeAltar));
        Prefix(_useDevice, nameof(BeforeDevice));
        Prefix(Method(portal, "Waking"), nameof(BeforeWaking));
        _eventsReady = true;
    }

    private static void ResetRaid()
    {
        _raid = null;
        _blocked = 0;
        _applying = false;
    }

    private static bool Ready(NetService net)
    {
        if (!_eventsReady || !net || !net.networkStarted || !LevelManager.LevelInited ||
            !LevelManager.Instance || SceneLoader.IsSceneLoading || !MultiSceneCore.Instance ||
            MultiSceneCore.Instance.IsLoading || AIScenePolicy.IsBase) return false;
        var host = net.IsServer ? null : net.connectedPeer;
        if (!net.IsServer && host?.ConnectionState != ConnectionState.Connected) return false;
        var level = LevelManager.Instance;
        if (_raid != null && _raid.Level == level && _raid.Host == host &&
            (_raid.Lab || _raid.Altar || _raid.Portal)) return true;

        var lab = _labCurrent.Invoke(null, null) as Component;
        var altar = _altarCurrent.Invoke(null, null) as InteractableBase;
        var portal = _portalCurrent.Invoke(null, null) as Component;
        if (!lab && !altar && !portal) return false;
        _raid = new Raid
        {
            Level = level, Host = host, Lab = lab, Altar = altar, Portal = portal,
            Id = net.IsServer ? level.GetInstanceID() : 0,
            Device = portal ? _device.GetValue(portal) as InteractableBase : null,
            Exit = portal ? (Vector3)_exitPoint.GetValue(portal) : default
        };
        return true;
    }

    internal static void Tick()
    {
        if (!_eventsReady || Time.unscaledTime < _nextPoll) return;
        _nextPoll = Time.unscaledTime + 0.5f;
        try
        {
            var net = NetService.Instance;
            if (!Ready(net))
            {
                if (_raid != null) ResetRaid();
                return;
            }
            if (!net.IsServer)
            {
                if (Time.unscaledTime >= _raid.NextSync)
                {
                    _raid.NextSync = Time.unscaledTime + (_raid.Id == 0 ? 3f : 15f);
                    Request(CustomMapAction.Sync);
                }
                return;
            }
            if (!_raid.Portal && !_raid.Altar) return;
            var state = Capture(CustomMapAction.Update);
            var last = _raid.Last;
            if (last.Rung == state.Rung && last.Phase == state.Phase && last.Cycle == state.Cycle &&
                last.Charge == state.Charge) return;
            CoopTool.SendRpc(in state);
            _raid.Last = state;
        }
        catch (Exception ex) { LogEventFailure(ex); }
    }

    private static void LogEventFailure(Exception ex)
    {
        if (Time.unscaledTime < _nextError) return;
        _nextError = Time.unscaledTime + 10f;
        CoopSessionLog.Write("Compatibility", $"DuckovCustomMap event: {ex.GetBaseException().Message}");
    }

    // The original release still handles the local quest and the normal door
    // request. Only the host runs the random 1-2 subject roll, once per lab.
    private static bool BeforeLab(Component __instance)
    {
        var net = NetService.Instance;
        if (!net || !net.networkStarted) return true;
        if (!net.IsServer)
        {
            Request(CustomMapAction.Lab);
            return false;
        }
        if (_releasedLab == __instance) return false;
        _releasedLab = __instance;
        return true;
    }

    private static bool BeforeAltar() => BeforeInteraction(CustomMapAction.Altar);
    private static bool BeforeDevice() => BeforeInteraction(CustomMapAction.Portal);

    private static bool BeforeInteraction(CustomMapAction action)
    {
        if (_applying || !_eventsReady || !IsGuest) return true;
        Request(action);
        return false;
    }

    private static void Request(CustomMapAction action)
    {
        try
        {
            if (!Ready(NetService.Instance)) return;
            if (_raid.Id == 0 && action != CustomMapAction.Sync)
            {
                _raid.Pending = action;
                return;
            }
            var request = new CustomMapEventRpc
            {
                Action = action, Cycle = _raid.Last.Cycle,
                Raid = action == CustomMapAction.Sync ? _raid.Level.GetInstanceID() : _raid.Id
            };
            CoopTool.SendRpc(in request);
        }
        catch (Exception ex) { LogEventFailure(ex); }
    }

    internal static void Handle(RpcContext context, CustomMapEventRpc message)
    {
        try
        {
            var net = context.Service;
            var peer = context.Sender;
            if (peer?.ConnectionState != ConnectionState.Connected || !Ready(net)) return;
            if (!context.IsServer)
            {
                if (peer == _raid.Host && (message.Action is CustomMapAction.Snapshot or CustomMapAction.Update))
                    ApplyState(message);
                return;
            }

            if (message.Action >= CustomMapAction.Snapshot || !SameMap(net, peer, out var position)) return;
            if (message.Action == CustomMapAction.Sync)
            {
                var snapshot = Capture(CustomMapAction.Snapshot);
                snapshot.ForLevel = message.Raid;
                CoopTool.SendRpcTo(peer, in snapshot);
                return;
            }
            if (message.Raid != _raid.Id || !Standing(net, peer)) return;
            switch (message.Action)
            {
                case CustomMapAction.Lab when _raid.Lab && _releasedLab != _raid.Lab:
                    var trigger = _raid.Lab.transform.Find("LabRelease");
                    if (trigger && Close(position, trigger)) ReleaseLab(net, peer);
                    break;
                case CustomMapAction.Altar when _raid.Altar && Close(position, _raid.Altar.transform):
                    if (!(bool)_rung.GetValue(_raid.Altar)) _ring.Invoke(_raid.Altar, null);
                    break;
                case CustomMapAction.Portal when _raid.Portal && _raid.Device && Close(position, _raid.Device.transform):
                    if (Phase == PortalPhase.Shut && message.Cycle == (int)_wakings.GetValue(_raid.Portal))
                        _useDevice.Invoke(_raid.Device, null);
                    break;
            }
        }
        catch (Exception ex) { LogEventFailure(ex); }
    }

    private static bool SameMap(NetService net, NetPeer peer, out Vector3 position)
    {
        position = default;
        if (!SharedHomeCompatibility.Allows(peer) ||
            !net.playerStatuses.TryGetValue(peer, out var status) || status?.IsInGame != true ||
            !LocalPlayerManager.Instance || !LocalPlayerManager.Instance.ComputeIsInGame(out var scene) ||
            string.IsNullOrEmpty(scene) || status.SceneId != scene) return false;
        position = status.Position;
        return position.sqrMagnitude < 1e12f;
    }

    private static bool Standing(NetService net, NetPeer peer)
    {
        var id = net.GetPlayerId(peer);
        net.remoteCharacters.TryGetValue(peer, out var remote);
        return !string.IsNullOrEmpty(id) && HealthM.Instance && HealthM.Instance.IsKnownPlayerAlive(id, remote) &&
               RescueSession.ReadStatus(id).phase == RescuePhase.Standing;
    }

    private static bool Close(Vector3 position, Transform target) =>
        target.gameObject.activeInHierarchy && (position - target.position).sqrMagnitude <= 6f * 6f;

    private static void ReleaseLab(NetService net, NetPeer peer)
    {
        // Do not replay the guest's quest credit on the host.
        var door = _raid.Lab.transform.Find("LabDoor")?.GetComponent<global::Door>();
        if (!door || _raid.Lab is not MonoBehaviour area) return;
        door.Open();
        _openDoorway.Invoke(null, new object[] { door });
        _spawnSubjects.Invoke(area, null);
        if (net.remoteCharacters.TryGetValue(peer, out var remote) && remote &&
            remote.TryGetComponent<CharacterMainControl>(out var actor))
            area.StartCoroutine((IEnumerator)_callSubjects.Invoke(area, new object[] { actor }));
    }

    private static PortalPhase Phase => (PortalPhase)Convert.ToByte(_phase.GetValue(_raid.Portal));

    private static CustomMapEventRpc Capture(CustomMapAction action) => new()
    {
        Action = action, Raid = _raid.Id,
        Rung = _raid.Altar && (bool)_rung.GetValue(_raid.Altar),
        Cycle = _raid.Portal ? (int)_wakings.GetValue(_raid.Portal) : 0,
        Phase = _raid.Portal ? Phase : PortalPhase.Shut,
        Charge = _raid.Portal ? Mathf.Clamp((float)_charge.GetValue(_raid.Portal), 0f, 90f) : 0f
    };

    private static void ApplyState(CustomMapEventRpc state)
    {
        if (state.Raid == 0 || (state.Action == CustomMapAction.Snapshot && state.ForLevel != _raid.Level.GetInstanceID()) ||
            (state.Action == CustomMapAction.Update && state.Raid != _raid.Id) ||
            (_raid.Id != 0 && (state.Raid != _raid.Id || state.Cycle < _raid.Last.Cycle))) return;
        var joining = _raid.Id == 0;
        _raid.Id = state.Raid;
        _raid.NextSync = Time.unscaledTime + 15f;
        _raid.Last = state;
        _applying = true;
        try
        {
            if (_raid.Altar && state.Rung && !(bool)_rung.GetValue(_raid.Altar))
            {
                if (joining)
                {
                    // A late join must not replay bell gifts or start another timer.
                    _rung.SetValue(_raid.Altar, true);
                    _raid.Altar.MarkerActive = false;
                }
                else _ring.Invoke(_raid.Altar, null);
            }
            if (_raid.Portal && _raid.Device)
            {
                if (state.Phase == PortalPhase.Shut)
                {
                    if (Phase == PortalPhase.Waking) _shut.Invoke(_raid.Portal, null);
                    if (Phase == PortalPhase.Open) _openUntil.SetValue(_raid.Portal, Time.time);
                }
                else
                {
                    if (Phase == PortalPhase.Shut) _useDevice.Invoke(_raid.Device, null);
                    // DCM keeps the exit open while anyone is extracting. The
                    // host's Shut notification releases it on all machines.
                    if (Phase == PortalPhase.Open && state.Phase == PortalPhase.Open)
                        _openUntil.SetValue(_raid.Portal, Time.time + 60f);
                    else
                        _charge.SetValue(_raid.Portal, state.Phase == PortalPhase.Open ? 90f : state.Charge);
                }
            }
        }
        finally { _applying = false; }
        if (_raid.Pending != CustomMapAction.Sync)
        {
            var action = _raid.Pending;
            _raid.Pending = CustomMapAction.Sync;
            Request(action);
        }
    }

    // DCM checks the local player every 0.5s. Extend that check to the rest of
    // the squad on the host. Clients render the host charge and never roll waves.
    private static void BeforeWaking(Component __instance, ref bool ___near, ref bool ___pausedSaid, float ___nextCheck)
    {
        var net = NetService.Instance;
        if (!_eventsReady || !net || !net.networkStarted || _raid?.Portal != __instance) return;
        if (!net.IsServer)
        {
            ___near = false;
            ___pausedSaid = true;
            return;
        }
        if (_raid.LastCheck == ___nextCheck) return;
        _raid.LastCheck = ___nextCheck;
        if (___near && !RescueSession.LocalDown) return;
        ___near = false;
        try
        {
            foreach (var peer in net.playerStatuses.Keys)
            {
                if (peer?.ConnectionState != ConnectionState.Connected || !SameMap(net, peer, out var pos)) continue;
                var delta = pos - _raid.Exit;
                delta.y = 0;
                if (delta.sqrMagnitude > 25f * 25f || !Standing(net, peer)) continue;
                ___near = true;
                break;
            }
        }
        catch (Exception ex) { LogEventFailure(ex); }
    }

    // The map creates a temporary exit itself on every machine. Recording it
    // in the permanent exit snapshot would duplicate it for late joiners.
    internal static bool IsPortalExit(Vector3 position, int debugIndex) =>
        debugIndex == 99 && _raid?.Portal && (_raid.Exit - position).sqrMagnitude < 0.01f;
}
