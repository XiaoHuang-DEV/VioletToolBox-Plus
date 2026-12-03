namespace AFlashTool.Modular.Super.LpMake;

/// <summary>
/// Flat LP metadata container - produced by Builder.Export(), directly serializable to binary
/// </summary>
public sealed class LpMetadata
{
    public LpMetadataGeometry Geometry { get; set; } = new();
    public LpMetadataHeader Header { get; set; } = new();
    public List<LpMetadataPartition> Partitions { get; } = new();
    public List<LpMetadataExtent> Extents { get; } = new();
    public List<LpMetadataPartitionGroup> Groups { get; } = new();
    public List<LpMetadataBlockDevice> BlockDevices { get; } = new();
}

/// <summary>
/// Block device input info (for Builder initialization; distinct from the serialized LpMetadataBlockDevice)
/// </summary>
public sealed class BlockDeviceInfo
{
    public string PartitionName { get; init; } = LpMakeConstants.LP_METADATA_DEFAULT_PARTITION_NAME;
    public ulong Size { get; init; }
    public uint Alignment { get; init; }
    public uint AlignmentOffset { get; init; }
    public uint LogicalBlockSize { get; init; } = LpMakeConstants.KDefaultBlockSize;
}
