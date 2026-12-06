using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using OplusEdlTool.Services;
using Payload_Dumper_C_.Core;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// R3P2 deterministic fuzz, truncation and limit coverage for <see cref="GptParser"/>.
/// Every input is generated from a fixed seed; the parser must never crash on a
/// forbidden runtime exception, hang, or allocate beyond the declared entry budget.
/// </summary>
[Trait("Category", "Fuzz")]
public sealed class R3P2GptParserFuzzTests
{
    private const int Seed = 12345;

    private static readonly Type[] Forbidden =
    {
        typeof(NullReferenceException),
        typeof(IndexOutOfRangeException),
        typeof(OutOfMemoryException),
        typeof(AccessViolationException),
    };

    [Fact]
    public void RandomBlobs_DoNotCrashOrHang()
    {
        var random = new Random(Seed);
        for (var i = 0; i < 120; i++)
        {
            var length = random.Next(0, 4097);
            var bytes = new byte[length];
            random.NextBytes(bytes);

            using var temp = new TempFile(bytes);
            var parser = new GptParser();

            GptParseResult result;
            try
            {
                result = parser.TryParseGpt(temp.Path, 4096);
            }
            catch (Exception ex) when (IsForbidden(ex))
            {
                Assert.Fail($"Fuzz input {i} escaped with forbidden exception: {ex.GetType().Name}");
                return;
            }

            Assert.True(Enum.IsDefined(result.Status), $"Fuzz input {i} produced an undefined status");
            Assert.NotNull(result.Partitions);
            if (result.Status == GptParseStatus.Success)
            {
                Assert.NotEmpty(result.Partitions);
                foreach (var partition in result.Partitions)
                {
                    Assert.True(partition.NumPartitionSectors >= 1);
                    Assert.True(partition.SectorSize is 512 or 4096);
                }
            }
            else
            {
                Assert.Empty(result.Partitions);
            }
        }
    }

    [Fact]
    public void TruncatedValidSample_FailsExplicitly_OrKeepsKnownEntry()
    {
        var baseline = BuildGpt(512, 1, 128, 34UL, 35UL, "boot_a");

        for (var length = 0; length <= baseline.Length; length++)
        {
            var truncated = new byte[length];
            Array.Copy(baseline, truncated, length);

            using var temp = new TempFile(truncated);
            var result = new GptParser().TryParseGpt(temp.Path, 4096);

            if (length < baseline.Length && result.Status == GptParseStatus.Success)
            {
                // A truncated image must not silently surface a fabricated entry.
                // The only acceptable Success outcome reproduces the baseline entry.
                Assert.Single(result.Partitions);
                Assert.Equal("boot_a", result.Partitions[0].Label);
                Assert.Equal(34UL, result.Partitions[0].StartSector);
                Assert.Equal(2UL, result.Partitions[0].NumPartitionSectors);
            }
        }
    }

    [Theory]
    [InlineData(5000u, 128u)]   // entry count above the 4096 cap
    [InlineData(128u, 64u)]     // entry size below 128
    [InlineData(128u, 8192u)]   // entry size above 4096
    [InlineData(128u, 200u)]     // entry size not a multiple of 128
    public void OversizedEntryArrayMetadata_IsRejected(uint entryCount, uint entrySize)
    {
        var bytes = BuildGpt(512, entryCount, entrySize, 34UL, 35UL, "boot_a");
        using var temp = new TempFile(bytes);

        var result = new GptParser().TryParseGpt(temp.Path, 4096);

        Assert.Equal(GptParseStatus.Invalid, result.Status);
        Assert.Empty(result.Partitions);
    }

    [Fact]
    public void EntryArrayBeyondFile_IsRejectedWithoutLargeAllocation()
    {
        var bytes = BuildGpt(512, 128, 128, 34UL, 35UL, "boot_a");
        using var temp = new TempFile(bytes);

        using (var stream = new FileStream(temp.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            stream.Position = 512 + 72;
            stream.Write(BitConverter.GetBytes(ulong.MaxValue / 2));
        }

        var result = new GptParser().TryParseGpt(temp.Path, 4096);

        Assert.Equal(GptParseStatus.Invalid, result.Status);
        Assert.Empty(result.Partitions);
    }

    [Fact]
    public void RandomLbaArithmetic_SkipsInvalidRanges_DoesNotWrap()
    {
        var random = new Random(Seed);
        for (var i = 0; i < 100; i++)
        {
            var start = NextUlong(random);
            var end = NextUlong(random);
            var bytes = BuildGpt(512, 1, 128, start, end, "boot_a");

            using var temp = new TempFile(bytes);
            var result = new GptParser().TryParseGpt(temp.Path, 4096);

            if (result.Status == GptParseStatus.Success)
            {
                Assert.Single(result.Partitions);
                Assert.Equal(end - start + 1, result.Partitions[0].NumPartitionSectors);
            }
        }
    }

    private static ulong NextUlong(Random random)
    {
        Span<byte> bytes = stackalloc byte[8];
        random.NextBytes(bytes);
        return BitConverter.ToUInt64(bytes);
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

    private static byte[] BuildGpt(int sectorSize, uint entryCount, uint entrySize,
        ulong startLba, ulong endLba, string label)
    {
        int entryOffset = sectorSize * 2;
        int entryBytes = Math.Max(128, checked((int)((long)entryCount * entrySize)));
        var data = new byte[entryOffset + entryBytes];
        var header = new byte[92];
        Encoding.ASCII.GetBytes("EFI PART").CopyTo(header, 0);
        BitConverter.GetBytes((uint)92).CopyTo(header, 12);
        BitConverter.GetBytes(2UL).CopyTo(header, 72);
        BitConverter.GetBytes(entryCount).CopyTo(header, 80);
        BitConverter.GetBytes(entrySize).CopyTo(header, 84);
        header.CopyTo(data, sectorSize);

        var entry = new byte[128];
        entry[0] = 0xAA;
        BitConverter.GetBytes(startLba).CopyTo(entry, 32);
        BitConverter.GetBytes(endLba).CopyTo(entry, 40);
        var name = Encoding.Unicode.GetBytes(label);
        name.CopyTo(entry, 56);
        entry.CopyTo(data, entryOffset);

        BitConverter.GetBytes(Crc32.Compute(new ReadOnlySpan<byte>(data, entryOffset, entryBytes)))
            .CopyTo(data, sectorSize + 88);
        var headerCopy = new ReadOnlySpan<byte>(data, sectorSize, 92).ToArray();
        BitConverter.GetBytes(0u).CopyTo(headerCopy, 16);
        BitConverter.GetBytes(Crc32.Compute(headerCopy)).CopyTo(data, sectorSize + 16);
        return data;
    }

    private sealed class TempFile : IDisposable
    {
        public TempFile(byte[] content)
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"violet-r3p2-gpt-{Guid.NewGuid():N}.bin");
            File.WriteAllBytes(Path, content);
        }

        public string Path { get; }

        public void Dispose() => File.Delete(Path);
    }
}
