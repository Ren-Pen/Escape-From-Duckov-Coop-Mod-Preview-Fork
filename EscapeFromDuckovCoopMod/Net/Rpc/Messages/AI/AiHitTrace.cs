namespace EscapeFromDuckovCoopMod;

// Optional v2 trailer, after all gameplay fields. Only the direct reply to the
// attacker echoes an ID. Timing data must never affect damage or hit validation.
internal struct AiHitTrace
{
    private const ushort Marker = 0xD701;
    private const ushort PathMarker = 0xD702;
    private const int RequestSize = sizeof(ushort) + sizeof(uint);
    private const int ReplySize = RequestSize + 3 * sizeof(float);
    private const int PathReplySize = ReplySize + sizeof(float) + sizeof(double);
    internal uint Id;
    internal float HostAgeMs, HostApplyMs, HostQueueMs;
    internal bool IncludePath;
    internal float HostOvertakeMs;
    internal double HostElapsedMs;

    internal void Write(NetDataWriter writer, bool reply)
    {
        if (Id == 0) return;
        writer.Put(IncludePath ? PathMarker : Marker);
        writer.Put(Id);
        if (!reply) return;
        writer.Put(HostAgeMs);
        writer.Put(HostApplyMs);
        writer.Put(HostQueueMs);
        if (!IncludePath) return;
        writer.Put(HostOvertakeMs);
        writer.Put(HostElapsedMs);
    }

    internal static AiHitTrace Read(NetDataReader reader, bool reply)
    {
        var size = reader.AvailableBytes;
        if (reply ? size != ReplySize && size != PathReplySize : size != RequestSize)
            return default;
        var marker = reader.GetUShort();
        var path = marker == PathMarker;
        if ((!path && marker != Marker) || (reply && path != (size == PathReplySize))) return default;
        var trace = new AiHitTrace { Id = reader.GetUInt(), IncludePath = path };
        if (!reply) return trace;
        trace.HostAgeMs = ReadMs(reader);
        trace.HostApplyMs = ReadMs(reader);
        trace.HostQueueMs = ReadMs(reader);
        if (path)
        {
            trace.HostOvertakeMs = ReadMs(reader);
            var elapsed = reader.GetDouble();
            trace.HostElapsedMs = elapsed >= 0 && elapsed < double.PositiveInfinity ? elapsed : -1;
        }
        return trace;
    }

    private static float ReadMs(NetDataReader reader)
    {
        var ms = reader.GetFloat();
        return ms >= 0 && ms < float.PositiveInfinity ? ms : -1;
    }
}
