using Steamworks;
using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using Debug = UnityEngine.Debug;

namespace EscapeFromDuckovCoopMod;

internal sealed class SteamSocketsTransport : CoopNetworkManager
{
    private const int MaxPacketsPerPoll = 512;
    private const double ReceiveBudgetSeconds = 0.004;
    private const double HandshakeTimeoutSeconds = 20;
    private const double ReportSeconds = 30;
    private const uint PackingAck = WireCompression.Offer + 1;
    private readonly bool _isServer;
    private readonly string _version;
    private readonly Func<ulong, bool> _allowIncoming;
    private readonly ISteamSocketsApi _api;
    private readonly Func<double> _now;
    private readonly Action<uint, byte[], int, SteamArrival> _receive;
    private readonly ConcurrentQueue<SteamConnectionChange> _changes = new();
    private readonly Dictionary<uint, SteamPeer> _peers = new();
    private readonly List<CoopPeer> _connected = new();
    private readonly Dictionary<SteamPeer, string> _closeRequests = new();
    private readonly NetStatistics _statistics = new();
    private bool _running;
    private bool _quitReported;
    private uint _listen;
    private int _nextId;
    private double _nextStatusAt;
    private double _nextLatencyAt;

    public SteamSocketsTransport(ICoopNetworkListener listener, bool isServer, string version,
        Func<ulong, bool> allowIncoming, ISteamSocketsApi api = null, Func<double> now = null) : base(listener)
    {
        _isServer = isServer;
        _version = version;
        _allowIncoming = allowIncoming;
        _api = api ?? new NativeSteamSocketsApi();
        _receive = Receive;
        _now = now ?? (() => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency);
    }

    public override bool IsRunning => _running;
    public override int LocalPort => 0;
    public override IReadOnlyList<CoopPeer> ConnectedPeerList => _connected;
    public override NetStatistics Statistics => _statistics;

    public override bool Start(int port = 0)
    {
        if (_running) return false;
        try
        {
            if (!_api.Initialize(change => _changes.Enqueue(change))) { _api.Dispose(); return false; }
            if (_isServer && (_listen = _api.Listen()) == 0) { _api.Dispose(); return false; }
            _running = true;
            _quitReported = false;
            _nextStatusAt = _nextLatencyAt = 0;
            CoopLogSystem.WriteNetworkDiagnostic($"[SteamSockets] Started role={(_isServer ? "host" : "client")} protocol={SteamPacketCodec.LobbyProtocol} metricsIntervalSec={ReportSeconds} metricsVersion=4");
            return true;
        }
        catch (Exception ex)
        {
            _api.Dispose();
            Debug.LogError($"[SteamSockets] Start failed: {ex}");
            return false;
        }
    }

    public void Connect(ulong steamId)
    {
        if (!_running || _isServer || steamId == 0) throw new InvalidOperationException("Invalid Steam connect state");
        if (_peers.Count != 0) throw new InvalidOperationException("A Steam host connection already exists");
        var handle = _api.Connect(steamId);
        if (handle == 0) throw new InvalidOperationException("Steam ConnectP2P failed");
        var peer = new SteamPeer(this, handle, steamId, _nextId++, _now());
        _peers.Add(handle, peer);
        if (!_api.Attach(handle)) Disconnect(peer, "Cannot attach receive poll group");
    }

    private bool TryUpdateMetrics(SteamPeer peer, double now)
    {
        SteamNetConnectionRealTimeStatus_t status = default;
        var sampled = !peer.Closed && peer.LanesActive &&
            ((ISteamLaneApi)_api).TryLaneStatus(peer.Handle, out status, peer.LaneStatus);
        if (peer.Closed || !sampled && !_api.GetStatus(peer.Handle, out status))
        {
            peer.Metrics = default;
            return false;
        }
        peer.Metrics = new SteamNetworkMetrics(in status, peer, now, sampled);
        return true;
    }

