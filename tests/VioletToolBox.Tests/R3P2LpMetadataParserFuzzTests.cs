using System;
using System.IO;
using System.Security.Cryptography;
using Yu.Modular.Qualcomm.Firehose.Parsers;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// R3P2 deterministic fuzz, truncation and limit coverage for
/// <see cref="LpMetadataParser"/>. Inputs come from a fixed-seed in-memory reader;
/// the parser must return null or a partition list, and may only surface
/// <see cref="InvalidDataException"/> for checksum failures.
/// </summary>
[Trait("Category", "Fuzz")]
public sealed class R3P2LpMetadataParserFuzzTests
{
    private const int Seed = 12345;
    private const int GeometryOffset = 4096;
    private const int MetadataOffset = 4096 * 3;
    private const uint MetadataMaxSize = 4096;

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
            var length = random.Next(0, 20001);
            var bytes = new byte[length];
            random.NextBytes(bytes);

            var reader = new MemoryByteReader(bytes);
            List<LpPartitionInfo>? partitions;
            try
            {
                partitions = LpMetadataParser.Parse(reader);
            }
            catch (InvalidDataException)
            {
                continue;
            }
            catch (Exception ex) when (IsForbidden(ex))
            {
                Assert.Fail($"Fuzz input {i} escaped with forbidden exception: {ex.GetType().Name}");
                return;
            }

            if (partitions is null) continue;
            foreach (var partition in partitions)
            {
                Assert.NotNull(partition.Name);
                Assert.True(partition.TotalSectors >= 0);
            }
        }
    }

    [Fact]
    public void TruncatedValidSample_FailsExplicitly_OrKeepsBaseline()
    {
        var baseline = BuildChecksummedSample();

        for (var length = 0; length <= baseline.Length; length++)
        {
            var truncated = new byte[length];
            Array.Copy(baseline, truncated, length);

            List<LpPartitionInfo>? partitions;
            try
            {
                partitions = LpMetadataParser.Parse(new MemoryByteReader(truncated));
            }
            catch (InvalidDataException)
            {
                continue;
            }

            if (length < baseline.Length)
            {
                Assert.Null(partitions);
            }
        }
    }

    [Theory]
    [InlineData(17u * 1024 * 1024, 4096u)] // metadata max size above 16 MiB
    [InlineData(4096u, 0u)]                  // block size zero
    [InlineData(4096u, 511u)]                // block size below 512
    [InlineData(4096u, 65537u)]              // block size above 65536
    [InlineData(4096u, 768u)]                 // block size not a power of two
    public void RejectedGeometryFields_ReturnNull(uint metadataMaxSize, uint logicalBlockSize)
    {
        var data = new byte[MetadataOffset + MetadataMaxSize];
        WriteGeometry(data, metadataMaxSize, logicalBlockSize);

        var partitions = LpMetadataParser.Parse(new MemoryByteReader(data));

        Assert.Null(partitions);
    }

    [Fact]
    public void OversizedTableDescriptors_AreRejected()
    {
        var data = BuildChecksummedSample();
        var meta = data.AsSpan(MetadataOffset, (int)MetadataMaxSize);

        // Partitions descriptor: huge entry count and entry size, still inside the
        // metadata buffer on paper; the bounds check must reject the combination.
        meta[12..44].Clear();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(meta[84..], 10_000_000u);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(meta[88..], 10_000u);
        SHA256.HashData(meta[..128]).CopyTo(meta[12..44]);

        var partitions = LpMetadataParser.Parse(new MemoryByteReader(data));

        Assert.Null(partitions);
    }

    private static byte[] BuildChecksummedSample()
    {
        var data = new byte[MetadataOffset + (int)MetadataMaxSize];
        WriteGeometry(data, MetadataMaxSize, 4096);

        var meta = data.AsSpan(MetadataOffset, (int)MetadataMaxSize);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(meta[0..], 0x414C5030u);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(meta[4..], 10);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(meta[6..], 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(meta[8..], 128u);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(meta[44..], 128u);

        var tables = meta.Slice(128, 128);
        SHA256.HashData(tables).CopyTo(meta[48..80]);
        SHA256.HashData(meta[..128]).CopyTo(meta[12..44]);
        return data;
    }

    private static void WriteGeometry(byte[] data, uint metadataMaxSize, uint logicalBlockSize)
    {
        var geom = data.AsSpan(GeometryOffset, 4096);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(geom[0..], 0x616c4467u);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(geom[4..], 52u);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(geom[40..], metadataMaxSize);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(geom[48..], logicalBlockSize);
        SHA256.HashData(geom[..52]).CopyTo(geom[8..40]);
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
