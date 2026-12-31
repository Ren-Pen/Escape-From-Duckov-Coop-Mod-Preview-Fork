using Duckov.Modding;
using Duckov.Scenes;
using UnityEngine.SceneManagement;

namespace EscapeFromDuckovCoopMod;

internal static class EnemyMapSync
{
    private sealed class Reply
    {
        internal readonly List<EnemyMapEntry> Entries = new();
        internal NetPeer Peer;
        internal EnemyMapPageRpc Packet;
        internal float NextAllowed;
    }

    private static readonly Dictionary<NetPeer, Reply> Replies = new();
    private static readonly Queue<Reply> Sending = new();
    private static readonly EnemyMapCache Cache = new();
    private static readonly List<EnemyMapEntry> Visible = new();
    private static readonly HashSet<int> LocalIds = new();
    private static readonly System.Reflection.FieldInfo ZoneRoots =
        AccessTools.Field(typeof(MultiSceneCore), "setActiveWithSceneObjects");
    private static NetPeer _host;
    private static int _sceneHandle;
    private static float _nextCheck, _nextRequest, _nextLog;
    private static bool _reportedError;
    private static bool SceneReady => LevelManager.LevelInited && !SceneLoader.IsSceneLoading &&
        MultiSceneCore.Instance && !MultiSceneCore.Instance.IsLoading && !AIScenePolicy.IsBase;
    private static int MainScene => (MultiSceneCore.MainScene ?? SceneManager.GetActiveScene()).buildIndex;

    internal static void Reset()
    {
        Replies.Clear();
        Sending.Clear();
        ClearView();
        _nextCheck = 0;
        _reportedError = false;
    }

    private static void ClearView()
    {
        _host = null;
        _nextRequest = _nextLog = 0;
        Cache.Clear();
        Visible.Clear();
        LocalIds.Clear();
        try { CoopMapOverlay.Reset(); }
        catch (Exception error) { Report(error); }
    }

    private static void Report(Exception error)
    {
        if (_reportedError) return;
        _reportedError = true;
        CoopSessionLog.Write("EnemyMap", $"Skipped map update: {error}");
    }

    internal static void Tick()
    {
        try
        {
            var service = NetService.Instance;
            if (service?.networkStarted != true)
            {
                if (_host != null || Replies.Count != 0) Reset();
                return;
            }
            if (service.IsServer)
            {
                if (Sending.Count != 0) SendPages();
                return;
            }

            var now = Time.unscaledTime;
            if (now < _nextCheck) return;
            _nextCheck = now + .25f;
            var host = service.connectedPeer;
            var scene = SceneManager.GetActiveScene().handle;
            if (_host != null && (_host != host || scene != _sceneHandle)) ClearView();
            if (host?.ConnectionState != ConnectionState.Connected || !SceneReady || !CoopMapOverlay.WantsUpdates())
            {
                if (_host != null) ClearView();
                return;
            }

            _host = host;
            _sceneHandle = scene;
            if (now >= _nextRequest && !Cache.Receiving(now))
            {
                _nextRequest = now + 1f;
                var request = new EnemyMapRequestRpc { Token = Cache.Begin(), Scene = MainScene };
                CoopTool.SendRpc(in request);
            }
            UpdateMarkers(now);
        }
        catch (Exception error)
        {
            Report(error);
            Sending.Clear();
            Replies.Clear();
            ClearView();
            _nextCheck = Time.unscaledTime + 3f;
        }
    }

    private static void UpdateMarkers(float now)
    {
        Cache.Expire(now);
        Visible.Clear();
        LocalIds.Clear();
        foreach (var entry in CoopSyncDatabase.AI.Entries)
        {
            // An authoritative death can precede the next marker snapshot.
            if (entry.Status == AIStatus.Dead) { LocalIds.Add(entry.Id); continue; }
            var actor = COOPManager.AI?.TryGetCharacter(entry.Id);
            if (!actor || actor.isVehicle || !actor.Health || !actor.gameObject.activeInHierarchy) continue;
            LocalIds.Add(entry.Id);
            if (actor.Health.IsDead) continue;
            var point = Describe(entry, actor);
            point.Local = actor;
            if (Cache.TryGet(entry.Id, out var remote))
            {
                point.IsBoss = remote.IsBoss;
                point.SceneBuildIndex = remote.SceneBuildIndex;
                if (!string.IsNullOrEmpty(remote.Preset)) point.Preset = remote.Preset;
            }
            Visible.Add(point);
        }
        var nearby = Visible.Count;
        Cache.CopyTo(Visible, LocalIds);
        CoopMapOverlay.Tick(Visible);
        if (now >= _nextLog)
        {
            CoopSessionLog.Write("EnemyMap", $"Client live replicas={nearby} map-only={Visible.Count - nearby} candidates={Visible.Count}");
            _nextLog = now + 5f;
        }
    }

