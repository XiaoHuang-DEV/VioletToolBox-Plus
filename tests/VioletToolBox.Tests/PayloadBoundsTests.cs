using Payload_Dumper_C_.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class PayloadBoundsTests
{
    private const long BlockSize = 4096;

    [Fact]
    public void ValidateExtentAcceptsNormalRange()
    {
        var extent = PayloadBounds.ValidateExtent(0, 10, BlockSize, "partition");

        Assert.Equal(0L, extent.StartBlock);
        Assert.Equal(10L, extent.NumBlocks);
        Assert.Equal(10L * BlockSize, extent.Bytes);
    }

    [Fact]
    public void ValidateExtentRejectsStartBlockAboveLongMax()
    {
        var exception = Assert.Throws<InvalidDataException>(() =>
            PayloadBounds.ValidateExtent(ulong.MaxValue, 1, BlockSize, "partition"));

        Assert.Contains("start_block", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateExtentRejectsBlockCountAboveLongMax()
    {
        var exception = Assert.Throws<InvalidDataException>(() =>
            PayloadBounds.ValidateExtent(0, ulong.MaxValue, BlockSize, "partition"));

        Assert.Contains("num_blocks", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateExtentRejectsMultiplicationOverflow()
    {
        Assert.Throws<InvalidDataException>(() =>
            PayloadBounds.ValidateExtent(0, (ulong)long.MaxValue, BlockSize, "partition"));
    }

    [Fact]
    public void ValidateExtentRejectsEndBlockOverflow()
    {
        long half = long.MaxValue / 2;

        Assert.Throws<InvalidDataException>(() =>
            PayloadBounds.ValidateExtent((ulong)half, (ulong)(half + 1), BlockSize, "partition"));
    }

    [Fact]
    public void CheckedSumAddsNormalValues()
    {
        Assert.Equal(6L, PayloadBounds.CheckedSum(new[] { 1L, 2L, 3L }));
    }

    [Fact]
    public void CheckedSumRejectsOverflow()
    {
        Assert.Throws<InvalidDataException>(() =>
            PayloadBounds.CheckedSum(new[] { long.MaxValue, 1L }));
    }
}
