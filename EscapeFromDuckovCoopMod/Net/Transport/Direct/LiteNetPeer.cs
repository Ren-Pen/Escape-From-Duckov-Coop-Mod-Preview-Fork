using System.IO;
using System.Net;

namespace EscapeFromDuckovCoopMod;

internal sealed class LiteNetPeer : CoopPeer
{
    private enum Packing { Plain, AwaitHost, AwaitClient, Enabled, Failed }
    private Packing _packing;
    private readonly LiteNetLib.NetPeer _peer;
    public LiteNetPeer(LiteNetLib.NetPeer peer) => _peer = peer;
    public override int Id => _peer.Id;
    public override EndPoint EndPoint => _peer.EndPoint;
    public override int Ping => _peer.Ping;
    public override ConnectionState ConnectionState => _peer.ConnectionState;
    internal int ReliableQueueLength => _peer.GetPacketsCountInReliableQueue(0, true);
    internal void Negotiate(bool host)
    {
        _packing = host ? Packing.AwaitClient : Packing.AwaitHost;
        if (host) Confirm();
    }

    private void Confirm()
    {
        var ack = new NetDataWriter();
        ack.Put(WireCompression.Marker);
        ack.Put(WireCompression.Offer);
        _peer.Send(ack, DeliveryMethod.ReliableOrdered);
    }

    public override void Send(byte[] data, int offset, int length, DeliveryMethod deliveryMethod)
    {
        if (_packing == Packing.Failed) return;
        // Only channel 0's ordered packets cannot overtake the host's ack.
        if (_packing == Packing.Enabled ||
            (_packing == Packing.AwaitClient && deliveryMethod == DeliveryMethod.ReliableOrdered))
        {
            var packed = WireCompression.TryPack(data, offset, length, deliveryMethod);
            if (packed != null)
            {
                _peer.Send(packed, deliveryMethod);
                return;
            }
        }
        _peer.Send(data, offset, length, deliveryMethod);
    }

    internal CoopPacketReader Decode(LiteNetLib.NetPacketReader reader, byte channel, DeliveryMethod delivery)
    {
        if (_packing == Packing.Failed) return null;
        var length = reader.AvailableBytes;
        if (length == 0 || reader.RawData[reader.Position] != WireCompression.Marker)
            return new CoopPacketReader(reader.RawData, reader.Position, length);
        try
        {
            if (length == 1 + sizeof(uint))
            {
                if (_packing is not (Packing.AwaitHost or Packing.AwaitClient) ||
                    channel != 0 || delivery != DeliveryMethod.ReliableOrdered ||
                    reader.GetByte() != WireCompression.Marker || reader.GetUInt() != WireCompression.Offer)
                    throw new InvalidDataException("Invalid direct compression acknowledgement");
                if (_packing == Packing.AwaitHost) Confirm();
                _packing = Packing.Enabled;
                return null;
            }
            // On the host, unordered client data can arrive before the reply.
            if (_packing is not (Packing.AwaitClient or Packing.Enabled))
                throw new InvalidDataException("Direct compression was not negotiated");
            var raw = WireCompression.Unpack(reader.RawData, reader.Position, length, delivery);
            return new CoopPacketReader(raw, 0, raw.Length);
        }
        catch
        {
            // Disconnect is queued. Stop already queued dependent RPCs too.
            Fail();
            throw;
        }
    }

    internal void Fail()
    {
        if (_packing == Packing.Failed) return;
        _packing = Packing.Failed;
        _peer.Disconnect();
    }

    public override void Disconnect() => _peer.Disconnect();
}
