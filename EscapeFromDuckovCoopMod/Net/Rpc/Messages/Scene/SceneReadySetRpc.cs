using LiteNetLib;
using LiteNetLib.Utils;

namespace EscapeFromDuckovCoopMod;

[Rpc(Op.SCENE_READY_SET, DeliveryMethod.ReliableOrdered, RpcDirection.Bidirectional)]
public struct SceneReadySetRpc : IRpcMessage
{
    public string PlayerId;
    public bool IsReady;
    public uint VoteId;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(PlayerId ?? string.Empty);
        writer.Put(IsReady);
        if (VoteId != 0) writer.Put(VoteId);
    }

    public void Deserialize(NetPacketReader reader)
    {
        PlayerId = reader.GetString();
        IsReady = reader.GetBool();
        VoteId = reader.AvailableBytes >= sizeof(uint) ? reader.GetUInt() : 0;
    }
}
