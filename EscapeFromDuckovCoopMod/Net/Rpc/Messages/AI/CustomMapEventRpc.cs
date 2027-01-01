using System.IO;

namespace EscapeFromDuckovCoopMod;

internal enum CustomMapAction : byte { Sync, Lab, Altar, Portal, Snapshot, Update }
internal enum PortalPhase : byte { Shut, Waking, Open }

// A client can request an interaction, never a preset, position or spawn count.
[Rpc(Op.CUSTOM_MAP_EVENT, DeliveryMethod.ReliableOrdered, RpcDirection.Bidirectional)]
internal struct CustomMapEventRpc : IRpcMessage
{
    internal CustomMapAction Action;
    internal int Raid, Cycle, ForLevel;
    internal bool Rung;
    internal PortalPhase Phase;
    internal float Charge;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put((byte)Action);
        writer.Put(Raid);
        writer.Put(Cycle);
        if (Action == CustomMapAction.Snapshot) writer.Put(ForLevel);
        if (Action is CustomMapAction.Snapshot or CustomMapAction.Update)
        {
            writer.Put(Rung);
            writer.Put((byte)Phase);
            writer.Put(Charge);
        }
    }

    public void Deserialize(NetPacketReader reader)
    {
        if (reader.AvailableBytes < 9) throw new InvalidDataException("Short custom map event");
        Action = (CustomMapAction)reader.GetByte();
        Raid = reader.GetInt();
        Cycle = reader.GetInt();
        if (Action > CustomMapAction.Update || Cycle < 0)
            throw new InvalidDataException("Invalid custom map event");
        if (Action == CustomMapAction.Snapshot)
        {
            if (reader.AvailableBytes != 10) throw new InvalidDataException("Invalid custom map snapshot");
            ForLevel = reader.GetInt();
        }
        if (Action is CustomMapAction.Snapshot or CustomMapAction.Update)
        {
            if (reader.AvailableBytes != 6) throw new InvalidDataException("Invalid custom map state");
            Rung = reader.GetBool();
            Phase = (PortalPhase)reader.GetByte();
            Charge = reader.GetFloat();
            if (Phase > PortalPhase.Open || !(Charge >= 0f && Charge <= 90f))
                throw new InvalidDataException("Invalid custom map portal");
        }
        else if (reader.AvailableBytes != 0) throw new InvalidDataException("Trailing custom map data");
    }
}
