using LiteNetLib;
using LiteNetLib.Utils;

namespace EscapeFromDuckovCoopMod;

[Rpc(Op.SCENE_CANCEL, DeliveryMethod.ReliableOrdered, RpcDirection.Bidirectional)]
public struct SceneVoteCancelRpc : IRpcMessage
{
    public uint VoteId;

    public void Serialize(NetDataWriter writer)
    {
        if (VoteId != 0) writer.Put(VoteId);
    }

    public void Deserialize(NetPacketReader reader)
    {
        VoteId = reader.AvailableBytes == sizeof(uint) ? reader.GetUInt() : 0;
    }
}
