namespace VioletToolBox.Edl;

/// <summary>
/// Pure checked arithmetic and range predicates shared by the EDL partition
/// table parsers, filesystem readers and LP metadata serializer. Kept free of
/// device/process dependencies so the rules can be exercised by unit tests.
/// </summary>
public static class EdlBounds
{
    /// <summary>
    /// Computes the inclusive sector count for an LBA range without ulong
    /// wrap-around. Returns null when the range is inverted, empty or reaches
    /// the reserved <see cref="ulong.MaxValue"/> boundary.
    /// </summary>
    public static ulong? TrySectorCount(ulong firstLba, ulong lastLba)
    {
        if (lastLba < firstLba) return null;
        if (lastLba == ulong.MaxValue) return null;

        ulong span = checked(lastLba - firstLba);
        ulong count = checked(span + 1);
        return count == 0 ? null : count;
    }

    /// <summary>
    /// Computes the inclusive last LBA for a start sector and sector count without
    /// wrap-around. Returns null for a zero count, an overflowing span, or a result
    /// that reaches the reserved <see cref="ulong.MaxValue"/> boundary.
    /// </summary>
    public static ulong? TryLastLba(ulong firstLba, ulong sectorCount)
    {
        if (sectorCount == 0) return null;
        if (firstLba > ulong.MaxValue - (sectorCount - 1)) return null;

        ulong lastLba = firstLba + sectorCount - 1;
        return lastLba == ulong.MaxValue ? null : lastLba;
    }

    /// <summary>
    /// Converts a sector count to bytes with an overflow guard against the
    /// sector size. Returns false when the product cannot be represented.
    /// </summary>
    public static bool TrySectorBytes(ulong sectorCount, int sectorSize, out ulong sizeBytes)
    {
        sizeBytes = 0;
        if (sectorSize <= 0) return false;
        if (sectorCount > ulong.MaxValue / (ulong)sectorSize) return false;
        sizeBytes = sectorCount * (ulong)sectorSize;
        return true;
    }

    /// <summary>
    /// Checks whether an absolute sector interval [firstSector, lastSector]
    /// stays inside the partition LBA range [partitionFirst, partitionLast].
    /// </summary>
    public static bool IsWithinPartition(long firstSector, long lastSector, ulong partitionFirst, ulong partitionLast)
    {
        if (firstSector < 0 || lastSector < firstSector) return false;
        return (ulong)firstSector >= partitionFirst && (ulong)lastSector <= partitionLast;
    }

    /// <summary>
    /// Computes the inode-table byte offset for an EROFS node id using checked
    /// multiplication. Returns null for a negative node id, an id that cannot be
    /// represented against the 32-byte inode entry, or any overflow.
    /// </summary>
    public static long? CheckedInodeOffset(long nid, uint metaBlockAddress, int blockSize)
    {
        if (nid < 0 || blockSize <= 0) return null;
        if (nid > int.MaxValue / 32) return null;

        try
        {
            long metaOffset = checked((long)metaBlockAddress * blockSize);
            long offset = checked(metaOffset + nid * 32);
            return offset < 0 ? null : offset;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// Computes the byte size of a serialized metadata table with checked
    /// multiplication and a budget ceiling. Returns null on overflow, invalid
    /// inputs or when the table exceeds the remaining metadata budget.
    /// </summary>
    public static long? TryTableBytes(int entryCount, int entrySize, long budget)
    {
        if (entryCount < 0 || entrySize <= 0 || budget < 0) return null;

        long bytes;
        try
        {
            bytes = checked((long)entryCount * entrySize);
        }
        catch (OverflowException)
        {
            return null;
        }

        return bytes > budget ? null : bytes;
    }
}
