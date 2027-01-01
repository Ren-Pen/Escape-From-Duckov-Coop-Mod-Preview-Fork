namespace EscapeFromDuckovCoopMod;

internal static class SteamLanes
{
    // ReliableOrdered Hello/Accept never use their sequence for filtering.
    // Keep their v2 payload byte-for-byte compatible with single-lane peers.
    internal const uint Offer = 0x4C4E0401;
    internal const ushort Combat = 0, Motion = 1, Events = 2, State = 3;
    internal const int Count = 4;

    internal static bool OrderedAi(Op op) => op is Op.AI_SPAWN or Op.AI_DESPAWN or
        Op.AI_ACTIVATION_STATE or Op.AI_SNAPSHOT_CHUNK or Op.AI_HEALTH_BROADCAST or Op.AI_BUFF_BROADCAST;

    internal static bool SceneBoundary(Op op) => op is Op.SCENE_BEGIN_LOAD or Op.SCENE_GATE_RELEASE or Op.SCENE_JOIN;

    // This allowlist is intentionally narrow. All shared-home chunks and
    // transactions must retain send order, including the loadout before a
    // withdrawal acknowledgement. Move the entire reliable AI lifecycle
    // together so a late snapshot can't undo a hit or resurrect a despawn.
    internal static ushort For(Op op) => op switch
    {
        Op.FIRE_REQUEST or Op.FIRE_EVENT or Op.AI_HEALTH_REPORT or Op.AI_BUFF_REPORT => Combat,
        _ when OrderedAi(op) => Combat,
        Op.POSITION_UPDATE or Op.ANIM_SYNC or Op.VEHICLE_TRANSFORM_SYNC or
            Op.AI_STATE_UPDATE or Op.AI_STATE_BATCH or Op.DAMAGE_STATS_REPORT => Motion,
        Op.CHAT_SEND or Op.CHAT_MESSAGE or Op.SQUAD_PING or Op.AI_MAP_REQUEST or
            Op.AI_MAP_PAGE or Op.AUDIO_EVENT or Op.FOOTSTEP or Op.AI_POPTEXT or
            Op.AI_VOICE_SOUND or Op.AI_SOUND_EVENT => Events,
        _ => State
    };
}