    public override int GetReliableQueueLength(CoopPeer peer)
    {
        if (peer is not SteamPeer steam || steam.Closed) return -1;
        var sample = steam.Metrics;
        // Steam exposes bytes, not packet counts. Estimate MTU-sized packets
        // without including already transmitted data awaiting ACK.
        var bytes = sample.IsValid && _now() - sample.SampleTime < 0.5 ? Math.Max(0, sample.PendingReliableBytes) : 0;
        return steam.PendingReliable.Count + bytes / 1200;
    }

    internal double SampleQueueMs(SteamPeer peer) => SampleQueueMs(peer,
        _isServer && (peer.AiEpoch == 0 || peer.AwaitingAiGate) ? SteamLanes.State : SteamLanes.Combat);

    private double SampleQueueMs(SteamPeer peer, ushort lane)
    {
        if (peer.Closed) return -1;
        if (peer.LanesActive)
            return ((ISteamLaneApi)_api).TryLaneStatus(peer.Handle, out _, peer.LaneStatus)
                ? peer.LaneStatus[lane].m_usecQueueTime.m_SteamNetworkingMicroseconds / 1000d : -1d;
        return _api.GetStatus(peer.Handle, out var status)
            ? status.m_usecQueueTime.m_SteamNetworkingMicroseconds / 1000d : -1d;
    }

    public override void PollEvents()
    {
        if (!_running) return;
        var pollAt = _now();
        DrainDisconnects();
        while (_running && _changes.TryDequeue(out var change)) ProcessConnectionChange(change);
        var deadline = _now() + ReceiveBudgetSeconds;
        var drained = false;
        for (var i = 0; _running && i < MaxPacketsPerPoll && _now() < deadline; i++)
        {
            if (!_isServer && _connected.Count > 0 && _connected[0] is SteamPeer client &&
                DrainOneAi(client)) continue;
            if (_api.Receive(_receive)) continue;
            drained = true;
            break;
        }
        FlushReliable();
        var now = _now();
        foreach (var peer in _peers.Values)
        {
            if (peer.Closed) continue;
            if (peer.Ready) peer.Traffic.RecordPoll(pollAt, !drained);
            else if (now - peer.CreatedAt >= HandshakeTimeoutSeconds)
                Disconnect(peer, "Connection/version handshake timed out");
        }
        if (now >= _nextStatusAt)
        {
            _nextStatusAt = now + 0.1d;
            var notify = now >= _nextLatencyAt;
            if (notify) _nextLatencyAt = now + 1d;
            foreach (var peer in _peers.Values)
            {
                if (peer.Closed || !peer.Ready) continue;
                if (TryUpdateMetrics(peer, now))
                {
                    peer.Samples.Add(in peer.Metrics);
                    if (notify)
                    {
                        peer.Latency = Math.Max(0, peer.Metrics.PingMs);
                        Listener.OnNetworkLatencyUpdate(peer, peer.Latency);
                    }
                }
                if (now - peer.ReportStartedAt >= ReportSeconds)
                    WriteReport(peer, now, "periodic");
            }
        }
        DrainDisconnects();
    }

    private void ProcessConnectionChange(SteamConnectionChange change)
    {
        var handle = change.Handle;
        if (!_peers.TryGetValue(handle, out var peer))
        {
            // Ignore callbacks belonging to the game or another mod's listen socket.
            if (!_isServer || _listen == 0 || change.ListenSocket != _listen) return;
            if (change.State != ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting)
            {
                _api.Close(handle, "Untracked connection");
                return;
            }
            var steamId = change.SteamId;
            if (steamId == 0 || _allowIncoming == null || !_allowIncoming(steamId) || _peers.Count >= 15 || _peers.Values.Any(p => p.SteamId == steamId && !p.Closed))
            {
                _api.Close(handle, "Not an eligible lobby member");
                return;
            }
            peer = new SteamPeer(this, handle, steamId, _nextId++, _now());
            _peers.Add(handle, peer);
            if (!_api.Attach(handle) || _api.Accept(handle) != EResult.k_EResultOK)
                Disconnect(peer, "Steam accept failed");
            return;
        }
        if (peer.Closed) return;
        switch (change.State)
        {
            case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected:
                if (peer.NativeConnected) return;
                peer.NativeConnected = true;
                if (!_isServer) SendHandshake(peer, SteamPacketKind.Hello);
                break;
            case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer:
            case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally:
                Disconnect(peer, change.Reason);
                break;
        }
    }

