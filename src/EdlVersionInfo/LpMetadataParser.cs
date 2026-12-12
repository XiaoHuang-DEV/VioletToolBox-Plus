using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Yu.Modular.Qualcomm.Firehose.Parsers;

/// <summary>
/// Android Dynamic Partitions (super partition) LP metadata parser
/// Parses LpMetadataGeometry + LpMetadataHeader + partition table/extent table
/// </summary>
public static class LpMetadataParser
{
    private const uint GEOMETRY_MAGIC = 0x616c4467; // "gDla"
    private const uint HEADER_MAGIC = 0x414c5030;   // "0PLA"
    private const int GEOMETRY_OFFSET = 4096;        // primary geometry at 4096
    private const int METADATA_OFFSET = 4096 * 3;   // primary metadata at 12288

    /// <summary>
    /// Read and parse the LP metadata from the super partition; return the logical partition list
    /// </summary>
    public static List<LpPartitionInfo>? Parse(IByteReader superReader)
    {
        // 1. Read the Geometry
        var geomData = superReader.ReadBytes(GEOMETRY_OFFSET, 4096);
        if (geomData == null) return null;

        var geomMagic = BitConverter.ToUInt32(geomData, 0);
        if (geomMagic != GEOMETRY_MAGIC)
            return null;

        var metadataMaxSize = BitConverter.ToUInt32(geomData, 40);
        var logicalBlockSize = BitConverter.ToUInt32(geomData, 48);
        if (metadataMaxSize == 0 || metadataMaxSize > 16U * 1024 * 1024 ||
            logicalBlockSize < 512 || logicalBlockSize > 65536 ||
            (logicalBlockSize & (logicalBlockSize - 1)) != 0)
        {
            return null;
        }

        ValidateGeometryChecksum(geomData);
        // 2. Read the Metadata Header
        var metaData = superReader.ReadBytes(METADATA_OFFSET, checked((int)metadataMaxSize));
        if (metaData == null) return null;
        if (metaData.Length < 128) return null;

        var headerMagic = BitConverter.ToUInt32(metaData, 0);
        if (headerMagic != HEADER_MAGIC)
            return null;

        var majorVersion = BitConverter.ToUInt16(metaData, 4);
        var minorVersion = BitConverter.ToUInt16(metaData, 6);
        var headerSize = BitConverter.ToUInt32(metaData, 8);
        // checksum at 12..43 (32 bytes)
        var tablesSize = BitConverter.ToUInt32(metaData, 44);
        // tables_checksum at 48..79 (32 bytes)

        // The header size is a fixed layout constant; reject anything else before
        // deriving buffer offsets from it, and bound the declared tables region.
        if (headerSize != 128 && headerSize != 256)
            return null;
        if (tablesSize == 0 || (long)headerSize + tablesSize > metaData.Length)
            return null;

        ValidateHeaderAndTablesChecksum(metaData, headerSize, tablesSize);

        // Table descriptors (offset, num_entries, entry_size) - each 12 bytes
        const int descBase = 80;
        if (descBase + 48 > metaData.Length)
            return null;
        var (partOff, partNum, partEntrySize) = ReadTableDesc(metaData, descBase);
        var (extOff, extNum, extEntrySize) = ReadTableDesc(metaData, descBase + 12);
        var (grpOff, grpNum, grpEntrySize) = ReadTableDesc(metaData, descBase + 24);
        var (blkOff, blkNum, blkEntrySize) = ReadTableDesc(metaData, descBase + 36);

        if (!TryValidateTable(extOff, extNum, extEntrySize, headerSize, metaData.Length,
                out var extTableStart, out var extStride) ||
            !TryValidateTable(partOff, partNum, partEntrySize, headerSize, metaData.Length,
                out var partTableStart, out var partStride) ||
            !TryValidateTable(grpOff, grpNum, grpEntrySize, headerSize, metaData.Length, out _, out _) ||
            !TryValidateTable(blkOff, blkNum, blkEntrySize, headerSize, metaData.Length, out _, out _))
        {
            return null;
        }

        // 3. Parse the Extent table
        var extents = new List<LpExtentEntry>();
        for (var i = 0; i < extNum; i++)
        {
            var off = extTableStart + (long)i * extStride;
            if (off < 0 || off + 28 > metaData.Length) break;

            var numSectors = BitConverter.ToUInt64(metaData, (int)off);
            var targetType = BitConverter.ToUInt32(metaData, (int)off + 8);
            var targetData = BitConverter.ToUInt64(metaData, (int)off + 12);
            var targetSource = BitConverter.ToUInt32(metaData, (int)off + 20);

            extents.Add(new LpExtentEntry
            {
                NumSectors = (long)numSectors,
                TargetType = targetType,
                TargetData = (long)targetData,
                TargetSource = (int)targetSource
            });
        }

        // 4. Parse the partition table
        var partitions = new List<LpPartitionInfo>();
        for (var i = 0; i < partNum; i++)
        {
            var off = partTableStart + (long)i * partStride;
            if (off < 0 || off + 52 > metaData.Length) break;

            // name: 36 bytes null-terminated
            var nameBytes = new byte[36];
            Buffer.BlockCopy(metaData, (int)off, nameBytes, 0, 36);
            var nameEnd = Array.IndexOf(nameBytes, (byte)0);
            var name = Encoding.ASCII.GetString(nameBytes, 0, nameEnd >= 0 ? nameEnd : 36).Trim();

            var attributes = BitConverter.ToUInt32(metaData, (int)off + 36);
            var firstExtentIndex = BitConverter.ToUInt32(metaData, (int)off + 40);
            var numExtents = BitConverter.ToUInt32(metaData, (int)off + 44);
            var groupIndex = BitConverter.ToUInt32(metaData, (int)off + 48);

            // Collect all linear extents of this partition
            var partExtents = new List<LpExtentMapping>();
            long totalSectors = 0;
            var extentCount = (long)firstExtentIndex + numExtents;
            // Truncating here used to hide a corrupt extents table and report a partition with
            // fewer extents (and a smaller size) than the metadata declares.
            if (extentCount > extents.Count)
            {
                throw new InvalidDataException(
                    $"分区 {name} 的 extent 索引越界: first={firstExtentIndex} count={numExtents} total={extents.Count}");
            }
            for (var e = (long)firstExtentIndex; e < extentCount; e++)
            {
                var ext = extents[(int)e];
                if (ext.TargetType == 0) // LINEAR
                    partExtents.Add(new LpExtentMapping(ext.TargetData, ext.NumSectors));
                else if (ext.TargetType == 1) // ZERO
                    partExtents.Add(new LpExtentMapping(0, ext.NumSectors, true));
                totalSectors += ext.NumSectors;
            }

            if (totalSectors > 0)
            {
                partitions.Add(new LpPartitionInfo
                {
                    Name = name,
                    Attributes = attributes,
                    GroupIndex = (int)groupIndex,
                    TotalSectors = totalSectors,
                    Extents = partExtents
                });
            }
        }

        return partitions;
    }

