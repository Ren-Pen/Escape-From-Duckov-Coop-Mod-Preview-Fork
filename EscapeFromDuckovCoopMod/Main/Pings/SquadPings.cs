using Duckov.Scenes;
using Duckov.UI;
using ItemStatsSystem;
using SodaCraft.Localizations;

namespace EscapeFromDuckovCoopMod;

internal static partial class SquadPings
{
    private static readonly PingBoard Board = new();
    private static readonly List<PingView> Visible = new();
    private static readonly Dictionary<string, (float time, float credit)> Budgets = new();
    private static string _scene;
    private static int _nextId;
    private static SquadPingRpc _first;
    private static float _secondTapUntil, _nextSound;

    internal static void Tick()
    {
        var net = NetService.Instance;
        if (net?.networkStarted != true || (!net.IsServer && net.connectedPeer?.ConnectionState != ConnectionState.Connected))
        {
            if (_scene != null || Board.Marks.Count != 0) Reset();
            return;
        }
        float now = Time.unscaledTime;
        Board.Expire(now);
        var local = net.localPlayerStatus;
        var level = LevelManager.Instance;
        var scene = local?.IsInGame == true && !string.IsNullOrEmpty(local.EndPoint) && level &&
            LevelManager.LevelInited && !SceneLoader.IsSceneLoading && CharacterMainControl.Main &&
            !SharedHomeEntry.MainMenuSceneActive && MultiSceneCore.Instance && !MultiSceneCore.Instance.IsLoading
            ? local.SceneId : null;
        if (_scene != scene)
        {
            if (_scene != null)
            {
                if (net.IsServer) LeaveScene(net, null);
                else Board.Clear();
            }
            _scene = scene;
            Hide();
        }
        if (string.IsNullOrEmpty(scene) || !PingSettings.Enabled ||
            View.ActiveView && View.ActiveView is not Duckov.MiniMaps.UI.MiniMapView ||
            PauseGameplayInput.Blocked || MModUI.Instance && MModUI.Instance.BlocksPing)
        {
            Hide();
            return;
        }

        // Project this frame's map transform before testing for a click.
        // Draw again only when a local action changed the board.
        if (Board.Marks.Count != 0 || Visible.Count != 0) Draw(local, now);
        if (ProcessInput(net, local, level, now)) Draw(local, now);
    }

    private static void Draw(PlayerStatus player, float now)
    {
        Board.Collect(Visible, _scene, player.EndPoint, now, PingSettings.NormalSeconds, PingSettings.DangerSeconds);
        PingHud.Draw(Visible);
    }

    private static int NextId() => _nextId = _nextId == int.MaxValue ? 1 : _nextId + 1;

    internal static void Handle(RpcContext context, SquadPingRpc message)
    {
        var net = context.Service;
        var peer = context.Sender;
        if (net?.networkStarted != true || peer?.ConnectionState != ConnectionState.Connected) return;
        float now = Time.unscaledTime;
        if (net.IsServer)
        {
            // Never trust the caller's owner or reply identity. Host display
            // preferences do not affect communication between two clients.
            if (!net.playerStatuses.TryGetValue(peer, out var sender) || sender == null ||
                net.IsSelfId(sender.EndPoint) || !Accept(net, sender, message, now)) return;
            Relay(net, peer, message);
        }
        else if (peer == net.connectedPeer && message.Scene == net.localPlayerStatus?.SceneId)
            Apply(net, message, now);
    }

    private static bool Accept(NetService net, PlayerStatus sender, SquadPingRpc message, float now)
    {
        var author = message.IsReply ? message.Responder : message.Owner;
        if (!sender.IsInGame || string.IsNullOrEmpty(sender.EndPoint) || sender.EndPoint != author ||
            message.Scene != sender.SceneId || string.IsNullOrEmpty(message.Scene)) return false;
        if (message.Action == PingAction.Place)
        {
            // The full map permits long-distance waypoints, never remote loot or enemy scans.
            float range = message.Kind is PingKind.Move or PingKind.Danger ? 4096f : 250f;
            if (!((message.Position - sender.Position).sqrMagnitude <= range * range)) return false;
        }
        if (message.Action != PingAction.Cancel)
        {
            var credit = Budgets.TryGetValue(author, out var b) ? Mathf.Min(6, b.credit + (now - b.time) * 3) : 6;
            if (credit < 1) return false;
            Budgets[author] = (now, credit - 1);
        }
        return Apply(net, message, now);
    }

    private static bool Apply(NetService net, SquadPingRpc message, float now)
    {
        if (!Board.Apply(message, now, message.IsReply ? NameOf(net, message.Responder) : null)) return false;
        Present(net, message, now);
        return true;
    }

    private static void Relay(NetService net, NetPeer source, SquadPingRpc message)
    {
        foreach (var pair in net.playerStatuses)
        {
            if (pair.Key == source || pair.Key.ConnectionState != ConnectionState.Connected ||
                pair.Value?.IsInGame != true || pair.Value.SceneId != message.Scene ||
                !SharedHomeCompatibility.Allows(pair.Key)) continue;
            CoopTool.SendRpcTo(pair.Key, message);
        }
    }

