using System.Globalization;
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
    internal readonly bool LanesActive;
    private readonly long _combatUs, _motionUs, _eventsUs, _stateUs;
    internal readonly int AppQueueCount, AppQueueBytes, AppQueuePeakBytes, SendFailures;
    internal readonly double AppQueueAgeMs;

    internal SteamNetworkMetrics(in SteamNetConnectionRealTimeStatus_t status, SteamPeer peer, double now,
        bool lanesSampled = false)
    {
        IsValid = true;
        SampleTime = now;
        PingMs = status.m_nPing;
        LocalQuality = status.m_flConnectionQualityLocal;
        RemoteQuality = status.m_flConnectionQualityRemote;
        PendingReliableBytes = status.m_cbPendingReliable;
        PendingUnreliableBytes = status.m_cbPendingUnreliable;
        UnackedReliableBytes = status.m_cbSentUnackedReliable;
        LanesActive = peer.LanesActive;
        NativeQueueUs = LanesActive ? -1 : status.m_usecQueueTime.m_SteamNetworkingMicroseconds;
        // Snapshot values, never the array: the next poll reuses it, and a
        // failed lane query must not report stale values as a fresh sample.
        var lanes = peer.LaneStatus;
        if (lanesSampled && lanes != null && lanes.Length >= SteamLanes.Count)
        {
            _combatUs = lanes[SteamLanes.Combat].m_usecQueueTime.m_SteamNetworkingMicroseconds;
            _motionUs = lanes[SteamLanes.Motion].m_usecQueueTime.m_SteamNetworkingMicroseconds;
            _eventsUs = lanes[SteamLanes.Events].m_usecQueueTime.m_SteamNetworkingMicroseconds;
            _stateUs = lanes[SteamLanes.State].m_usecQueueTime.m_SteamNetworkingMicroseconds;
        }
        else _combatUs = _motionUs = _eventsUs = _stateUs = -1;
        AppQueueCount = peer.PendingReliable.Count;
        AppQueueBytes = peer.PendingReliable.PendingBytes;
        AppQueuePeakBytes = peer.PendingReliable.PeakPendingBytes;
        AppQueueAgeMs = peer.PendingReliable.OldestPendingAgeMs(now);
        SendFailures = peer.SendFailures;
    }

    internal double LaneQueueMs(ushort lane) => (lane switch
    {
        SteamLanes.Combat => _combatUs,
        SteamLanes.Motion => _motionUs,
        SteamLanes.Events => _eventsUs,
        SteamLanes.State => _stateUs,
        _ => -1L
    }) / 1000d;

    internal string QueueSummary() => LanesActive
        ? $"lanes=4 combatQueueMs={Ms(_combatUs)} motionQueueMs={Ms(_motionUs)} " +
          $"eventsQueueMs={Ms(_eventsUs)} stateQueueMs={Ms(_stateUs)}"
        : $"queue={NativeQueueUs}us nativeQueueMs={NativeQueueMs:F2}";

    private static string Ms(long us) =>
        us < 0 ? "NA" : (us / 1000d).ToString("F2", CultureInfo.InvariantCulture);
}