    private static void ValidateGeometryChecksum(byte[] geomData)
    {
        uint structSize = BitConverter.ToUInt32(geomData, 4);
        if (structSize < 52 || structSize > geomData.Length)
            throw new InvalidDataException("LP geometry struct_size is invalid.");

        var raw = geomData.AsSpan(0, (int)structSize).ToArray();
        var expected = raw.AsSpan(8, 32).ToArray();
        raw.AsSpan(8, 32).Clear();
        var actual = SHA256.HashData(raw);
        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
            throw new InvalidDataException("LP geometry SHA-256 checksum mismatch.");
    }

    private static void ValidateHeaderAndTablesChecksum(byte[] metaData, uint headerSize, uint tablesSize)
    {
        var header = metaData.AsSpan(0, (int)headerSize).ToArray();
        var expectedHeader = header.AsSpan(12, 32).ToArray();
        header.AsSpan(12, 32).Clear();
        var actualHeader = SHA256.HashData(header);
        if (!CryptographicOperations.FixedTimeEquals(expectedHeader, actualHeader))
            throw new InvalidDataException("LP metadata header SHA-256 checksum mismatch.");

        var tables = metaData.AsSpan((int)headerSize, (int)tablesSize);
        var expectedTables = metaData.AsSpan(48, 32).ToArray();
        var actualTables = SHA256.HashData(tables);
        if (!CryptographicOperations.FixedTimeEquals(expectedTables, actualTables))
            throw new InvalidDataException("LP metadata tables SHA-256 checksum mismatch.");
    }

    private static (uint offset, uint numEntries, uint entrySize) ReadTableDesc(byte[] data, int pos)
    {
        return (
            BitConverter.ToUInt32(data, pos),
            BitConverter.ToUInt32(data, pos + 4),
            BitConverter.ToUInt32(data, pos + 8)
        );
    }

    /// <summary>
    /// Bounds a declared descriptor table against the metadata buffer. The
    /// descriptor offset is relative to the header end; all arithmetic uses
    /// <see langword="long"/> before any conversion to <see langword="int"/>.
    /// </summary>
    private static bool TryValidateTable(
        uint offset, uint numEntries, uint entrySize, uint headerSize, int bufferLength,
        out long tableStart, out long entryStride)
    {
        tableStart = 0;
        entryStride = 0;
        if (numEntries == 0 || entrySize == 0)
            return false;

        var start = (long)headerSize + offset;
        if (start < headerSize)
            return false;

        long entryBytes;
        try
        {
            entryBytes = checked((long)numEntries * entrySize);
        }
        catch (OverflowException)
        {
            return false;
        }

        if (entryBytes > bufferLength || start + entryBytes > bufferLength)
            return false;

        tableStart = start;
        entryStride = entrySize;
        return true;
    }
}

/// <summary>
/// Raw LP extent entry
/// </summary>
internal class LpExtentEntry
{
    public long NumSectors { get; set; }
    public uint TargetType { get; set; }  // 0=LINEAR, 1=ZERO
    public long TargetData { get; set; }  // physical sector offset when LINEAR
    public int TargetSource { get; set; } // block device index
}

/// <summary>
/// Parsed LP logical partition info
/// </summary>
public class LpPartitionInfo
{
    public string Name { get; set; } = "";
    public uint Attributes { get; set; }
    public int GroupIndex { get; set; }
    public long TotalSectors { get; set; }
    public List<LpExtentMapping> Extents { get; set; } = new();
}
