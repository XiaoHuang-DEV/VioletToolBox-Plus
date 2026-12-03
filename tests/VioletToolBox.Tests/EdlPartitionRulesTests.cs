using System;
using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class EdlPartitionRulesTests
{
    [Theory]
    [InlineData(0, 12, 0)]
    [InlineData(5, 12, 5)]
    [InlineData(12, 12, 12)]
    [InlineData(0, 0, 0)]
    public void ValidateLunAcceptsLunInsideStorageRange(int lun, int maxLun, int expected)
    {
        Assert.Equal(expected, EdlPartitionRules.ValidateLun(lun, maxLun, "boot"));
    }

    [Theory]
    [InlineData(-1, 12)]
    [InlineData(13, 12)]
    [InlineData(1, 0)]
    public void ValidateLunRejectsOutOfRangeLun(int lun, int maxLun)
    {
        Assert.Throws<InvalidOperationException>(() => EdlPartitionRules.ValidateLun(lun, maxLun, "boot"));
    }

    [Theory]
    [InlineData(0UL, 0UL, 4096, 4096UL)]
    [InlineData(0UL, 2UL, 4096, 12288UL)]
    [InlineData(10UL, 11UL, 512, 1024UL)]
    public void MaxSizeBytesUsesInclusiveLbaRange(ulong firstLba, ulong lastLba, int sectorSize, ulong expected)
    {
        Assert.Equal(expected, EdlPartitionRules.MaxSizeBytes(firstLba, lastLba, sectorSize, "boot"));
    }

    [Theory]
    [InlineData(2UL, 1UL, 4096)]
    [InlineData(0UL, ulong.MaxValue, 4096)]
    public void MaxSizeBytesRejectsInvalidRange(ulong firstLba, ulong lastLba, int sectorSize)
    {
        Assert.Throws<InvalidOperationException>(
            () => EdlPartitionRules.MaxSizeBytes(firstLba, lastLba, sectorSize, "boot"));
    }

    [Theory]
    [InlineData(0UL, 4096, 0UL)]
    [InlineData(4096UL, 4096, 1UL)]
    [InlineData(5000UL, 4096, 2UL)]
    public void SectorCountRoundsUpWithoutOverflow(ulong sizeBytes, int sectorSize, ulong expected)
    {
        Assert.Equal(expected, EdlPartitionRules.SectorCount(sizeBytes, sectorSize));
    }
}
