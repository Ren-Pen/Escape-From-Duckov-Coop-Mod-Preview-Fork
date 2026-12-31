namespace EscapeFromDuckovCoopMod;

internal readonly struct SteamArrival
{
    internal readonly long Number, ReceivedUs;
    internal readonly ushort Lane;
    internal readonly double AgeMs;

    internal SteamArrival(long number, long receivedUs, ushort lane, double ageMs)
    {
        Number = number;
        ReceivedUs = receivedUs;
        Lane = lane;
        AgeMs = ageMs;
    }
}

// Steam assigns sequential message numbers per lane, across delivery modes.
// Compare local SDK receive timestamps, never clocks from two different PCs.
internal sealed class SteamDeliveryHistory
{
    private readonly SteamArrival[] _recent = new SteamArrival[256];
    private int _next, _count;

    internal double Observe(in SteamArrival current, DeliveryMethod delivery, Op op)
    {
        if (current.Number <= 0 || current.ReceivedUs <= 0 || !(current.AgeMs >= 0)) return -1;
        if (!SteamPacketCodec.IsReliable(delivery))
        {
            _recent[_next] = current;
            _next = (_next + 1) % _recent.Length;
            if (_count < _recent.Length) _count++;
            return -1;
        }

        if (op != Op.AI_HEALTH_REPORT && op != Op.AI_HEALTH_BROADCAST) return -1;
        // A later-numbered unreliable message already arrived. This is a
        // lower bound on the gap observed, not a measurement of packet loss.
        var first = current.ReceivedUs;
        for (var i = 0; i < _count; i++)
        {
            ref readonly var other = ref _recent[i];
            if (other.Lane == current.Lane && other.Number > current.Number && other.ReceivedUs < first)
                first = other.ReceivedUs;
        }
        return (current.ReceivedUs - first) / 1000d;
    }
}
