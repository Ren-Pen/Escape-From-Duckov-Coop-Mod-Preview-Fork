using Steamworks;

namespace EscapeFromDuckovCoopMod;

// A local snapshot of one connection. Pending and sent-but-unacknowledged
// bytes are separate populations. Unknown Steam readings stay negative.
internal readonly struct SteamNetworkMetrics
{
    internal readonly bool IsValid;
    internal readonly double SampleTime;
    internal readonly int PingMs;
    internal readonly float LocalQuality, RemoteQuality;
    internal readonly int PendingReliableBytes, PendingUnreliableBytes, UnackedReliableBytes;
    internal readonly long NativeQueueUs;
    // Connection-wide queue time is only defined for single-lane connections.
    internal double NativeQueueMs => NativeQueueUs / 1000d;
    internal readonly int AppQueueCount, AppQueueBytes, AppQueuePeakBytes, SendFailures;
    internal readonly double AppQueueAgeMs;

    internal SteamNetworkMetrics(in SteamNetConnectionRealTimeStatus_t status, SteamPeer peer, double now)
    {
        IsValid = true;
        SampleTime = now;
        PingMs = status.m_nPing;
        LocalQuality = status.m_flConnectionQualityLocal;
        RemoteQuality = status.m_flConnectionQualityRemote;
        PendingReliableBytes = status.m_cbPendingReliable;
        PendingUnreliableBytes = status.m_cbPendingUnreliable;
        UnackedReliableBytes = status.m_cbSentUnackedReliable;
        NativeQueueUs = status.m_usecQueueTime.m_SteamNetworkingMicroseconds;
        AppQueueCount = peer.PendingReliable.Count;
        AppQueueBytes = peer.PendingReliable.PendingBytes;
        AppQueuePeakBytes = peer.PendingReliable.PeakPendingBytes;
        AppQueueAgeMs = peer.PendingReliable.OldestPendingAgeMs(now);
        SendFailures = peer.SendFailures;
    }
}
