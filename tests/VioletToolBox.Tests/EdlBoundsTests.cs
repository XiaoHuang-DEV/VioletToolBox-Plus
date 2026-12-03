using VioletToolBox.Edl;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class EdlBoundsTests
{
    [Theory]
    [InlineData(10UL, 12UL, 3UL)]
    [InlineData(0UL, 0UL, 1UL)]
    [InlineData(5UL, 5UL, 1UL)]
    public void TrySectorCountAcceptsInclusiveRange(ulong firstLba, ulong lastLba, ulong expected)
    {
        Assert.Equal(expected, EdlBounds.TrySectorCount(firstLba, lastLba));
    }

    [Theory]
    [InlineData(2UL, 1UL)]
    [InlineData(0UL, ulong.MaxValue)]
    [InlineData(ulong.MaxValue, ulong.MaxValue)]
    public void TrySectorCountRejectsInvalidRange(ulong firstLba, ulong lastLba)
    {
        Assert.Null(EdlBounds.TrySectorCount(firstLba, lastLba));
    }

    [Theory]
    [InlineData(0UL, 1UL, 0UL)]
    [InlineData(10UL, 3UL, 12UL)]
    [InlineData(100UL, 1UL, 100UL)]
    public void TryLastLbaAcceptsInclusiveRange(ulong firstLba, ulong count, ulong expected)
    {
        Assert.Equal(expected, EdlBounds.TryLastLba(firstLba, count));
    }

    [Theory]
    [InlineData(0UL, 0UL)]
    [InlineData(ulong.MaxValue, 1UL)]
    [InlineData(ulong.MaxValue - 1, 2UL)]
    [InlineData(1UL, ulong.MaxValue)]
    public void TryLastLbaRejectsZeroOrOverflow(ulong firstLba, ulong count)
    {
        Assert.Null(EdlBounds.TryLastLba(firstLba, count));
    }

    [Fact]
    public void TrySectorBytesRejectsOverflowAgainstSectorSize()
    {
        Assert.False(EdlBounds.TrySectorBytes(ulong.MaxValue, 4096, out _));
    }

    [Theory]
    [InlineData(0L, 11L, 10UL, 12UL, false)]
    [InlineData(10L, 10L, 10UL, 12UL, true)]
    [InlineData(9L, 11L, 10UL, 12UL, false)]
    [InlineData(10L, 13L, 10UL, 12UL, false)]
    [InlineData(-1L, 5L, 10UL, 12UL, false)]
    public void IsWithinPartitionChecksInclusiveBounds(
        long firstSector, long lastSector, ulong partitionFirst, ulong partitionLast, bool expected)
    {
        Assert.Equal(expected, EdlBounds.IsWithinPartition(firstSector, lastSector, partitionFirst, partitionLast));
    }

    [Fact]
    public void CheckedInodeOffsetComputesValidOffset()
    {
        var offset = EdlBounds.CheckedInodeOffset(3, 100, 4096);
        Assert.NotNull(offset);
        Assert.Equal(100L * 4096 + 3 * 32, offset);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(int.MaxValue / 32 + 1L)]
    public void CheckedInodeOffsetRejectsInvalidNid(long nid)
    {
        Assert.Null(EdlBounds.CheckedInodeOffset(nid, 100, 4096));
    }

    [Fact]
    public void TryTableBytesAcceptsTableWithinBudget()
    {
        var bytes = EdlBounds.TryTableBytes(4, 52, 256);
        Assert.Equal(208L, bytes);
    }

    [Theory]
    [InlineData(-1, 52, 256L)]
    [InlineData(4, 0, 256L)]
    [InlineData(5, 52, 208L)]
    [InlineData(1000000, 52, 256L)]
    public void TryTableBytesRejectsInvalidOrOversized(int count, int entrySize, long budget)
    {
        Assert.Null(EdlBounds.TryTableBytes(count, entrySize, budget));
    }
}