    private static EnemyMapEntry Describe(AISyncEntry entry, CharacterMainControl actor)
    {
        var preset = actor.characterPreset;
        return new EnemyMapEntry
        {
            Id = entry.Id, Position = actor.transform.position, Team = actor.Team,
            IsBoss = actor.isBossCharacter || (preset && preset.isBoss),
            Preset = preset ? preset.nameKey : string.Empty, SceneBuildIndex = entry.SceneBuildIndex
        };
    }

    internal static void OnPage(RpcContext context, EnemyMapPageRpc page)
    {
        if (context.IsServer || _host == null || context.Service?.connectedPeer != _host || context.Sender != _host ||
            _sceneHandle != SceneManager.GetActiveScene().handle) return;
        Cache.Accept(in page, Time.unscaledTime);
    }

    internal static void PeerDisconnected(NetPeer peer)
    {
        if (peer == null) return;
        Replies.Remove(peer);
        if (_host == peer) ClearView();
    }

    internal static void OnRequest(RpcContext context, EnemyMapRequestRpc request)
    {
        try { PrepareReply(context, request); }
        catch (Exception error) { Report(error); }
    }

    private static void PrepareReply(RpcContext context, EnemyMapRequestRpc request)
    {
        var peer = context.Sender;
        if (!context.IsServer || request.Token == 0 || peer?.ConnectionState != ConnectionState.Connected ||
            !SceneReady || request.Scene != MainScene || !context.Service.playerStatuses.TryGetValue(peer, out var player) ||
            player?.IsInGame != true || SharedHome.Active && !SharedHomeCompatibility.Allows(peer)) return;

        if (!Replies.TryGetValue(peer, out var reply)) Replies.Add(peer, reply = new Reply { Peer = peer });
        if (Time.unscaledTime < reply.NextAllowed || reply.Packet.Page < reply.Packet.Pages) return;
        reply.NextAllowed = Time.unscaledTime + .75f;
        if (!ModManager.IsModActive(new ModInfo { name = "BossLiveMapMod" }, out var mod) ||
            !mod || !mod.isActiveAndEnabled) return;

        var entries = reply.Entries;
        entries.Clear();
        var roots = ZoneRoots?.GetValue(MultiSceneCore.Instance) as Dictionary<int, GameObject>;
        foreach (var entry in CoopSyncDatabase.AI.Entries)
        {
            if (entry.Status == AIStatus.Dead || entry.Status == AIStatus.Despawned || entry.IsVehicle ||
                !entry.Controller || entry.ServerDeathHandled) continue;
            var actor = entry.Controller.CharacterMainControl;
            if (!actor || actor.isVehicle || actor.IsMainCharacter || !actor.Health || actor.Health.IsDead) continue;
            var point = Describe(entry, actor);
            // Additive levels can parent a character under another zone inside
            // the main Unity scene. Read existing roots; never create a zone.
            if (roots != null)
                foreach (var root in roots)
                    if (root.Value && actor.transform.IsChildOf(root.Value.transform))
                    {
                        point.SceneBuildIndex = root.Key;
                        break;
                    }
            entries.Add(point);
            if (entries.Count >= EnemyMapPageRpc.MaxPages * EnemyMapPageRpc.PageSize) break;
        }
        reply.Packet = new EnemyMapPageRpc
        {
            Token = request.Token, Entries = entries,
            Pages = (byte)Math.Max(1, (entries.Count + EnemyMapPageRpc.PageSize - 1) / EnemyMapPageRpc.PageSize)
        };
        Sending.Enqueue(reply);
    }

    private static void SendPages()
    {
        if (!SceneReady) { Sending.Clear(); Replies.Clear(); return; }
        // A bounded per-frame budget keeps a large map off the reliable combat queue.
        for (var i = 0; i < 4 && Sending.Count > 0; i++)
        {
            var reply = Sending.Dequeue();
            if (reply.Peer.ConnectionState != ConnectionState.Connected ||
                !Replies.TryGetValue(reply.Peer, out var current) || !ReferenceEquals(reply, current)) continue;
            CoopTool.SendRpcTo(reply.Peer, in reply.Packet);
            reply.Packet.Page++;
            reply.Packet.Offset += EnemyMapPageRpc.PageSize;
            if (reply.Packet.Page < reply.Packet.Pages) Sending.Enqueue(reply);
        }
    }
}
