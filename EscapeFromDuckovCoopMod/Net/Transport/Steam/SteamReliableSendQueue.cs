namespace EscapeFromDuckovCoopMod;

using System.Threading;
using System.Threading.Tasks;

internal sealed class SteamReliableSendQueue
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private const double StallTimeoutSeconds = 20;
    // Independent retry order and stall deadlines, one memory cap per peer.
    private sealed class Frame
    {
        internal byte[] Data;
        internal int Flags;
        internal double EnqueuedAt;
        internal Task<byte[]> Packing;
        internal bool Deferred;
    }
    private readonly Queue<Frame>[] _frames = new Queue<Frame>[SteamLanes.Count];
    private static int _jobs;
    private readonly double[] _lastProgress = new double[SteamLanes.Count];
    private int _bytes;
    private int _peakBytes;

    internal int Count { get; private set; }
    internal bool HasPending(ushort lane) => _frames[lane]?.Count > 0;
    internal int PendingBytes => _bytes;
    internal int PeakPendingBytes => _peakBytes;

    internal double OldestPendingAgeMs(double now)
    {
        double oldest = 0;
        for (ushort i = 0; i < _frames.Length; i++)
            oldest = Math.Max(oldest, OldestPendingAgeMs(now, i));
        return oldest;
    }

    internal double OldestPendingAgeMs(double now, ushort lane) => HasPending(lane)
        ? Math.Max(0d, (now - _frames[lane].Peek().EnqueuedAt) * 1000d) : 0d;

    internal bool IsStalled(double now)
    {
        for (ushort i = 0; i < _frames.Length; i++)
            if (HasPending(i) && now - _lastProgress[i] >= StallTimeoutSeconds) return true;
        return false;
    }

    internal (byte[] Data, int Flags) Peek(ushort lane = 0)
    {
        var frame = _frames[lane].Peek();
        return (frame.Data, frame.Flags);
    }

    internal bool Enqueue(byte[] data, int length, int flags, double now, ushort lane = 0,
        DeliveryMethod? pack = null)
    {
        if (length > MaxBytes - _bytes) return false;
        var queue = _frames[lane] ??= new();
        if (queue.Count == 0) _lastProgress[lane] = now;
        var copy = data.AsSpan(0, length).ToArray();
        queue.Enqueue(new Frame
        {
            Data = copy, Flags = flags, EnqueuedAt = now, Deferred = pack.HasValue,
            Packing = pack.HasValue ? Schedule(copy, pack.Value) : null
        });
        Count++;
        _bytes += length;
        _peakBytes = Math.Max(_peakBytes, _bytes);
        return true;
    }

    // Only an immutable frame copy crosses threads. Neither queue state nor
    // Unity/Steam APIs can be touched by a late result after a disconnect.
    private static Task<byte[]> Schedule(byte[] raw, DeliveryMethod delivery)
    {
        if (Interlocked.Increment(ref _jobs) > 32)
        {
            Interlocked.Decrement(ref _jobs);
            return null;
        }
        try
        {
            return Task.Run(() =>
            {
                try
                {
                    const int start = SteamPacketCodec.HeaderSize;
                    return WireCompression.TryPack(raw, start, raw.Length - start, delivery);
                }
                finally { Interlocked.Decrement(ref _jobs); }
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Interlocked.Decrement(ref _jobs);
            return null;
        }
    }

    // Materialize only the head of this lane. Retrying a native send must
    // reuse precisely the same frame, even if a worker finishes afterwards.
    internal bool Prepare(ushort lane, SteamTrafficWindow traffic, double now, bool force, out bool firstAttempt)
    {
        var frame = _frames[lane].Peek();
        firstAttempt = frame.Deferred;
        if (!frame.Deferred) return true;
        var job = frame.Packing;
        if (job != null && !job.IsCompleted && !force && now - frame.EnqueuedAt < 0.05) return false;
        const int start = SteamPacketCodec.HeaderSize;
        var op = (Op)frame.Data[start];
        if (job?.Status == TaskStatus.RanToCompletion && job.Result is { } packed)
        {
            var wire = new byte[start + packed.Length];
            Buffer.BlockCopy(frame.Data, 0, wire, 0, start);
            Buffer.BlockCopy(packed, 0, wire, start, packed.Length);
            traffic.Encoded(frame.Data.Length - start, packed.Length);
            _bytes -= frame.Data.Length - wire.Length;
            frame.Data = wire;
        }
        frame.Packing = null;
        frame.Deferred = false;
        traffic.Sent(op, frame.Data.Length, true);
        return true;
    }

    internal void Dequeue(double now, ushort lane = 0)
    {
        _bytes -= _frames[lane].Dequeue().Data.Length;
        Count--;
        _lastProgress[lane] = now;
    }

    internal void Clear()
    {
        foreach (var queue in _frames) queue?.Clear();
        Count = 0;
        _bytes = 0;
        _peakBytes = 0;
        Array.Clear(_lastProgress, 0, _lastProgress.Length);
    }
}
