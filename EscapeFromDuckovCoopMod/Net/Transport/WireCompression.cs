using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace EscapeFromDuckovCoopMod;

// One optional envelope for connected traffic on both transports. The caller
// keeps the original delivery, sequence and lane. No knowledge of save formats.
internal static class WireCompression
{
    internal const uint Offer = 0x57430101;
    internal const byte Marker = (byte)Op.PACKED_FRAME;
    internal const int Minimum = 768;
    private const int Limit = 512 * 1024;
    private const int DigestSize = 32;
    // marker, version, delivery, original opcode, decoded length, digest, deflate
    private const int Prefix = 8;
    private const int Header = Prefix + DigestSize;

    internal static Op ReadOp(byte[] data, int offset, int length) =>
        (Op)data[offset + (length > Header && data[offset] == Marker ? 3 : 0)];

    // A sample from the middle avoids most already packed/encrypted payloads,
    // even when surrounded by a plain-text transaction or fragmentation header.
    internal static bool Candidate(byte[] data, int offset, int length)
    {
        if (length < Minimum || length > Limit || data == null || offset < 0 ||
            offset > data.Length - length || data[offset] == Marker) return false;
        Span<byte> seen = stackalloc byte[256];
        seen.Clear();
        var distinct = 0;
        var start = offset + (length - 256) / 2;
        for (var i = start; i < start + 256; i++)
        {
            var value = data[i];
            if (seen[value] != 0) continue;
            seen[value] = 1;
            if (++distinct > 144) return false;
        }
        return true;
    }

    // Check both representations: DeflateStream can accept truncated padding
    // or trailing input. This is an integrity check, not peer authentication.
    private static byte[] Digest(byte[] frame, int at, int length, byte[] raw, int start, int size)
    {
        using var hash = SHA256.Create();
        hash.TransformBlock(frame, at, Prefix, null, 0);
        hash.TransformBlock(frame, at + Header, length - Header, null, 0);
        hash.TransformBlock(raw, start, size, null, 0);
        hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return hash.Hash;
    }

    internal static byte[] TryPack(byte[] source, int offset, int length, DeliveryMethod delivery)
    {
        if (!Candidate(source, offset, length)) return null;
        try
        {
            using var stream = new MemoryStream(Math.Min(16 * 1024, length));
            stream.Position = Header;
            using (var zip = new DeflateStream(stream, System.IO.Compression.CompressionLevel.Fastest, true))
                zip.Write(source, offset, length);
            if (stream.Length > length - length / 16 || stream.Length <= Header) return null;
            var frame = stream.ToArray();
            frame[0] = Marker;
            frame[1] = 1;
            frame[2] = (byte)delivery;
            frame[3] = source[offset];
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), length);
            Digest(frame, 0, frame.Length, source, offset, length).CopyTo(frame, Prefix);
            return frame;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null; // Original bytes and ordered position are still available.
        }
    }

    internal static byte[] Unpack(byte[] source, int offset, int length, DeliveryMethod delivery,
        int maxRaw = Limit)
    {
        if (length <= Header || length >= Limit || source == null || offset < 0 ||
            offset > source.Length - length || source[offset] != Marker || source[offset + 1] != 1 ||
            source[offset + 2] != (byte)delivery || source[offset + 3] == Marker)
            throw new InvalidDataException("Invalid packet envelope");
        var size = BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(offset + 4, 4));
        if (size < Minimum || size > Limit || size > maxRaw || length > size - size / 16)
            throw new InvalidDataException("Invalid decoded packet length");
        using var stream = new MemoryStream(source, offset + Header, length - Header, false);
        using var zip = new DeflateStream(stream, CompressionMode.Decompress);
        var raw = new byte[size];
        for (var pos = 0; pos < size;)
        {
            var count = zip.Read(raw, pos, size - pos);
            if (count == 0) throw new InvalidDataException("Truncated compressed packet");
            pos += count;
        }
        if (zip.ReadByte() != -1 || raw[0] != source[offset + 3] ||
            !source.AsSpan(offset + Prefix, DigestSize).SequenceEqual(Digest(source, offset, length, raw, 0, size)))
            throw new InvalidDataException("Packet integrity check failed");
        return raw;
    }
}
