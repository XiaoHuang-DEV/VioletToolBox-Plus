namespace AFlashTool.Modular.Super.LpMake;

/// <summary>
/// Logical partition (runtime builder view; distinct from the LpMetadataPartition binary entry)
/// </summary>
public sealed class Partition
{
    public string Name { get; }
    public string GroupName { get; internal set; }
    public uint Attributes { get; set; }
    public ulong Size { get; private set; }

    private readonly List<Extent> _extents = new();
    public IReadOnlyList<Extent> Extents => _extents;

    public Partition(string name, string groupName, uint attributes)
    {
        Name = name;
        GroupName = groupName;
        Attributes = attributes;
        Size = 0;
    }

    /// <summary>Append an extent (adjacent LinearExtents on the same device merge automatically)</summary>
    public void AddExtent(Extent extent)
    {
        Size = checked(Size + checked(extent.NumSectors * (ulong)LpMakeConstants.LP_SECTOR_SIZE));

        if (extent is LinearExtent newLinear &&
            _extents.Count > 0 &&
            _extents[^1] is LinearExtent prev &&
            prev.EndSector == newLinear.PhysicalSector &&
            prev.DeviceIndex == newLinear.DeviceIndex)
        {
            var merged = new LinearExtent(checked(prev.NumSectors + newLinear.NumSectors),
                prev.DeviceIndex, prev.PhysicalSector);
            _extents.RemoveAt(_extents.Count - 1);
            _extents.Add(merged);
            return;
        }

        _extents.Add(extent);
    }

    public void RemoveExtents()
    {
        Size = 0;
        _extents.Clear();
    }

    /// <summary>Shrink to the given size (bytes; must be sector-aligned)</summary>
    internal void ShrinkTo(ulong alignedSize)
    {
        if (alignedSize == 0)
        {
            RemoveExtents();
            return;
        }

        ulong sectorsToRemove = (Size - alignedSize) / LpMakeConstants.LP_SECTOR_SIZE;
        while (sectorsToRemove > 0)
        {
            var extent = _extents[^1];
            if (extent.NumSectors > sectorsToRemove)
            {
                Size -= sectorsToRemove * LpMakeConstants.LP_SECTOR_SIZE;
                extent.NumSectors -= sectorsToRemove;
                break;
            }
            Size -= extent.NumSectors * LpMakeConstants.LP_SECTOR_SIZE;
            sectorsToRemove -= extent.NumSectors;
            _extents.RemoveAt(_extents.Count - 1);
        }
    }

    public ulong BytesOnDisk()
    {
        ulong sectors = 0;
        foreach (var e in _extents)
            if (e is LinearExtent) sectors += e.NumSectors;
        return sectors * LpMakeConstants.LP_SECTOR_SIZE;
    }
}

/// <summary>
/// Partition group (used to cap the total size of a partition group, e.g. qti_dynamic_partitions_a)
/// </summary>
public sealed class PartitionGroup
{
    public string Name { get; }
    public ulong MaximumSize { get; internal set; }

    public PartitionGroup(string name, ulong maximumSize)
    {
        Name = name;
        MaximumSize = maximumSize;
    }
}