    private static string NameOf(NetService net, string id)
    {
        var player = net.IsSelfId(id) ? net.localPlayerStatus :
            net.IsServer && net.TryGetPeerByPlayerId(id, out var peer) ? net.playerStatuses[peer] :
            net.clientPlayerStatuses.GetValueOrDefault(id);
        var name = !string.IsNullOrWhiteSpace(player?.SteamName) ? player.SteamName : player?.PlayerName;
        return string.IsNullOrWhiteSpace(name) || name == id ? CoopLocalization.Get("ui.squad.ally") :
            name.Trim().Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
    }

    private static void Present(NetService net, SquadPingRpc message, float now)
    {
        CoopSessionLog.Write("Ping", $"action={message.Action} id={message.Id} local={net.IsSelfId(message.Owner)} scene={message.Scene} kind={message.Kind} item={message.ItemTypeId} key={message.LandmarkKey ?? "-"}");
        if (message.Action == PingAction.Place)
        {
            var mark = Board.Marks[Board.Marks.Count - 1];
            mark.Name = NameOf(net, message.Owner);
            mark.Label = Label(message);

            // One local entry per accepted placement. A host also relays
            // other scenes' pings, which must not appear in its own chat.
            var local = net.localPlayerStatus;
            if (PingSettings.Enabled && local?.IsInGame == true && message.Scene == local.SceneId && MModUI.Instance)
            {
                try { MModUI.Instance.OnPingReceived(mark); }
                catch (Exception ex) { LogFailure("Chat notification", ex); }
            }
        }
        if (!PingSettings.Enabled || !PingSettings.Sound || message.Scene != _scene ||
            message.Action == PingAction.Cancel || now < _nextSound ||
            message.IsReply && !net.IsSelfId(message.Owner)) return;
        _nextSound = now + .3f;
        // Use a local UI one-shot. Going through the generic Post patch can
        // otherwise relay a received notification back over the network.
        var cue = message.IsReply ? (message.Action == PingAction.Decline ? "UI/pop" : "UI/confirm") :
            message.Urgent ? "UI/click" : "UI/hover";
        if (!Duckov.AudioManager.TryCreateEventInstance(cue, out var sound)) return;
        try { sound.start(); }
        finally { sound.release(); }
    }

    private static string Label(SquadPingRpc message)
    {
        if (!string.IsNullOrEmpty(message.LandmarkKey))
        {
            if (message.LandmarkKey == SquadPingRpc.DoorKey) return CoopLocalization.Get("ui.ping.door");
            var text = message.LandmarkKey.ToPlainText();
            if (!string.IsNullOrWhiteSpace(text) && text != message.LandmarkKey &&
                text != "*" + message.LandmarkKey + "*" && text.Length <= 96 &&
                !text.Contains('{') && !text.Contains('\n') && !text.Contains('\r'))
                return message.Kind == PingKind.Container ? CoopLocalization.Get("ui.ping.here", text) : text;
        }
        if (message.Kind == PingKind.Item)
        {
            try
            {
                var name = ItemAssetsCollection.GetMetaData(message.ItemTypeId).DisplayName;
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
            catch (Exception) { /* A modded item can be missing from the receiver's catalogue. */ }
        }
        return CoopLocalization.Get("ui.ping." + message.Kind.ToString().ToLowerInvariant());
    }

    internal static void PeerDisconnected(NetService net, NetPeer peer)
    {
        if (!net.IsServer)
        {
            if (net.connectedPeer == peer) Reset();
            return;
        }
        LeaveScene(net, peer);
    }

    internal static void LeaveScene(NetService net, NetPeer peer)
    {
        // Disconnect saves and scene transitions must survive a failed cancellation.
        string owner = null;
        try
        {
            owner = net.GetPlayerId(peer);
            if (string.IsNullOrEmpty(owner)) return;
            foreach (var mark in Board.Marks)
            {
                var cancel = mark.Message;
                if (cancel.Owner != owner) continue;
                cancel.Action = PingAction.Cancel;
                Relay(net, peer, cancel);
            }
        }
        catch (Exception ex) { LogFailure("LeaveScene", ex); }
        finally
        {
            if (!string.IsNullOrEmpty(owner))
            {
                Board.Forget(owner);
                Budgets.Remove(owner);
            }
        }
    }

    private static void Hide()
    {
        ClearPress();
        if (Visible.Count == 0) return;
        Visible.Clear();
        PingHud.Draw(Visible);
    }

    internal static void Reset()
    {
        _scene = null;
        _nextSound = 0;
        ClearPress();
        Budgets.Clear();
        Board.Clear();
        Visible.Clear();
        try { PingHud.Reset(); }
        catch (Exception ex) { LogFailure("HUD reset", ex); }
    }

    private static void LogFailure(string operation, Exception ex)
    {
        try { CoopSessionLog.Write("Ping", $"{operation} failed: {ex.GetType().Name} - {ex.Message}"); }
        catch (Exception) { /* Logging is best effort during shutdown. */ }
    }
}
