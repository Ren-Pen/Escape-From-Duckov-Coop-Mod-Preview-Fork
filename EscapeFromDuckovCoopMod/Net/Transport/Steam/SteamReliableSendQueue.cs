namespace EscapeFromDuckovCoopMod;

internal sealed class SteamReliableSendQueue
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private const double StallTimeoutSeconds = 20;
    private readonly Queue<(byte[] Data, int Flags, double EnqueuedAt)> _frames = new();
    private int _bytes;
    private int _peakBytes;
    private double _lastProgress;

    internal int Count => _frames.Count;
    internal int PendingBytes => _bytes;
    internal int PeakPendingBytes => _peakBytes;
    
    internal double OldestPendingAgeMs(double now)
    {
        if (_frames.Count == 0)
            return 0d;

        return Math.Max(0d, (now - _frames.Peek().EnqueuedAt) * 1000d);
    }
    
    internal bool IsStalled(double now) => Count > 0 && now - _lastProgress >= StallTimeoutSeconds;
    internal (byte[] Data, int Flags) Peek()
    {
        var frame = _frames.Peek();
        return (frame.Data, frame.Flags);
    }

    internal bool Enqueue(byte[] data, int length, int flags, double now)
    {
        if (length > MaxBytes - _bytes) return false;
        if (Count == 0) _lastProgress = now;
        _frames.Enqueue((data.AsSpan(0, length).ToArray(), flags, now));
        _bytes += length;
        _peakBytes = Math.Max(_peakBytes, _bytes);
        return true;
    }

    internal void Dequeue(double now)
    {
        _bytes -= _frames.Dequeue().Data.Length;
        _lastProgress = now;
    }

    internal void Clear()
    {
        _frames.Clear();
        _bytes = 0;
        _peakBytes = 0;
        _lastProgress = 0d;
    }
}
