using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace EscapeFromDuckovCoopMod;

// Optional Steam Kind 6 encoding. Raw profiles keep Revision == 0.
internal static class SharedLoadoutPacking
{
    internal const long Revision = -0x4C4401L; // "LD" v1
    private const int Minimum = 1024;
    private const int Maximum = 32 * 1024;
    private const int DigestSize = 32;
    private const int HeaderSize = DigestSize + sizeof(ushort);

    // Cover the entire encoded stream as well as its decoded bytes. Some
    // DeflateStream implementations tolerate a truncated end or trailing bytes.
    private static byte[] Digest(byte[] wire, byte[] raw)
    {
        using var hash = SHA256.Create();
        hash.TransformBlock(wire, DigestSize, wire.Length - DigestSize, wire, DigestSize);
        hash.TransformBlock(raw, 0, raw.Length, raw, 0);
        hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return hash.Hash;
    }

    internal static bool TryPack(byte[] raw, out byte[] packed)
    {
        packed = null;
        if (raw == null || raw.Length < Minimum || raw.Length > Maximum) return false;
        try
        {
            using var stream = new MemoryStream(raw.Length + HeaderSize + 64);
            stream.Position = HeaderSize;
            using (var deflate = new DeflateStream(stream, System.IO.Compression.CompressionLevel.Fastest, true))
                deflate.Write(raw, 0, raw.Length);
            if (stream.Length >= raw.Length || stream.Length <= HeaderSize) return false;
            var wire = stream.ToArray();
            BinaryPrimitives.WriteUInt16LittleEndian(wire.AsSpan(DigestSize), (ushort)raw.Length);
            Digest(wire, raw).CopyTo(wire, 0);
            packed = wire;
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Compression is optional. The sender still has the original report.
            return false;
        }
    }

    internal static bool TryUnpack(byte[] wire, out byte[] raw)
    {
        raw = null;
        if (wire == null || wire.Length <= HeaderSize || wire.Length >= Maximum) return false;
        var size = BinaryPrimitives.ReadUInt16LittleEndian(wire.AsSpan(DigestSize));
        if (size < Minimum || size > Maximum || wire.Length >= size) return false;
        try
        {
            using var stream = new MemoryStream(wire, HeaderSize, wire.Length - HeaderSize, false);
            using var deflate = new DeflateStream(stream, CompressionMode.Decompress);
            var bytes = new byte[size];
            for (var offset = 0; offset < size;)
            {
                var count = deflate.Read(bytes, offset, size - offset);
                if (count == 0) return false;
                offset += count;
            }
            if (deflate.ReadByte() != -1 || !wire.AsSpan(0, DigestSize).SequenceEqual(Digest(wire, bytes))) return false;
            raw = bytes;
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }
}
