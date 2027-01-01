using System.Net;
using System.Net.Sockets;

namespace EscapeFromDuckovCoopMod;

internal sealed class LiteNetTransport : CoopNetworkManager, INetEventListener
{
    // Connect and Accept queue their events for PollEvents. Carry the offer on
    // the actual connection until then, without an endpoint or static cache.
    private enum OfferSide { Client, Host }
    private static readonly byte[] RoomClosedData = System.Text.Encoding.ASCII.GetBytes(RoomClosedReason);
    private readonly LiteNetLib.NetManager _manager;
    private readonly Dictionary<LiteNetLib.NetPeer, LiteNetPeer> _peers = new();
    private readonly List<CoopPeer> _connected = new();

    public LiteNetTransport(ICoopNetworkListener listener) : base(listener)
    {
        _manager = new LiteNetLib.NetManager(this)
        {
            BroadcastReceiveEnabled = true,
            UpdateTime = 1,
            EnableStatistics = true
        };
    }

    public override bool IsRunning => _manager.IsRunning;
    public override int LocalPort => _manager.LocalPort;
    public override IReadOnlyList<CoopPeer> ConnectedPeerList => _connected;
    public override NetStatistics Statistics => _manager.Statistics;
    public override bool Start(int port = 0) => _manager.Start(port);
    public override void Stop()
    {
        if (ClosingRoom) _manager.DisconnectAll(RoomClosedData, 0, RoomClosedData.Length);
        _manager.Stop();
        _peers.Clear();
        _connected.Clear();
    }
    public override void PollEvents() => _manager.PollEvents();
    public override int GetReliableQueueLength(CoopPeer peer) => peer is LiteNetPeer direct ? direct.ReliableQueueLength : -1;
    public override void TriggerUpdate() => _manager.TriggerUpdate();
    public override void Connect(string address, int port, NetDataWriter data)
    {
        data.Put(WireCompression.Offer); // Older hosts only read the key and version.
        var peer = _manager.Connect(address, port, data);
        if (peer != null && peer.Tag == null && !_peers.ContainsKey(peer))
            peer.Tag = OfferSide.Client;
    }

    internal static void Accept(ConnectionRequest request)
    {
        var offered = request.Data?.AvailableBytes == sizeof(uint) && request.Data.GetUInt() == WireCompression.Offer;
        var peer = request.Accept();
        if (offered && peer != null && peer.Tag == null)
            peer.Tag = OfferSide.Host;
    }

    public override void SendUnconnectedMessage(NetDataWriter data, IPEndPoint endpoint) => _manager.SendUnconnectedMessage(data, endpoint);
    public override void SendBroadcast(NetDataWriter data, int port) => _manager.SendBroadcast(data, port);

    public void OnPeerConnected(LiteNetLib.NetPeer peer)
    {
        var wrapper = new LiteNetPeer(peer);
        _peers.Add(peer, wrapper);
        _connected.Add(wrapper);
        if (peer.Tag is OfferSide side)
        {
            peer.Tag = null;
            wrapper.Negotiate(side == OfferSide.Host);
        }
        Listener.OnPeerConnected(wrapper);
    }
    public void OnPeerDisconnected(LiteNetLib.NetPeer peer, DisconnectInfo info)
    {
        if (!_peers.TryGetValue(peer, out var wrapper))
            wrapper = new LiteNetPeer(peer); // Failed outgoing connection still clears the UI's connecting state.
        _peers.Remove(peer);
        _connected.Remove(wrapper);
        var data = info.AdditionalData;
        if (info.Reason == DisconnectReason.RemoteConnectionClose && data?.AvailableBytes == RoomClosedData.Length &&
            data.RawData.AsSpan(data.Position, data.AvailableBytes).SequenceEqual(RoomClosedData))
            RoomClosedBy = wrapper;
        Listener.OnPeerDisconnected(wrapper, info);
    }
    public void OnNetworkReceive(LiteNetLib.NetPeer peer, LiteNetLib.NetPacketReader reader, byte channel, DeliveryMethod delivery)
    {
        try
        {
            if (!_peers.TryGetValue(peer, out var wrapper) || wrapper.Decode(reader, channel, delivery) is not { } packet)
                return;
            var shared = packet.AvailableBytes > 0 && packet.RawData[packet.Position] == (byte)Op.SHARED_HOME;
            if (shared && (channel != 0 || delivery != DeliveryMethod.ReliableOrdered))
            {
                wrapper.Fail();
                return;
            }
            try { Listener.OnNetworkReceive(wrapper, packet, channel, delivery); }
            catch
            {
                if (shared) wrapper.Fail();
                throw;
            }
        }
        catch (Exception ex) { Debug.LogError($"[Direct] Receive failed: {ex}"); }
        finally { reader.Recycle(); }
    }
    public void OnNetworkReceiveUnconnected(IPEndPoint endpoint, LiteNetLib.NetPacketReader reader, UnconnectedMessageType type)
    {
        try { Listener.OnNetworkReceiveUnconnected(endpoint, new CoopPacketReader(reader.RawData, reader.Position, reader.AvailableBytes), type); }
        finally { reader.Recycle(); }
    }
    public void OnNetworkLatencyUpdate(LiteNetLib.NetPeer peer, int latency)
    {
        if (_peers.TryGetValue(peer, out var wrapper)) Listener.OnNetworkLatencyUpdate(wrapper, latency);
    }
    public void OnNetworkError(IPEndPoint endpoint, SocketError error) => Listener.OnNetworkError(endpoint, error);
    public void OnConnectionRequest(ConnectionRequest request) => Listener.OnConnectionRequest(request);
}
