using System.IO;
using System.Text;

namespace EscapeFromDuckovCoopMod;

// Map data is independent of combat: no spawns, watcher registrations, or reliable traffic.
internal struct EnemyMapEntry
{
    public int Id;
    public Vector3 Position;
    public Teams Team;
    public bool IsBoss;
    public int SceneBuildIndex;
    public string Preset;
    public CharacterMainControl Local; // client only
}

[Rpc(Op.AI_MAP_REQUEST, DeliveryMethod.Unreliable, RpcDirection.ClientToServer)]
internal struct EnemyMapRequestRpc : IRpcMessage
{
    internal uint Token;
    internal int Scene;
    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Token);
        writer.Put(Scene);
    }

    public void Deserialize(NetPacketReader reader)
    {
        if (reader.AvailableBytes != 8) throw new InvalidDataException("Invalid map request");
        Token = reader.GetUInt();
        Scene = reader.GetInt();
    }
}

[Rpc(Op.AI_MAP_PAGE, DeliveryMethod.Unreliable, RpcDirection.ServerToClient)]
internal struct EnemyMapPageRpc : IRpcMessage
{
    // Up to 14 x (20 fixed bytes + 2 length bytes + 48 UTF-8 bytes) per datagram.
    internal const int PageSize = 14;
    internal const int MaxPages = 64;
    internal const int MaxNameBytes = 48;
    internal uint Token;
    internal byte Page;
    internal byte Pages;
    internal IReadOnlyList<EnemyMapEntry> Entries;
    internal int Offset;

    public void Serialize(NetDataWriter writer)
    {
        var count = Math.Min(PageSize, Entries.Count - Offset);
        writer.Put(Token);
        writer.Put(Page);
        writer.Put(Pages);
        writer.Put((byte)count);
        for (var i = 0; i < count; i++)
        {
            var e = Entries[Offset + i];
            writer.Put(e.Id);
            writer.PutVector3(e.Position);
            writer.Put((short)e.SceneBuildIndex);
            writer.Put((byte)e.Team);
            writer.Put(e.IsBoss);
            var name = e.Preset ?? string.Empty;
            writer.Put(Encoding.UTF8.GetByteCount(name) <= MaxNameBytes ? name : string.Empty);
        }
    }

    public void Deserialize(NetPacketReader reader)
    {
        if (reader.AvailableBytes < 7 || reader.AvailableBytes > 1024) throw new InvalidDataException("Invalid map page size");
        Token = reader.GetUInt();
        Page = reader.GetByte();
        Pages = reader.GetByte();
        var count = reader.GetByte();
        if (Token == 0 || Pages == 0 || Pages > MaxPages || Page >= Pages || count > PageSize ||
            (Page + 1 < Pages && count != PageSize) || (count == 0 && Pages != 1))
            throw new InvalidDataException("Invalid map page");

        var entries = new EnemyMapEntry[count];
        for (var i = 0; i < count; i++)
        {
            if (reader.AvailableBytes < 22) throw new InvalidDataException("Incomplete map entry");
            var id = reader.GetInt();
            var pos = reader.GetVector3();
            var scene = reader.GetShort();
            var team = (Teams)reader.GetByte();
            var boss = reader.GetBool();
            var key = reader.GetString();
            if (id == 0 || reader.AvailableBytes < 0 || Encoding.UTF8.GetByteCount(key) > MaxNameBytes ||
                float.IsNaN(pos.sqrMagnitude) || float.IsInfinity(pos.sqrMagnitude))
                throw new InvalidDataException("Invalid map entry");
            entries[i] = new EnemyMapEntry
            {
                Id = id, Position = pos, SceneBuildIndex = scene, Team = team, IsBoss = boss, Preset = key
            };
        }
        if (reader.AvailableBytes != 0) throw new InvalidDataException("Trailing map data");
        Entries = entries;
        Offset = 0;
    }
}
