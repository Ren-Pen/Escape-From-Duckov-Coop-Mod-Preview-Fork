namespace EscapeFromDuckovCoopMod;

internal enum SleepChoice : byte { Duration, Morning, Evening, Storm, StormNoon }

// The guest describes the button they pressed. Only the host advances the
// actual game clock. The observed date is for stale-request detection only.
[Rpc(Op.ENV_SLEEP_REQUEST, DeliveryMethod.ReliableOrdered, RpcDirection.ClientToServer)]
internal struct EnvSleepRequestRpc : IRpcMessage
{
    internal uint Token;
    internal SleepChoice Choice;
    internal int Minutes;
    internal long Day;
    internal int Seconds;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Token);
        writer.Put((byte)Choice);
        writer.Put(Minutes);
        writer.Put(Day);
        writer.Put(Seconds);
    }

    public void Deserialize(NetPacketReader reader)
    {
        if (reader.AvailableBytes != 21) return;
        Token = reader.GetUInt();
        Choice = (SleepChoice)reader.GetByte();
        Minutes = reader.GetInt();
        Day = reader.GetLong();
        Seconds = reader.GetInt();
    }
}

[Rpc(Op.ENV_SLEEP_RESULT, DeliveryMethod.ReliableOrdered, RpcDirection.ServerToClient)]
internal struct EnvSleepResultRpc : IRpcMessage
{
    internal uint Token;
    internal bool Accepted;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Token);
        writer.Put(Accepted);
    }

    public void Deserialize(NetPacketReader reader)
    {
        if (reader.AvailableBytes != 5) return;
        Token = reader.GetUInt();
        Accepted = reader.GetByte() == 1;
    }
}
