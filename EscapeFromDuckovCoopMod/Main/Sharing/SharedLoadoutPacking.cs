using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace EscapeFromDuckovCoopMod;

// Optional Steam Kind 6 encoding. Raw profiles keep Revision == 0.
internal static class SharedLoadoutPacking
{
    internal const long Revision = -0x4C4401L; // "LD" v1
    internal const long LargeRevision = -0x4C4402L; // "LD" v2
    private const int Minimum = 1024;
    private const int SmallLimit = 32 * 1024;
    // Bound each decode independently of the raw transfer's 4 MiB limit.
    private const int LargeLimit = 1024 * 1024;
    private const int DigestSize = 32;

    // Cover the entire encoded stream as well as its decoded bytes. Some
    // DeflateStream implementations tolerate a truncated end or trailing bytes.
    private static byte[] Digest(byte[] wire, byte[] raw)
    {
        using var hash = SHA256.Create();
        // The encoder may share its read-only input with a forced raw send.
        hash.TransformBlock(wire, DigestSize, wire.Length - DigestSize, null, 0);
        hash.TransformBlock(raw, 0, raw.Length, null, 0);
        hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return hash.Hash;
    }

    internal static bool CanPack(int length, bool allowLarge) =>
        length >= Minimum && length <= (allowLarge ? LargeLimit : SmallLimit);

    internal static bool TryPack(byte[] raw, bool allowLarge, out byte[] packed, out long revision)
    {
        packed = null;
        revision = 0;
        if (raw == null || !CanPack(raw.Length, allowLarge)) return false;
        var large = raw.Length > SmallLimit;
        var headerSize = DigestSize + (large ? sizeof(int) : sizeof(ushort));
        try
        {
            using var stream = new MemoryStream(Math.Min(raw.Length, SmallLimit) + headerSize + 64);
            stream.Position = headerSize;
            using (var deflate = new DeflateStream(stream, System.IO.Compression.CompressionLevel.Fastest, true))
                deflate.Write(raw, 0, raw.Length);
            if (stream.Length >= raw.Length || stream.Length <= headerSize) return false;
            var wire = stream.ToArray();
            if (large) BinaryPrimitives.WriteInt32LittleEndian(wire.AsSpan(DigestSize), raw.Length);
            else BinaryPrimitives.WriteUInt16LittleEndian(wire.AsSpan(DigestSize), (ushort)raw.Length);
            Digest(wire, raw).CopyTo(wire, 0);
            packed = wire;
            revision = large ? LargeRevision : Revision;
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Compression is optional. The sender still has the original report.
            return false;
        }
    }

    internal static bool CanUnpack(byte[] wire, long revision, out int headerSize, out int size)
    {
        size = headerSize = 0;
        if (revision != Revision && revision != LargeRevision) return false;
        var large = revision == LargeRevision;
        headerSize = DigestSize + (large ? sizeof(int) : sizeof(ushort));
        var limit = large ? LargeLimit : SmallLimit;
        if (wire == null || wire.Length <= headerSize || wire.Length >= limit) return false;
        size = large
            ? BinaryPrimitives.ReadInt32LittleEndian(wire.AsSpan(DigestSize))
            : BinaryPrimitives.ReadUInt16LittleEndian(wire.AsSpan(DigestSize));
        return size >= (large ? SmallLimit + 1 : Minimum) && size <= limit && wire.Length < size;
    }

    internal static bool TryUnpack(byte[] wire, long revision, out byte[] raw)
    {
        raw = null;
        if (!CanUnpack(wire, revision, out var headerSize, out var size)) return false;
        try
        {
            using var stream = new MemoryStream(wire, headerSize, wire.Length - headerSize, false);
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
