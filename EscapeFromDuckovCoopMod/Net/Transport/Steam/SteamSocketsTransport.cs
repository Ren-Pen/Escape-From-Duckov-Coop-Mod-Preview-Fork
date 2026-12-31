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
            CoopLogSystem.WriteNetworkDiagnostic($"[SteamSockets] Started role={(_isServer ? "host" : "client")} protocol={SteamPacketCodec.LobbyProtocol} metricsIntervalSec={ReportSeconds} metricsVersion=3");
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
        if (peer.Closed || !_api.GetStatus(peer.Handle, out var status))
        {
            peer.Metrics = default;
            return false;
        }
        peer.Metrics = new SteamNetworkMetrics(in status, peer, now);
        return true;
    }

    internal double SampleQueueMs(SteamPeer peer) =>
        !peer.Closed && _api.GetStatus(peer.Handle, out var status)
            ? status.m_usecQueueTime.m_SteamNetworkingMicroseconds / 1000d : -1d;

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
                if (peer.Ready || delivery != DeliveryMethod.ReliableOrdered ||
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
                if (_isServer) SendHandshake(peer, SteamPacketKind.Accept);
                if (peer.Closed) return;
                peer.Ready = true;
                peer.ReportStartedAt = _now();
                _connected.Add(peer);
                CoopLogSystem.WriteNetworkDiagnostic($"[SteamSockets] Connected peer={peer.EndPoint} version={_version}");
                Listener.OnPeerConnected(peer);
                return;
            }
            if (!peer.Ready || reader.AvailableBytes == 0) return;
            var op = (Op)buffer[SteamPacketCodec.HeaderSize];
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
                // Messages have independent boundaries. A stale Unity object or a
                // rejected RPC does not invalidate the Steam connection itself.
                Debug.LogError($"[SteamSockets] RPC failed peer={peer.EndPoint} op={buffer[SteamPacketCodec.HeaderSize]} bytes={length - SteamPacketCodec.HeaderSize} delivery={delivery}: {ex}");
            }
            finally
            {
                peer.ReceiveAgeMs = previousAge;
                peer.OvertakeMs = previousOvertake;
                peer.Traffic.Received(op, length, arrival.AgeMs, (_now() - started) * 1000d);
            }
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
        SendFrame(peer, data, offset, length, delivery, SteamPacketKind.Data);
    }

    private void SendFrame(SteamPeer peer, byte[] data, int offset, int length, DeliveryMethod delivery, SteamPacketKind kind)
    {
        if (!_running || peer.Closed) return;
        if (data == null || offset < 0 || length < 0 || offset > data.Length - length || length > SteamPacketCodec.MaxMessageSize - SteamPacketCodec.HeaderSize)
        {
            Disconnect(peer, "Message exceeds Steam transport limit");
            return;
        }
        var size = length + SteamPacketCodec.HeaderSize;
        var buffer = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            SteamPacketCodec.WriteHeader(buffer, kind, delivery, peer.NextSequence(delivery));
            Buffer.BlockCopy(data, offset, buffer, SteamPacketCodec.HeaderSize, length);
            var flags = SteamPacketCodec.SendFlags(delivery);
            if (kind == SteamPacketKind.Data && length > 0)
            {
                var op = (Op)buffer[SteamPacketCodec.HeaderSize];
                peer.Traffic.Sent(op, size, SteamPacketCodec.IsReliable(delivery));
                // Do not conflate time-based samples with the queue seen at combat send attempts.
                if (op == Op.AI_HEALTH_REPORT || op == Op.AI_HEALTH_BROADCAST || op == Op.PLAYER_DAMAGE_FORWARD)
                {
                    peer.Traffic.BeforeSend(op, SampleQueueMs(peer), peer.PendingReliable.Count > 0);
                }
            }
            if (SteamPacketCodec.IsReliable(delivery) && peer.PendingReliable.Count > 0)
            {
                QueueReliable(peer, buffer, size, flags);
                return;
            }
            var result = _api.Send(peer.Handle, buffer, size, flags);
            if (result == EResult.k_EResultOK)
            {
                _statistics.IncrementPacketsSent();
                _statistics.AddBytesSent(size);
                return;
            }
            peer.SendFailures++;
            if (peer.SendFailures == 1 || peer.SendFailures % 100 == 0)
                CoopLogSystem.WriteNetworkDiagnostic($"[SteamSockets] Send failed peer={peer.EndPoint} result={result} delivery={delivery} bytes={size}");
            if (result == EResult.k_EResultLimitExceeded && SteamPacketCodec.IsReliable(delivery))
            {
                QueueReliable(peer, buffer, size, flags);
                return;
            }
            if (SteamPacketCodec.IsReliable(delivery) || (result != EResult.k_EResultLimitExceeded && result != EResult.k_EResultIgnored))
                Disconnect(peer, $"Steam send failed: {result}");
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private void QueueReliable(SteamPeer peer, byte[] data, int length, int flags)
    {
        if (!peer.PendingReliable.Enqueue(data, length, flags, _now()))
            Disconnect(peer, "Steam reliable pending queue exceeded limit");
    }

    private void FlushReliable()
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
            while (!peer.Closed && peer.PendingReliable.Count > 0 && attempts < 64 && _now() < deadline)
            {
                var frame = peer.PendingReliable.Peek();
                attempts++;
                var result = _api.Send(peer.Handle, frame.Data, frame.Data.Length, frame.Flags);
                if (result == EResult.k_EResultLimitExceeded) break;
                if (result != EResult.k_EResultOK)
                {
                    Disconnect(peer, $"Steam reliable retry failed: {result}");
                    break;
                }
                var sentAt = _now();
                // A short backlog can start and clear between two periodic samples.
                if (frame.Data.Length > SteamPacketCodec.HeaderSize &&
                    SteamPacketCodec.TryRead(frame.Data, frame.Data.Length, out var kind, out _, out _) && kind == SteamPacketKind.Data)
                    peer.Traffic.Retried((Op)frame.Data[SteamPacketCodec.HeaderSize], peer.PendingReliable.OldestPendingAgeMs(sentAt));
                peer.PendingReliable.Dequeue(sentAt);
                _statistics.IncrementPacketsSent();
                _statistics.AddBytesSent(frame.Data.Length);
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
                     $"sendFailures={peer.SendFailures} trafficSec={seconds:F2}{peer.Hits.Summary(!manual)} {traffic}";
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
                    $"unacked={m.UnackedReliableBytes}B queue={m.NativeQueueUs}us nativeQueueMs={m.NativeQueueMs:F2} " +
                    $"queuedReliable={m.AppQueueCount} queuedReliableBytes={m.AppQueueBytes}B " +
                    $"peakPendingBytes={m.AppQueuePeakBytes}B oldestPendingAgeMs={m.AppQueueAgeMs:F2} " +
                    $"sendFailures={m.SendFailures}");
            }
            if (peer.Ready) WriteReport(peer, now, "F10");
        }
    }

    public override void Stop()
    {
        _running = false;
        foreach (var peer in _peers.Values)
        {
            if (peer.Ready) WriteReport(peer, _now(), "stop");
            peer.Closed = true;
            peer.PendingReliable.Clear();
            _api.Close(peer.Handle, ClosingRoom ? RoomClosedReason : "Network stopped");
        }
        _peers.Clear();
        _connected.Clear();
        _closeRequests.Clear();
        while (_changes.TryDequeue(out _)) { }
        _api.Dispose();
        _listen = 0;
    }
}
