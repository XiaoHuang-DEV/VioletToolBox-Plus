namespace AFlashTool.Modular.Super.LpMake;

using static LpMakeConstants;
using static LpMakeUtility;

/// <summary>
/// LP image writer - writes metadata into super_meta / super_empty image files
/// </summary>
public static class LpImageWriter
{
    /// <summary>
    /// Write a metadata-only image (super_empty.img format)
    /// Layout: geometry + metadata (no reserved prefix; only geometry + serialized metadata)
    /// </summary>
    public static void WriteEmptyImage(Stream output, LpMetadata metadata)
    {
        byte[] geometry = LpMetadataSerializer.SerializeGeometry(metadata.Geometry);
        byte[] metaBlob = LpMetadataSerializer.SerializeMetadata(metadata);
        output.Write(geometry);
        output.Write(metaBlob);
    }

    /// <summary>
    /// Write the full metadata region (OPLUS super_meta format)
    /// Layout:
    ///   [4096 reserved zeros]
    ///   [4096 geometry primary]
    ///   [4096 geometry backup]
    ///   [metadata_max_size × slot_count]  (primary copies, valid data + zero padding)
    ///   [metadata_max_size × slot_count]  (backup copies)
    /// Total size = GetTotalMetadataSize(metadata_max_size, slot_count)
    /// </summary>
    public static void WriteMetaImage(Stream output, LpMetadata metadata)
    {
        var geo = metadata.Geometry;
        byte[] geometryBlob = LpMetadataSerializer.SerializeGeometry(geo);
        byte[] metaBlob = LpMetadataSerializer.SerializeMetadata(metadata);

        // Pad the metadata to metadata_max_size
        byte[] paddedMeta = new byte[geo.MetadataMaxSize];
        metaBlob.AsSpan(0, Math.Min(metaBlob.Length, paddedMeta.Length)).CopyTo(paddedMeta);

        // 1. Reserved zeros
        output.Write(new byte[LP_PARTITION_RESERVED_BYTES]);

        // 2. Geometry primary + backup
        output.Write(geometryBlob);
        output.Write(geometryBlob);

        // 3. Primary metadata slots
        for (uint i = 0; i < geo.MetadataSlotCount; i++)
            output.Write(paddedMeta);

        // 4. Backup metadata slots
        for (uint i = 0; i < geo.MetadataSlotCount; i++)
            output.Write(paddedMeta);
    }

    /// <summary>
    /// Write the full metadata region and zero-pad it to the given byte size; throw directly if it exceeds the target size
    /// (for the fixed-size OPLUS super_meta, e.g. 65536 bytes)
    /// </summary>
    public static void WriteMetaImage(Stream output, LpMetadata metadata, long targetSize)
    {
        using var ms = new MemoryStream();
        WriteMetaImage(ms, metadata);
        byte[] raw = ms.ToArray();

        if (targetSize < 0)
            throw new InvalidOperationException("LP metadata target size must not be negative.");
        if (raw.Length > targetSize)
            throw new InvalidOperationException(
                $"LP metadata image ({raw.Length} bytes) exceeds the fixed target size ({targetSize} bytes); " +
                "refusing to silently truncate.");

        output.Write(raw);
        long pad = targetSize - raw.Length;
        if (pad > 0)
            output.Write(new byte[pad]);
    }
}
