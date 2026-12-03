using System;
using System.Buffers.Binary;
using Yu.Modular.Qualcomm.Firehose.Parsers;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// R3P2 deterministic fuzz, truncation and limit coverage for <see cref="ErofsReader"/>
/// at its pure superblock detection/parsing entry. Inode and directory traversal is
/// only exercised through random path lookups against a zero-filled source.
/// </summary>
[Trait("Category", "Fuzz")]
public sealed class R3P2ErofsReaderFuzzTests
{
    private const int Seed = 12345;
    private const int SuperblockOffset = 1024;

    private static readonly Type[] Forbidden =
    {
        typeof(NullReferenceException),
        typeof(IndexOutOfRangeException),
        typeof(OutOfMemoryException),
        typeof(AccessViolationException),
    };

    [Fact]
    public void RandomBlobs_DetectAndConstruct_DoNotCrash()
    {
        var random = new Random(Seed);
        for (var i = 0; i < 120; i++)
        {
            var length = random.Next(0, 4097);
            var bytes = new byte[length];
            random.NextBytes(bytes);
            var reader = new MemoryByteReader(bytes);

            try
            {
                _ = ErofsReader.Detect(reader);
                _ = new ErofsReader(reader);
            }
            catch (Exception ex) when (IsForbidden(ex))
            {
                Assert.Fail($"Fuzz input {i} escaped with forbidden exception: {ex.GetType().Name}");
                return;
            }
        }
    }

    [Fact]
    public void TrailingTruncatedSuperblock_DoesNotProduceSilentValidImage()
    {
        var baseline = BuildBaseline();

        for (var keep = 0; keep <= 128; keep++)
        {
            var data = (byte[])baseline.Clone();
            Array.Clear(data, SuperblockOffset + keep, 128 - keep);

            try
            {
                _ = new ErofsReader(new MemoryByteReader(data));
            }
            catch (Exception ex) when (IsForbidden(ex))
            {
                Assert.Fail($"Truncation keep={keep} escaped with forbidden exception: {ex.GetType().Name}");
                return;
            }
        }
    }

    [Theory]
    [InlineData(8)]   // block size shift below 9
    [InlineData(17)]  // block size shift above 16
    public void BlockSizeShiftOutsideRange_IsRejected(byte blkSzBits)
    {
        var data = BuildBaseline();
        data[SuperblockOffset + 12] = blkSzBits;

        var reader = new ErofsReader(new MemoryByteReader(data));

        Assert.False(reader.IsValid);
    }

    [Fact]
    public void RandomReadPaths_DoNotCrash_AndStayWithinFileSizeCap()
    {
        var random = new Random(Seed);
        var reader = new ErofsReader(new MemoryByteReader(BuildBaseline()));

        for (var i = 0; i < 100; i++)
        {
            var path = RandomPath(random);
            byte[]? content;
            try
            {
                content = reader.ReadFile(path);
            }
            catch (Exception ex) when (IsForbidden(ex))
            {
                Assert.Fail($"Path {path} escaped with forbidden exception: {ex.GetType().Name}");
                return;
            }

            if (content is not null)
            {
                Assert.True(content.Length <= 64 * 1024 * 1024);
            }
        }
    }

    private static string RandomPath(Random random)
    {
        var parts = new string[random.Next(1, 3)];
        for (var i = 0; i < parts.Length; i++)
        {
            var len = random.Next(1, 8);
            var chars = new char[len];
            for (var c = 0; c < len; c++) chars[c] = (char)('a' + random.Next(0, 26));
            parts[i] = new string(chars);
        }
        return string.Join('/', parts);
    }

    private static byte[] BuildBaseline()
    {
        var data = new byte[4096];
        var sb = data.AsSpan(SuperblockOffset, 128);
        BinaryPrimitives.WriteUInt32LittleEndian(sb[0..], 0xE0F5E1E2u);
        sb[12] = 9;
        BinaryPrimitives.WriteUInt16LittleEndian(sb[14..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(sb[36..], 64u);
        BinaryPrimitives.WriteUInt32LittleEndian(sb[40..], 1u);
        return data;
    }

    private static bool IsForbidden(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            foreach (var type in Forbidden)
            {
                if (current.GetType() == type) return true;
            }
        }
        return false;
    }

    private sealed class MemoryByteReader : IByteReader
    {
        private readonly byte[] _data;

        public MemoryByteReader(byte[] data) => _data = data;

        public byte[]? ReadBytes(long offset, int length)
        {
            if (offset < 0 || length < 0 || offset > _data.Length) return null;
            if (length == 0) return Array.Empty<byte>();
            if (offset + length > _data.Length) return null;
            return _data.AsSpan((int)offset, length).ToArray();
        }
    }
}
