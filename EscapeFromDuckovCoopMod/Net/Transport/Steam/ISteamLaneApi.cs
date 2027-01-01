using Steamworks;

namespace EscapeFromDuckovCoopMod;

// Optional per-connection capability. Once configured, send failures must stay
// on the original lane so that retrying cannot reorder reliable messages.
internal interface ISteamLaneApi
{
    bool TryConfigureLanes(uint connection);
    EResult SendOnLane(uint connection, byte[] data, int length, int flags, ushort lane);
    bool TryLaneStatus(uint connection, out SteamNetConnectionRealTimeStatus_t status,
        SteamNetConnectionRealTimeLaneStatus_t[] lanes);
}
