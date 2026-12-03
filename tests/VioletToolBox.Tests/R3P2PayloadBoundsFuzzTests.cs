using System;
using Payload_Dumper_C_.Core;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// R3P2 deterministic fuzz and limit coverage for <see cref="PayloadBounds"/>, the
/// shared checked-arithmetic entry used by payload extent validation. Invalid ranges
/// must surface as <see cref="InvalidDataException"/>; no null reference, out-of-range
/// access or overflow may escape unchecked.
/// </summary>
[Trait("Category", "Fuzz")]
public sealed class R3P2PayloadBoundsFuzzTests
{
    private const int Seed = 12345;

    private static readonly long[] BlockSizes = { 1L, 512L, 1024L, 4096L, 8192L, 65536L };

    [Fact]
    public void ValidateExtent_RandomRanges_AcceptOrRejectDeterministically()
    {
        var random = new Random(Seed);
        for (var i = 0; i < 150; i++)
        {
            var start = NextUlong(random);
            var num = NextUlong(random);
            var blockSize = BlockSizes[random.Next(BlockSizes.Length)];

            (long StartBlock, long NumBlocks, long Bytes) extent;
            try
            {
                extent = PayloadBounds.ValidateExtent(start, num, blockSize, "fuzz");
            }
            catch (InvalidDataException)
            {
                continue;
            }

            Assert.True(extent.StartBlock >= 0);
            Assert.True(extent.NumBlocks >= 0);
            Assert.Equal(extent.NumBlocks * blockSize, extent.Bytes);
        }
    }

    [Fact]
    public void ValidateBlockSize_RandomValues_AcceptOnlyPowersOfTwo()
    {
        var random = new Random(Seed);
        for (var i = 0; i < 100; i++)
        {
            long blockSize = random.Next(-1000, 100_000);

            var accepted = true;
            try
            {
                PayloadBounds.ValidateBlockSize(blockSize, "fuzz");
            }
            catch (InvalidDataException)
            {
                accepted = false;
            }

            var isPowerOfTwo = blockSize > 0 && (blockSize & (blockSize - 1)) == 0;
            Assert.Equal(isPowerOfTwo, accepted);
        }
    }

    [Fact]
    public void CheckedSum_RandomLists_AcceptOrWrapOverflow()
    {
        var random = new Random(Seed);
        for (var i = 0; i < 100; i++)
        {
            var count = random.Next(1, 6);
            var values = new long[count];
            for (var j = 0; j < count; j++)
            {
                values[j] = random.Next(-1_000_000, 1_000_000);
            }

            long sum;
            try
            {
                sum = PayloadBounds.CheckedSum(values);
            }
            catch (InvalidDataException)
            {
                continue;
            }

            long expected = 0;
            foreach (var v in values) expected += v;
            Assert.Equal(expected, sum);
        }
    }

    [Theory]
    [InlineData(ulong.MaxValue, 10UL)]
    [InlineData(0UL, ulong.MaxValue)]
    public void ExtentAboveSigned64Range_IsRejected(ulong startBlock, ulong numBlocks)
    {
        Assert.Throws<InvalidDataException>(() =>
            PayloadBounds.ValidateExtent(startBlock, numBlocks, 4096, "limit"));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(3L)]
    [InlineData(100_003L)]
    public void InvalidBlockSize_IsRejected(long blockSize)
    {
        Assert.Throws<InvalidDataException>(() =>
            PayloadBounds.ValidateBlockSize(blockSize, "limit"));
    }

    [Fact]
    public void CheckedSumOverflow_IsRejected()
    {
        Assert.Throws<InvalidDataException>(() =>
            PayloadBounds.CheckedSum(new[] { long.MaxValue, 1L }));
    }

    private static ulong NextUlong(Random random)
    {
        Span<byte> bytes = stackalloc byte[8];
        random.NextBytes(bytes);
        return BitConverter.ToUInt64(bytes);
    }
}
