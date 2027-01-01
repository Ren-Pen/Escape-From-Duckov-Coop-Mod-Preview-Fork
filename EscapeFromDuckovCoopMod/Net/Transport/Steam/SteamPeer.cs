using System.Net;

namespace EscapeFromDuckovCoopMod;

// Single-slot queue in the client -> host ordered stream. Only the game
// thread installs/completes a job. No later state RPC can bypass its head.
internal interface ISteamOrderedWork
{
    bool Ready { get; }
    void Complete(SteamPeer peer);
}

internal sealed class SteamPeer : CoopPeer
{
    private readonly SteamSocketsTransport _transport;
    private readonly EndPoint _endpoint;
    private readonly uint[] _sent = new uint[5];
    private readonly uint[] _received = new uint[5];
    private readonly bool[] _hasReceived = new bool[5];
    public uint Handle { get; }
    public double CreatedAt { get; }
    public bool NativeConnected;
    internal bool AwaitingLaneAck;
    internal bool PackingOffered, PackingEnabled;
    // Only negotiated host -> client ReliableOrdered frames use this field.
    // The native sender already orders each lane. The epoch also orders AI
    // against the load/release boundary on the other lane.
    internal const uint FirstEpoch = 0xAC000001;
    internal uint AiEpoch;
    internal bool AwaitingAiGate;
    internal int EarlyAiBytes;
    internal readonly Queue<(uint Epoch, byte[] Frame, SteamArrival Arrival)> EarlyAi = new();
    internal Steamworks.SteamNetConnectionRealTimeLaneStatus_t[] LaneStatus;
    internal bool LanesActive => LaneStatus != null;
    internal ISteamOrderedWork PendingState { get; private set; }

    internal void QueueState(ISteamOrderedWork work)
    {
        if (PendingState != null) throw new InvalidOperationException("Pending ordered work");
        PendingState = work;
    }

    internal void FlushState()
    {
        // Completing an encode sends the resulting frames through this peer.
        // Remove the gate first to prevent recursive completion.
        var work = PendingState;
        PendingState = null;
        work?.Complete(this);
    }

    public bool Ready;
    public bool Closed;
    public int Latency;
    public int SendFailures;
    internal readonly SteamReliableSendQueue PendingReliable = new();
    internal SteamNetworkMetrics Metrics;
    internal readonly SteamMetricsWindow Samples = new();
    internal readonly SteamTrafficWindow Traffic = new();
    internal readonly SteamHitTimings Hits = new();
    internal readonly SteamDeliveryHistory Arrivals = new();
    internal double ReceiveAgeMs = -1, OvertakeMs = -1;
    internal double SampleQueueMs() => _transport.SampleQueueMs(this);
    internal double ReportStartedAt;
    public override int Id { get; }
    public override ulong SteamId { get; }
    public override EndPoint EndPoint => _endpoint;
    public override int Ping => Latency;
    public override ConnectionState ConnectionState => Closed ? ConnectionState.Disconnected : Ready ? ConnectionState.Connected : ConnectionState.Outgoing;

    public SteamPeer(SteamSocketsTransport transport, uint handle, ulong steamId, int id, double now)
    {
        _transport = transport;
        Handle = handle;
        SteamId = steamId;
        Id = id;
        CreatedAt = now;
        _endpoint = new SteamPeerEndPoint(steamId);
    }
    public uint NextSequence(DeliveryMethod delivery) => ++_sent[(int)delivery];
    public bool AcceptSequence(DeliveryMethod delivery, uint sequence)
    {
        if (!SteamPacketCodec.IsSequenced(delivery)) return true;
        var index = (int)delivery;
        if (_hasReceived[index] && !SteamPacketCodec.IsNewer(sequence, _received[index])) return false;
        _hasReceived[index] = true;
        _received[index] = sequence;
        return true;
    }
    public override void Send(byte[] data, int offset, int length, DeliveryMethod deliveryMethod) => _transport.Send(this, data, offset, length, deliveryMethod);
    public override void Disconnect() => _transport.Disconnect(this, "Local disconnect");

    private sealed class SteamPeerEndPoint : EndPoint
    {
        private readonly ulong _steamId;
        public SteamPeerEndPoint(ulong steamId) => _steamId = steamId;
        public override string ToString() => $"Steam:{_steamId}";
    }
}
