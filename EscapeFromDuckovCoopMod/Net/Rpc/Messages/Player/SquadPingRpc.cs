using System.IO;

namespace EscapeFromDuckovCoopMod;

internal enum PingKind : byte { Move, Danger, Enemy, Item, Container, Exit, Rescue, Facility, Entrance, Passage, Barrel }
internal enum PingAction : byte { Place, Cancel, Acknowledge, Decline }
internal enum PingReply : byte { None, Received, Declined }

// No actor references or free-form text. A marker is a snapshot, never a
// subscription to the position or inventory of the object under the cursor.
[Rpc(Op.SQUAD_PING, DeliveryMethod.ReliableOrdered, RpcDirection.Bidirectional)]
internal struct SquadPingRpc : IRpcMessage
{
    internal PingAction Action;
    internal int Id;
    internal string Scene, Owner, Responder, LandmarkKey;
    internal PingKind Kind;
    internal Vector3 Position;
    internal int ItemTypeId;
    internal byte ItemLevel;
    internal bool Urgent => Kind is PingKind.Enemy or PingKind.Danger or PingKind.Barrel;
    internal bool IsReply => Action is PingAction.Acknowledge or PingAction.Decline;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put((byte)Action);
        writer.Put(Id);
        writer.Put(Scene);
        writer.Put(Owner);
        if (IsReply) writer.Put(Responder);
        if (Action != PingAction.Place) return;
        writer.Put((byte)Kind);
        writer.PutVector3(Position);
        if (Kind == PingKind.Item)
        {
            writer.Put(ItemTypeId);
            if (ItemLevel != 0) writer.Put(ItemLevel);
        }
        if (Kind == PingKind.Container && LandmarkKey != null) writer.Put(LandmarkKey);
        if (Kind is PingKind.Facility or PingKind.Passage) writer.Put(LandmarkKey ?? "-");
    }

    public void Deserialize(NetPacketReader reader)
    {
        if (reader.AvailableBytes is < 9 or > 512) throw new InvalidDataException("Ping length");
        Action = (PingAction)reader.GetByte();
        Id = reader.GetInt();
        Scene = ReadId(reader);
        Owner = ReadId(reader);
        if (Action > PingAction.Decline || Id == 0) throw new InvalidDataException("Ping action");
        if (IsReply) Responder = ReadId(reader);
        if (Action == PingAction.Place)
        {
            if (reader.AvailableBytes < 13) throw new InvalidDataException("Ping position");
            Kind = (PingKind)reader.GetByte();
            Position = reader.GetVector3();
            if (Kind > PingKind.Barrel || !(Position.sqrMagnitude < 1e12f)) throw new InvalidDataException("Ping target");
            if (Kind == PingKind.Item)
            {
                if (reader.AvailableBytes is not (4 or 5) || (ItemTypeId = reader.GetInt()) <= 0)
                    throw new InvalidDataException("Ping item");
                if (reader.AvailableBytes == 1 && (ItemLevel = reader.GetByte()) is < 1 or > 7)
                    throw new InvalidDataException("Ping item level");
            }
            if (Kind is PingKind.Facility or PingKind.Passage || Kind == PingKind.Container && reader.AvailableBytes != 0)
            {
                var key = ReadId(reader);
                if (key != "-")
                {
                    if (!IsLandmarkKey(key)) throw new InvalidDataException("Ping landmark");
                    LandmarkKey = key;
                }
            }
        }
        if (reader.AvailableBytes != 0) throw new InvalidDataException("Trailing ping data");
    }

    internal const string DoorKey = "Coop_Door";

    // This restricts only the caption on the wire. Unknown and unnamed
    // interactables are still marked. Avoid accepting arbitrary UI messages.
    internal static bool IsLandmarkKey(string key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 96 ||
            !(key.StartsWith("Building_", StringComparison.Ordinal) ||
              key.StartsWith("UI_LootBox_", StringComparison.Ordinal) ||
              key.StartsWith("UI_Interact_", StringComparison.Ordinal) ||
              key.StartsWith("Interact_", StringComparison.Ordinal) ||
              key.StartsWith("MerchantName_", StringComparison.Ordinal) ||
              key.StartsWith("Character_", StringComparison.Ordinal) ||
              key.StartsWith("PerkTree_", StringComparison.Ordinal) ||
              key.StartsWith("MiniGame_", StringComparison.Ordinal) ||
              key.StartsWith("Num_", StringComparison.Ordinal) ||
              key is DoorKey or "UI_Sleep" or "UI_Inventory_Storage" or "UI_Build" or "SleepView" or
                  "SleepView_Sleep" or "BaseSkin" or "StorageDock_Title" or "Endowment_Selection" or
                  "UI_Trade" or "UI_Salemachine" or "UI_ATM" or "UI_ActivateBeacon" or "UI_Cook" or
                  "UI_Crafting" or "UI_Drink" or "UI_Eat" or "UI_Enter" or "UI_Exit" or "UI_GoOut" or
                  "UI_Leave" or "UI_MasterKey_Register" or "UI_MusicSelect_Last" or "UI_MusicSelect_Next" or
                  "UI_ReselectDifficultyAndEndowment" or "UI_UnlockFinal_03" or "UI_WeakUp" or "UI_Wishlist")) return false;
        foreach (char c in key)
            if (!(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_')) return false;
        return true;
    }

    private static string ReadId(NetPacketReader reader)
    {
        if (reader.AvailableBytes < 2) throw new InvalidDataException("Missing ping ID");
        // LiteNetLib writes the UTF-8 length plus one. The reader may wrap a
        // larger pooled buffer, so validate against this packet before decoding.
        var length = reader.PeekUShort() - 1;
        if (length <= 0 || length > reader.AvailableBytes - 2) throw new InvalidDataException("Ping ID length");
        var id = reader.GetString();
        if (string.IsNullOrWhiteSpace(id) || id.Length > 96 || reader.AvailableBytes < 0)
            throw new InvalidDataException("Invalid ping ID");
        return id;
    }
}