    private void SendHandshake(SteamPeer peer, SteamPacketKind kind)
    {
        var writer = new NetDataWriter();
        writer.Put(_version);
        SendFrame(peer, writer.Data, 0, writer.Length, DeliveryMethod.ReliableOrdered, kind);
    }

    private void MarkReady(SteamPeer peer)
    {
        if (peer.Closed) return;
        peer.AwaitingLaneAck = false;
        peer.Ready = true;
        peer.ReportStartedAt = _now();
        _connected.Add(peer);
        // A v2 peer already ignores empty Data frames. Keep Hello, Accept
        // and the four-lane handshake unchanged, including for old builds.
        SendSignal(peer, WireCompression.Offer);
        CoopLogSystem.WriteNetworkDiagnostic($"[SteamSockets] Connected peer={peer.EndPoint} version={_version} sendLanes={(peer.LanesActive ? SteamLanes.Count : 1)}");
        Listener.OnPeerConnected(peer);
    }

    private void SendSignal(SteamPeer peer, uint signal) =>
        SendFrame(peer, Array.Empty<byte>(), 0, 0, DeliveryMethod.ReliableOrdered, SteamPacketKind.Data, signal);

    private void AdvanceAi(SteamPeer peer, uint epoch)
    {
        if (epoch != (peer.AiEpoch == 0 ? SteamPeer.FirstEpoch : peer.AiEpoch + 1))
        {
            Disconnect(peer, "Invalid AI scene order");
            return;
        }
        peer.AiEpoch = epoch;
    }

    // Drain in order before reading the next native packet, under the same
    // per-frame time and packet budgets as ordinary receive work.
    private bool DrainOneAi(SteamPeer peer)
    {
        if (peer.Closed || peer.EarlyAi.Count == 0 || peer.EarlyAi.Peek().Epoch > peer.AiEpoch) return false;
        var pending = peer.EarlyAi.Dequeue();
        peer.EarlyAiBytes -= pending.Frame.Length;
        if (pending.Epoch == peer.AiEpoch) Receive(peer.Handle, pending.Frame, pending.Frame.Length, pending.Arrival);
        return true;
    }

