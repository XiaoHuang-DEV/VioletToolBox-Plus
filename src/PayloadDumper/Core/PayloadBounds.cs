using System.Collections.Generic;
using System.IO;

namespace Payload_Dumper_C_.Core;

/// <summary>
/// Shared bounds checks for manifest extent arithmetic. Every block-number
/// conversion and multiplication is checked; out-of-range references surface
/// as <see cref="InvalidDataException"/> instead of silently wrapping.
/// </summary>
public static class PayloadBounds
{
    /// <summary>Converts a protobuf ulong block number to a checked long index.</summary>
    public static long ToCheckedBlockIndex(ulong value, string field)
    {
        if (value > (ulong)long.MaxValue)
        {
            throw new InvalidDataException($"{field} block number exceeds the signed 64-bit range: {value}");
        }

        return checked((long)value);
    }

    /// <summary>
    /// Validates an extent's start block, block count and derived byte ranges.
    /// Returns the checked start block, block count and byte length.
    /// </summary>
    public static (long StartBlock, long NumBlocks, long Bytes) ValidateExtent(
        ulong startBlock,
        ulong numBlocks,
        long blockSize,
        string context)
    {
        try
        {
            long start = ToCheckedBlockIndex(startBlock, $"{context}.start_block");
            long num = ToCheckedBlockIndex(numBlocks, $"{context}.num_blocks");
            long bytes = checked(num * blockSize);
            long endBlock = checked(start + num);
            _ = checked(endBlock * blockSize);
            return (start, num, bytes);
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException($"{context} extent range overflowed during validation", ex);
        }
    }

    /// <summary>
    /// Validates the manifest block size: it must be positive and a power of two.
    /// A zero or non-power-of-two block size would collapse every extent to offset zero.
    /// </summary>
    public static void ValidateBlockSize(long blockSize, string context)
    {
        if (blockSize <= 0 || (blockSize & (blockSize - 1)) != 0)
        {
            throw new InvalidDataException($"{context} block size must be a positive power of two: {blockSize}");
        }
    }

    /// <summary>Sums non-negative long values with checked overflow detection.</summary>
    public static long CheckedSum(IEnumerable<long> values)
    {
        try
        {
            long sum = 0;
            foreach (long value in values)
            {
                sum = checked(sum + value);
            }

            return sum;
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("partition size sum overflowed", ex);
        }
    }
}
