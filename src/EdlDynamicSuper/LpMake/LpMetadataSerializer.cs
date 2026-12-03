namespace AFlashTool.Modular.Super.LpMake;

using VioletToolBox.Edl;
using static LpMakeConstants;
using static LpMakeUtility;

/// <summary>
/// LP metadata binary serializer - ported from AOSP liblp writer.cpp
/// </summary>
public static class LpMetadataSerializer
{
    /// <summary>Serialize the geometry into a 4096-byte block (with SHA256 checksum)</summary>
    public static byte[] SerializeGeometry(LpMetadataGeometry geometry)
    {
        var buf = new byte[LP_METADATA_GEOMETRY_SIZE];
        int off = 0;

        WriteU32(buf, ref off, geometry.Magic);
        WriteU32(buf, ref off, geometry.StructSize);

        // Write 0 for the checksum placeholder first
        int checksumOffset = off;
        off += 32;

        WriteU32(buf, ref off, geometry.MetadataMaxSize);
        WriteU32(buf, ref off, geometry.MetadataSlotCount);
        WriteU32(buf, ref off, geometry.LogicalBlockSize);

        // Compute SHA256 over the first SizeOfGeometry bytes (checksum region is 0)
        byte[] hash = Sha256(buf.AsSpan(0, SizeOfGeometry));
        hash.CopyTo(buf.AsSpan(checksumOffset));

        return buf;
    }

    /// <summary>Serialize the metadata header + tables (geometry excluded)</summary>
    public static byte[] SerializeMetadata(LpMetadata metadata)
    {
        var header = metadata.Header;

        long metadataMaxSize = metadata.Geometry.MetadataMaxSize;
        if (metadataMaxSize < header.HeaderSize)
            throw new InvalidOperationException("LP metadata header exceeds the geometry metadata budget.");
        long tablesBudget = metadataMaxSize - header.HeaderSize;

        // Serialize the tables
        byte[] partitionsBlob = SerializePartitions(metadata.Partitions, tablesBudget);
        byte[] extentsBlob = SerializeExtents(metadata.Extents, tablesBudget);
        byte[] groupsBlob = SerializeGroups(metadata.Groups, tablesBudget);
        byte[] blockDevicesBlob = SerializeBlockDevices(metadata.BlockDevices, tablesBudget);

        // Compute offsets
        header.Partitions.Offset = 0;
        header.Extents.Offset = (uint)(header.Partitions.Offset + partitionsBlob.Length);
        header.Groups.Offset = (uint)(header.Extents.Offset + extentsBlob.Length);
        header.BlockDevices.Offset = (uint)(header.Groups.Offset + groupsBlob.Length);
        header.TablesSize = (uint)(header.BlockDevices.Offset + blockDevicesBlob.Length);
        if (header.TablesSize > tablesBudget)
            throw new InvalidOperationException("LP metadata tables exceed the geometry metadata budget.");

        // Table payload
        byte[] tables = new byte[header.TablesSize];
        partitionsBlob.CopyTo(tables, header.Partitions.Offset);
        extentsBlob.CopyTo(tables, header.Extents.Offset);
        groupsBlob.CopyTo(tables, header.Groups.Offset);
        blockDevicesBlob.CopyTo(tables, header.BlockDevices.Offset);

        // tables checksum
        header.TablesChecksum = Sha256(tables);

        // The checksum field itself must be zero while calculating the header hash.
        // SerializeMetadata can be called more than once for the same metadata object.
        header.HeaderChecksum = new byte[32];
        byte[] headerBlob = SerializeHeader(header);

        // header checksum (checksum region is 0)
        header.HeaderChecksum = Sha256(headerBlob.AsSpan(0, (int)header.HeaderSize));
        headerBlob = SerializeHeader(header);

        // Concatenate
        byte[] result = new byte[headerBlob.Length + tables.Length];
        headerBlob.CopyTo(result, 0);
        tables.CopyTo(result, headerBlob.Length);
        return result;
    }

    // ────── Header ──────