    private void Receive(uint handle, byte[] buffer, int length, SteamArrival arrival)
    {
        if (!_peers.TryGetValue(handle, out var peer) || peer.Closed) return;
        try
        {
            if (!SteamPacketCodec.TryRead(buffer, length, out var kind, out var delivery, out var sequence))
            {
                Disconnect(peer, "Invalid Steam protocol frame");
                return;
            }
            var reader = new CoopPacketReader(buffer, SteamPacketCodec.HeaderSize, length - SteamPacketCodec.HeaderSize);
            if (kind != SteamPacketKind.Data)
            {
                if (peer.Ready || peer.AwaitingLaneAck || delivery != DeliveryMethod.ReliableOrdered ||
                    (_isServer ? kind != SteamPacketKind.Hello : kind != SteamPacketKind.Accept))
                {
                    Disconnect(peer, "Unexpected handshake");
                    return;
                }
                if (!string.Equals(reader.GetString(), _version, StringComparison.Ordinal) || reader.AvailableBytes != 0)
                {
                    Disconnect(peer, "Mod version mismatch");
                    return;
                }
                var offered = sequence == SteamLanes.Offer && _api is ISteamLaneApi;
                if (offered && ((ISteamLaneApi)_api).TryConfigureLanes(handle))
                    peer.LaneStatus = new SteamNetConnectionRealTimeLaneStatus_t[SteamLanes.Count];
                else if (offered)
                    CoopLogSystem.WriteNetworkDiagnostic($"[SteamSockets] Lane setup unavailable peerId={peer.Id} sendLanes=1");
                if (_isServer)
                {
                    SendHandshake(peer, SteamPacketKind.Accept);
                    // Nothing on a different lane may overtake Accept and be
                    // discarded by a peer still waiting for the version check.
                    if (peer.LanesActive)
                    {
                        peer.AwaitingLaneAck = true;
                        return;
                    }
                }
                else if (offered)
                {
                    // Outbound lanes configure independently. Acknowledge even
                    // when the local SDK must keep sending on the default lane.
                    SendFrame(peer, Array.Empty<byte>(), 0, 0, DeliveryMethod.ReliableOrdered, SteamPacketKind.Data);
                }
                MarkReady(peer);
                return;
            }
            // Actual client data may arrive before the empty ack; either proves
            // the client processed Accept. Dispatch that first RPC normally.
            if (peer.AwaitingLaneAck) MarkReady(peer);
            if (peer.Closed || !peer.Ready) return;
            if (reader.AvailableBytes == 0)
            {
                // Both signals travel on ordered lane zero. Other lanes may
                // overtake our ACK, so enable decoding upon receiving Offer.
                if (delivery == DeliveryMethod.ReliableOrdered && sequence == WireCompression.Offer && !peer.PackingOffered)
                {
                    peer.PackingOffered = true;
                    SendSignal(peer, PackingAck);
                }
                else if (delivery == DeliveryMethod.ReliableOrdered && sequence == PackingAck &&
                         peer.PackingOffered && !peer.PackingEnabled)
                {
                    peer.PackingEnabled = true;
                    if (_isServer && peer.LanesActive)
                    {
                        // Drain any initial AI packets sent on the state lane
                        // before allowing the new combat stream to take over.
                        peer.AiEpoch = SteamPeer.FirstEpoch;
                        SendSignal(peer, peer.AiEpoch);
                    }
                }
                else if (!_isServer && peer.PackingOffered && delivery == DeliveryMethod.ReliableOrdered &&
                         sequence == SteamPeer.FirstEpoch) AdvanceAi(peer, sequence);
                return;
            }
            var stamped = !_isServer && peer.PackingOffered && delivery == DeliveryMethod.ReliableOrdered &&
                          (sequence >> 24) == (SteamPeer.FirstEpoch >> 24);
            if (stamped)
            {
                var wireOp = WireCompression.ReadOp(buffer, SteamPacketCodec.HeaderSize, reader.AvailableBytes);
                if (SteamLanes.OrderedAi(wireOp))
                {
                    if (sequence < peer.AiEpoch) return; // Previous scene, no longer valid.
                    if (sequence > peer.AiEpoch)
                    {
                        if (peer.EarlyAi.Count >= 1024 || peer.EarlyAiBytes + length > 2 * 1024 * 1024)
                        {
                            Disconnect(peer, "AI scene queue exceeded limit");
                            return;
                        }
                        peer.EarlyAi.Enqueue((sequence, buffer.AsSpan(0, length).ToArray(), arrival));
                        peer.EarlyAiBytes += length;
                        return;
                    }
                }
                else if (!SteamLanes.SceneBoundary(wireOp))
                    throw new InvalidOperationException("Unexpected AI epoch stamp");
            }
            if (buffer[SteamPacketCodec.HeaderSize] == WireCompression.Marker)
            {
                if (!peer.PackingOffered)
                {
                    Disconnect(peer, "Unnegotiated compressed frame");
                    return;
                }
                var decoded = WireCompression.Unpack(buffer, SteamPacketCodec.HeaderSize, reader.AvailableBytes,
                    delivery, SteamPacketCodec.MaxMessageSize - SteamPacketCodec.HeaderSize);
                peer.Traffic.Decoded(decoded.Length, reader.AvailableBytes);
                reader = new CoopPacketReader(decoded, 0, decoded.Length);
            }
            var op = (Op)reader.RawData[reader.Position];
            // A shared transaction must never bypass its profile's order
            // barrier by advertising an unreliable or sequenced delivery.
            if (op == Op.SHARED_HOME && delivery != DeliveryMethod.ReliableOrdered)
            {
                Disconnect(peer, "Invalid shared-home delivery mode");
                return;
            }
            if (_isServer && peer.PendingState != null && SteamPacketCodec.IsReliable(delivery) &&
                SteamLanes.For(op) == SteamLanes.State)
            {
                peer.FlushState();
                if (peer.Closed || !_running) return;
            }
            var overtakeMs = peer.Arrivals.Observe(in arrival, delivery, op);
            if (!peer.AcceptSequence(delivery, sequence)) return;
            _statistics.IncrementPacketsReceived();
            _statistics.AddBytesReceived(length);
            var started = _now();
            var previousAge = peer.ReceiveAgeMs;
            var previousOvertake = peer.OvertakeMs;
            peer.ReceiveAgeMs = arrival.AgeMs;
            peer.OvertakeMs = overtakeMs;
            try
            {
                Listener.OnNetworkReceive(peer, reader, 0, delivery);
            }
            catch (Exception ex)
            {
                // Shared-home RPCs are dependent. In particular, a truncated
                // outer payload can fail before SharedHome.Handle sees it.
                // Do not dispatch a following withdrawal acknowledgement.
                if (op == Op.SHARED_HOME || (stamped && SteamLanes.SceneBoundary(op)))
                    Disconnect(peer, $"Ordered RPC could not be processed: {op}");
                Debug.LogError($"[SteamSockets] RPC failed peer={peer.EndPoint} op={op} bytes={length - SteamPacketCodec.HeaderSize} delivery={delivery}: {ex}");
            }
            finally
            {
                peer.ReceiveAgeMs = previousAge;
                peer.OvertakeMs = previousOvertake;
                peer.Traffic.Received(op, length, arrival.AgeMs, (_now() - started) * 1000d);
            }
            if (!peer.Closed && stamped && SteamLanes.SceneBoundary(op)) AdvanceAi(peer, sequence);
        }
        catch (Exception ex)
        {
            Debug.LogError($"[SteamSockets] Receive failed peer={peer.EndPoint}: {ex}");
            Disconnect(peer, "Invalid frame or handshake failure");
        }
    }

