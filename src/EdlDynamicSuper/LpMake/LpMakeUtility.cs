using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace AFlashTool.Modular.Super.LpMake;

/// <summary>
/// General LpMake utility methods
/// </summary>
public static class LpMakeUtility
{
    /// <summary>Round up to a multiple of alignment (alignment_offset is for stacked devices)</summary>
    public static ulong AlignTo(ulong value, ulong alignment, ulong alignmentOffset = 0)
    {
        if (alignment == 0)
            return value;
        if (value <= alignmentOffset)
            return alignmentOffset;
        ulong rem = (value - alignmentOffset) % alignment;
        if (rem == 0)
            return value;
        return checked(value + (alignment - rem));
    }

    public static uint AlignTo(uint value, uint alignment) =>
        alignment == 0 ? value : (uint)AlignTo((ulong)value, alignment);

    /// <summary>Compute the reserved space for metadata on super (including reserved + two geometry copies + two per-slot metadata copies)</summary>
    public static ulong GetTotalMetadataSize(uint metadataMaxSize, uint maxSlots) =>
        (ulong)LpMakeConstants.LP_PARTITION_RESERVED_BYTES +
        ((ulong)LpMakeConstants.LP_METADATA_GEOMETRY_SIZE + (ulong)metadataMaxSize * maxSlots) * 2UL;

    public static long GetPrimaryGeometryOffset() => LpMakeConstants.LP_PARTITION_RESERVED_BYTES;

    public static byte[] Sha256(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(data, hash);
        return hash.ToArray();
    }

    /// <summary>Write a string into a fixed-length ASCII field, zero-pad when short</summary>
    public static void WriteFixedAsciiName(Span<byte> dest, string name)
    {
        dest.Clear();
        if (string.IsNullOrEmpty(name))
            return;
        int len = Math.Min(name.Length, dest.Length);
        Encoding.ASCII.GetBytes(name.AsSpan(0, len), dest);
    }

    /// <summary>Read a string from a fixed-length ASCII field (truncate at the first 0)</summary>

    // === serialization helpers (little-endian) ===

    public static void WriteU16(Span<byte> dest, ref int offset, ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(dest[offset..], value);
        offset += 2;
    }

    public static void WriteU32(Span<byte> dest, ref int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(dest[offset..], value);
        offset += 4;
    }

    public static void WriteU64(Span<byte> dest, ref int offset, ulong value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(dest[offset..], value);
        offset += 8;
    }

    public static void WriteBytes(Span<byte> dest, ref int offset, ReadOnlySpan<byte> data)
    {
        data.CopyTo(dest[offset..]);
        offset += data.Length;
    }
}