    private static byte[] SerializeHeader(LpMetadataHeader h)
    {
        var buf = new byte[h.HeaderSize];
        int off = 0;

        WriteU32(buf, ref off, h.Magic);
        WriteU16(buf, ref off, h.MajorVersion);
        WriteU16(buf, ref off, h.MinorVersion);
        WriteU32(buf, ref off, h.HeaderSize);
        WriteBytes(buf, ref off, h.HeaderChecksum);
        WriteU32(buf, ref off, h.TablesSize);
        WriteBytes(buf, ref off, h.TablesChecksum);
        WriteTableDescriptor(buf, ref off, h.Partitions);
        WriteTableDescriptor(buf, ref off, h.Extents);
        WriteTableDescriptor(buf, ref off, h.Groups);
        WriteTableDescriptor(buf, ref off, h.BlockDevices);

        // V1.2 extended fields
        if (h.HeaderSize >= SizeOfHeaderV12)
        {
            WriteU32(buf, ref off, h.Flags);
            // reserved is already 0
        }

        return buf;
    }

    private static void WriteTableDescriptor(Span<byte> buf, ref int off, LpMetadataTableDescriptor td)
    {
        WriteU32(buf, ref off, td.Offset);
        WriteU32(buf, ref off, td.NumEntries);
        WriteU32(buf, ref off, td.EntrySize);
    }

    // ────── Partitions ──────

    private static byte[] SerializePartitions(IReadOnlyList<LpMetadataPartition> partitions, long budget)
    {
        var bytes = EdlBounds.TryTableBytes(partitions.Count, SizeOfPartition, budget)
            ?? throw new InvalidOperationException("Partition metadata table exceeds the LP metadata budget.");
        var buf = new byte[bytes];
        for (int i = 0; i < partitions.Count; i++)
        {
            int off = i * SizeOfPartition;
            var p = partitions[i];
            WriteFixedAsciiName(buf.AsSpan(off, PartitionNameLen), p.Name);
            off += PartitionNameLen;
            WriteU32(buf, ref off, p.Attributes);
            WriteU32(buf, ref off, p.FirstExtentIndex);
            WriteU32(buf, ref off, p.NumExtents);
            WriteU32(buf, ref off, p.GroupIndex);
        }
        return buf;
    }

    // ────── Extents ──────

    private static byte[] SerializeExtents(IReadOnlyList<LpMetadataExtent> extents, long budget)
    {
        var bytes = EdlBounds.TryTableBytes(extents.Count, SizeOfExtent, budget)
            ?? throw new InvalidOperationException("Extent metadata table exceeds the LP metadata budget.");
        var buf = new byte[bytes];
        for (int i = 0; i < extents.Count; i++)
        {
            int off = i * SizeOfExtent;
            var e = extents[i];
            WriteU64(buf, ref off, e.NumSectors);
            WriteU32(buf, ref off, e.TargetType);
            WriteU64(buf, ref off, e.TargetData);
            WriteU32(buf, ref off, e.TargetSource);
        }
        return buf;
    }

    // ────── Groups ──────

    private static byte[] SerializeGroups(IReadOnlyList<LpMetadataPartitionGroup> groups, long budget)
    {
        var bytes = EdlBounds.TryTableBytes(groups.Count, SizeOfPartitionGroup, budget)
            ?? throw new InvalidOperationException("Group metadata table exceeds the LP metadata budget.");
        var buf = new byte[bytes];
        for (int i = 0; i < groups.Count; i++)
        {
            int off = i * SizeOfPartitionGroup;
            var g = groups[i];
            WriteFixedAsciiName(buf.AsSpan(off, PartitionNameLen), g.Name);
            off += PartitionNameLen;
            WriteU32(buf, ref off, g.Flags);
            WriteU64(buf, ref off, g.MaximumSize);
        }
        return buf;
    }

    // ────── Block Devices ──────

    private static byte[] SerializeBlockDevices(IReadOnlyList<LpMetadataBlockDevice> devices, long budget)
    {
        var bytes = EdlBounds.TryTableBytes(devices.Count, SizeOfBlockDevice, budget)
            ?? throw new InvalidOperationException("Block device metadata table exceeds the LP metadata budget.");
        var buf = new byte[bytes];
        for (int i = 0; i < devices.Count; i++)
        {
            int off = i * SizeOfBlockDevice;
            var d = devices[i];
            WriteU64(buf, ref off, d.FirstLogicalSector);
            WriteU32(buf, ref off, d.Alignment);
            WriteU32(buf, ref off, d.AlignmentOffset);
            WriteU64(buf, ref off, d.Size);
            WriteFixedAsciiName(buf.AsSpan(off, PartitionNameLen), d.PartitionName);
            off += PartitionNameLen;
            WriteU32(buf, ref off, d.Flags);
        }
        return buf;
    }
}