    internal void Send(SteamPeer peer, byte[] data, int offset, int length, DeliveryMethod delivery)
    {
        if (!peer.Ready || peer.Closed) return;
        if (!_isServer && peer.PendingState != null && SteamPacketCodec.IsReliable(delivery) &&
            data != null && length > 0 && (uint)offset < (uint)data.Length &&
            SteamLanes.For((Op)data[offset]) == SteamLanes.State)
            peer.FlushState();
        SendFrame(peer, data, offset, length, delivery, SteamPacketKind.Data);
    }

    private void SendFrame(SteamPeer peer, byte[] data, int offset, int length, DeliveryMethod delivery,
        SteamPacketKind kind, uint signal = 0)
    {
        if (!_running || peer.Closed) return;
        if (data == null || offset < 0 || length < 0 || offset > data.Length - length || length > SteamPacketCodec.MaxMessageSize - SteamPacketCodec.HeaderSize)
        {
            Disconnect(peer, "Message exceeds Steam transport limit");
            return;
        }
        var payload = kind == SteamPacketKind.Data && length > 0;
        var op = payload ? (Op)data[offset] : default;
        var lane = payload && peer.LanesActive ? SteamLanes.For(op) : (ushort)0;
        if (_isServer && peer.LanesActive)
        {
            if (signal == SteamPeer.FirstEpoch) lane = SteamLanes.State;
            if (payload && SteamLanes.OrderedAi(op))
            {
                if (peer.AiEpoch == 0 || peer.AwaitingAiGate) lane = SteamLanes.State;
                else if (delivery == DeliveryMethod.ReliableOrdered) signal = peer.AiEpoch;
            }
            if (payload && delivery == DeliveryMethod.ReliableOrdered && SteamLanes.SceneBoundary(op))
            {
                // A correction (Join kind 2) and repeat GateRelease are not new
                // scenes. Between load and first release everything stays ordered
                // on State, including any initial reliable AI baseline.
                var begin = op == Op.SCENE_BEGIN_LOAD ||
                            (op == Op.SCENE_JOIN && length > 1 && data[offset + 1] == 0);
                if (begin || (peer.AwaitingAiGate && op == Op.SCENE_GATE_RELEASE))
                {
                    peer.AwaitingAiGate = begin;
                    if (peer.AiEpoch != 0) signal = ++peer.AiEpoch;
                }
            }
        }
        var reliable = SteamPacketCodec.IsReliable(delivery);
        var defer = false;
        if (payload && peer.PackingEnabled && length >= WireCompression.Minimum)
        {
            // Keep large host sends off the main thread. Leave small frames,
            // latency-sensitive traffic and explicit client saves synchronous.
            defer = _isServer && reliable && lane == SteamLanes.State && length >= 8192 &&
                    WireCompression.Candidate(data, offset, length);
            if (!defer && WireCompression.TryPack(data, offset, length, delivery) is { } packed)
            {
                peer.Traffic.Encoded(length, packed.Length);
                data = packed;
                offset = 0;
                length = packed.Length;
            }
        }
        var size = length + SteamPacketCodec.HeaderSize;
        var buffer = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            var offer = kind == SteamPacketKind.Hello && _api is ISteamLaneApi ||
                        kind == SteamPacketKind.Accept && peer.LanesActive;
            SteamPacketCodec.WriteHeader(buffer, kind, delivery,
                signal != 0 ? signal : offer ? SteamLanes.Offer : peer.NextSequence(delivery));
            Buffer.BlockCopy(data, offset, buffer, SteamPacketCodec.HeaderSize, length);
            var flags = SteamPacketCodec.SendFlags(delivery);
            if (defer)
            {
                if (!peer.PendingReliable.Enqueue(buffer, size, flags, _now(), lane, delivery))
                    Disconnect(peer, "Steam reliable pending queue exceeded limit");
                return;
            }
            if (payload)
            {
                peer.Traffic.Sent(op, size, reliable);
                // Do not conflate time-based samples with the queue seen at combat send attempts.
                if (op == Op.AI_HEALTH_REPORT || op == Op.AI_HEALTH_BROADCAST || op == Op.PLAYER_DAMAGE_FORWARD)
                {
                    peer.Traffic.BeforeSend(op, SampleQueueMs(peer, lane), peer.PendingReliable.HasPending(lane));
                }
            }
            if (reliable && peer.PendingReliable.HasPending(lane))
            {
                QueueReliable(peer, buffer, size, flags, lane);
                return;
            }
            var result = SendNative(peer, buffer, size, flags, lane);
            if (result == EResult.k_EResultOK)
            {
                _statistics.IncrementPacketsSent();
                _statistics.AddBytesSent(size);
                return;
            }
            peer.SendFailures++;
            if (peer.SendFailures == 1 || peer.SendFailures % 100 == 0)
                CoopLogSystem.WriteNetworkDiagnostic($"[SteamSockets] Send failed peer={peer.EndPoint} result={result} delivery={delivery} lane={lane} bytes={size}");
            if (result == EResult.k_EResultLimitExceeded && SteamPacketCodec.IsReliable(delivery))
            {
                QueueReliable(peer, buffer, size, flags, lane);
                return;
            }
            if (SteamPacketCodec.IsReliable(delivery) || (result != EResult.k_EResultLimitExceeded && result != EResult.k_EResultIgnored))
                Disconnect(peer, $"Steam send failed: {result}");
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private EResult SendNative(SteamPeer peer, byte[] data, int length, int flags, ushort lane) =>
        lane == 0 ? _api.Send(peer.Handle, data, length, flags)
                  : ((ISteamLaneApi)_api).SendOnLane(peer.Handle, data, length, flags, lane);

    private void QueueReliable(SteamPeer peer, byte[] data, int length, int flags, ushort lane)
    {
        if (!peer.PendingReliable.Enqueue(data, length, flags, _now(), lane))
            Disconnect(peer, "Steam reliable pending queue exceeded limit");
    }

    private void FlushReliable(bool force = false)
    {
        var deadline = _now() + ReceiveBudgetSeconds;
        var attempts = 0;
        foreach (var peer in _peers.Values)
        {
            if (peer.Closed || peer.PendingReliable.Count == 0) continue;
            if (peer.PendingReliable.IsStalled(_now()))
            {
                Disconnect(peer, "Steam reliable send queue stalled");
                continue;
            }
            for (ushort lane = 0; lane < (peer.LanesActive ? SteamLanes.Count : 1); lane++)
            {
                while (!peer.Closed && peer.PendingReliable.HasPending(lane) && attempts < 64 && _now() < deadline)
                {
                    if (!peer.PendingReliable.Prepare(lane, peer.Traffic, _now(), force, out var firstAttempt)) break;
                    var frame = peer.PendingReliable.Peek(lane);
                    attempts++;
                    var result = SendNative(peer, frame.Data, frame.Data.Length, frame.Flags, lane);
                    if (result == EResult.k_EResultLimitExceeded) break;
                    if (result != EResult.k_EResultOK)
                    {
                        Disconnect(peer, $"Steam reliable retry failed: {result}");
                        break;
                    }
                    var sentAt = _now();
                    // A short backlog can start and clear between two periodic samples.
                    if (!firstAttempt && frame.Data.Length > SteamPacketCodec.HeaderSize &&
                        SteamPacketCodec.TryRead(frame.Data, frame.Data.Length, out var kind, out _, out _) && kind == SteamPacketKind.Data)
                        peer.Traffic.Retried(WireCompression.ReadOp(frame.Data, SteamPacketCodec.HeaderSize,
                                frame.Data.Length - SteamPacketCodec.HeaderSize),
                            peer.PendingReliable.OldestPendingAgeMs(sentAt, lane));
                    peer.PendingReliable.Dequeue(sentAt, lane);
                    _statistics.IncrementPacketsSent();
                    _statistics.AddBytesSent(frame.Data.Length);
                }
            }
        }
    }

    internal void Disconnect(SteamPeer peer, string reason)
    {
        if (peer.Closed) return;
        peer.Closed = true;
        _closeRequests[peer] = reason;
    }

    private void DrainDisconnects()
    {
        if (_closeRequests.Count == 0) return;
        var requests = _closeRequests.ToArray();
        _closeRequests.Clear();
        foreach (var request in requests)
        {
            var peer = request.Key;
            // Apply a fully received report before the listener removes
            // authorization and returns any unacknowledged inventory escrow.
            peer.FlushState();
            if (peer.Ready) WriteReport(peer, _now(), "disconnect");
            peer.PendingReliable.Clear();
            // A failed send can queue a disconnect before Steam dispatches the close callback.
            if (!_isServer && _api.WasRoomClosed(peer.Handle)) RoomClosedBy = peer;
            _api.Close(peer.Handle, request.Value);
            _peers.Remove(peer.Handle);
            _connected.Remove(peer);
            CoopLogSystem.WriteNetworkDiagnostic($"[SteamSockets] Disconnected peer={peer.EndPoint}: {request.Value}");
            Listener.OnPeerDisconnected(peer, new DisconnectInfo { Reason = DisconnectReason.DisconnectPeerCalled });
        }
    }

    internal void FlushQuitMetrics()
    {
        if (!_running || _quitReported) return;
        var now = _now();
        foreach (var peer in _peers.Values)
            if (peer.Ready) WriteReport(peer, now, "quit");
        _quitReported = true;
    }

    private void WriteReport(SteamPeer peer, double now, string reason)
    {
        if (_quitReported) return;
        // F10 reads the current interval without moving the automatic report boundary.
        var manual = reason == "F10";
        var traffic = manual ? peer.Traffic.Summary() : peer.Traffic.SummaryAndReset();
        var seconds = now - peer.ReportStartedAt;
        if (!manual) peer.ReportStartedAt = now;
        var report = $"[SteamMetrics] role={(_isServer ? "host" : "client")} peerId={peer.Id} reason={reason} " +
                     $"{peer.Samples.Summary(now)} appPeakB={peer.PendingReliable.PeakPendingBytes} " +
                     $"sendFailures={peer.SendFailures} wireCodec={(peer.PackingEnabled ? 1 : 0)} " +
                     $"trafficSec={seconds:F2}{peer.Hits.Summary(!manual)} {traffic}";
        if (manual) CoopLogSystem.WriteNetworkDiagnostic(report);
        else CoopSessionLog.Write("Network", report);
    }

    public void LogConnections()
    {
        var now = _now();
        foreach (var peer in _peers.Values)
        {
            if (peer.Closed) continue;
            if (TryUpdateMetrics(peer, now))
            {
                var m = peer.Metrics;
                CoopLogSystem.WriteNetworkDiagnostic(
                    $"[SteamSockets] peer={peer.EndPoint} ready={peer.Ready} ping={m.PingMs}ms " +
                    $"quality={m.LocalQuality:F2}/{m.RemoteQuality:F2} " +
                    $"pendingReliable={m.PendingReliableBytes}B pendingUnreliable={m.PendingUnreliableBytes}B " +
                    $"unacked={m.UnackedReliableBytes}B {m.QueueSummary()} " +
                    $"queuedReliable={m.AppQueueCount} queuedReliableBytes={m.AppQueueBytes}B " +
                    $"peakPendingBytes={m.AppQueuePeakBytes}B oldestPendingAgeMs={m.AppQueueAgeMs:F2} " +
                    $"sendFailures={m.SendFailures}");
            }
            if (peer.Ready) WriteReport(peer, now, "F10");
        }
    }

    public override void Stop() => Stop(false);

    internal void Stop(bool finishGuestReports)
    {
        // One bounded retry pass, then let Steam finish submitted reliable
        // bytes on a voluntary exit. No sleeping or waiting for a remote ACK.
        var linger = _running && !_isServer && finishGuestReports;
        if (linger || (_running && _isServer)) FlushReliable(force: true);
        _running = false;
        foreach (var peer in _peers.Values)
        {
            if (peer.Ready) WriteReport(peer, _now(), "stop");
            var graceful = linger && peer.Ready && !peer.Closed;
            if (graceful && peer.PendingReliable.Count > 0)
                CoopSessionLog.Write("Network", $"[SteamSockets] Unsent at close bytes={peer.PendingReliable.PendingBytes}");
            peer.Closed = true;
            peer.PendingReliable.Clear();
            _api.Close(peer.Handle, ClosingRoom ? RoomClosedReason : "Network stopped", graceful);
        }
        _peers.Clear();
        _connected.Clear();
        _closeRequests.Clear();
        while (_changes.TryDequeue(out _)) { }
        _api.Dispose();
        _listen = 0;
    }
}
