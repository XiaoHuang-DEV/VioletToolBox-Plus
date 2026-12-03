using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Payload_Dumper_C_.Core;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Coverage for the deflate (compression method 8) ZIP path and the
/// <see cref="ZipStoredEntryLocator.RandomAccessSliceStream"/> boundary behavior.
///
/// End-to-end scope note: these tests drive the real locator, slice stream, deflate
/// codec, CRC-32 check and write-out through an in-memory <see cref="IRandomAccessReader"/>.
/// The higher <c>PayloadProcessing.OpenSourceAsync</c> / <c>ReadManifestAsync</c>
/// pipeline is not linked into this headless test assembly: it targets
/// net10.0-windows with WPF enabled, depends on the Grpc.Tools-generated
/// <c>UpdateMetadata.cs</c> protobuf model and on the Google.Protobuf package, none
/// of which the plain net10.0 test project references. The manifest protobuf parse
/// and operation-apply layers therefore remain uncovered here; the ZIP locate ->
/// slice -> decompress -> verify -> write-out chain below is exercised for real.
/// </summary>
public sealed class ZipDeflateSliceStreamTests
{
    private const ushort MethodStored = 0;
    private const ushort MethodDeflate = 8;

    [Fact]
    public async Task DeflateEntry_DecompressesToOriginalPayload()
    {
        byte[] raw = BuildPattern(400, 7);
        var zip = BuildZip(new[] { new ZipEntryFixture("payload.bin", raw, MethodDeflate) });

        await using var reader = new MemoryReader(zip);
        var entry = (await ZipStoredEntryLocator.ListEntriesAsync(reader, CancellationToken.None))
            .Single(e => e.Name == "payload.bin");
        using var output = new MemoryStream();

        await ZipStoredEntryLocator.ExtractEntryAsync(reader, entry, output, CancellationToken.None);

        Assert.Equal(raw, output.ToArray());
    }

    [Fact]
    public async Task SliceStream_ReadFromNonZeroOffset_ReturnsSubrange()
    {
        byte[] backing = BuildPattern(100, 251);
        using var slice = new ZipStoredEntryLocator.RandomAccessSliceStream(
            new MemoryReader(backing), baseOffset: 10, length: 80, bufferSize: 16);

        var buffer = new byte[16];
        int read = await slice.ReadAsync(buffer, CancellationToken.None);

        Assert.Equal(16, read);
        Assert.Equal(backing.AsSpan(10, 16).ToArray(), buffer);
    }

    [Fact]
    public async Task SliceStream_EmptyBuffer_ReturnsZero()
    {
        byte[] backing = BuildPattern(32, 31);
        using var slice = new ZipStoredEntryLocator.RandomAccessSliceStream(
            new MemoryReader(backing), baseOffset: 0, length: 32, bufferSize: 16);

        int read = await slice.ReadAsync(Memory<byte>.Empty, CancellationToken.None);

        Assert.Equal(0, read);
    }

    [Fact]
    public async Task SliceStream_ReadToEof_ThenReadReturnsZero()
    {
        byte[] backing = BuildPattern(40, 13);
        using var slice = new ZipStoredEntryLocator.RandomAccessSliceStream(
            new MemoryReader(backing), baseOffset: 0, length: 40, bufferSize: 16);

        var first = new byte[40];
        int total = await ReadFullyAsync(slice, first);

        Assert.Equal(40, total);
        Assert.Equal(backing, first);
        Assert.Equal(0, await slice.ReadAsync(new byte[8], CancellationToken.None));
    }

    [Fact]
    public async Task SliceStream_ShortRead_ReturnsAvailableThenZero()
    {
        byte[] backing = BuildPattern(16, 17);
        using var slice = new ZipStoredEntryLocator.RandomAccessSliceStream(
            new ShortReadReader(backing), baseOffset: 0, length: 16, bufferSize: 16);

        var first = new byte[8];
        int read = await slice.ReadAsync(first, CancellationToken.None);

        Assert.Equal(2, read);
        Assert.Equal(backing.AsSpan(0, 2).ToArray(), first.AsSpan(0, 2).ToArray());
        Assert.Equal(0, await slice.ReadAsync(new byte[8], CancellationToken.None));
    }

    [Fact]
    public async Task SliceStream_DisposedRead_ThrowsObjectDisposedException()
    {
        byte[] backing = BuildPattern(16, 19);
        var slice = new ZipStoredEntryLocator.RandomAccessSliceStream(
            new MemoryReader(backing), baseOffset: 0, length: 16, bufferSize: 16);
        slice.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(
            async () => await slice.ReadAsync(new byte[8], CancellationToken.None));
    }

    [Fact]
    public async Task DeflateEntry_DeclaredSizeLargerThanStream_ThrowsInvalidData()
    {
        byte[] raw = BuildPattern(100, 23);
        var zip = BuildZip(new[] { new ZipEntryFixture("payload.bin", raw, MethodDeflate) });

        await using var reader = new MemoryReader(zip);
        var located = (await ZipStoredEntryLocator.ListEntriesAsync(reader, CancellationToken.None))
            .Single(e => e.Name == "payload.bin");
        var entry = located with { UncompressedSize = located.UncompressedSize + 20 };
        using var output = new MemoryStream();

        var ex = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ZipStoredEntryLocator.ExtractEntryAsync(reader, entry, output, CancellationToken.None));

        Assert.Contains("解压大小不符", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AsyncRead_SegmentedReads_MatchWholeRead()
    {
        byte[] backing = BuildPattern(71, 29);
        using var whole = new ZipStoredEntryLocator.RandomAccessSliceStream(
            new MemoryReader(backing), baseOffset: 0, length: backing.Length, bufferSize: 16);
        var wholeBuffer = new byte[backing.Length];
        await ReadFullyAsync(whole, wholeBuffer);

        using var segmented = new ZipStoredEntryLocator.RandomAccessSliceStream(
            new MemoryReader(backing), baseOffset: 0, length: backing.Length, bufferSize: 16);
        var segmentedBuffer = new byte[backing.Length];
        var chunk = new byte[7];
        int offset = 0;
        while (offset < backing.Length)
        {
            int read = await segmented.ReadAsync(chunk, CancellationToken.None);
            if (read == 0) break;
            chunk.AsSpan(0, read).CopyTo(segmentedBuffer.AsSpan(offset, read));
            offset += read;
        }

        Assert.Equal(backing.Length, offset);
        Assert.Equal(wholeBuffer, segmentedBuffer);
    }

    [Fact]
    public void SyncRead_ThrowsNotSupportedException()
    {
        byte[] backing = BuildPattern(16, 31);
        using var slice = new ZipStoredEntryLocator.RandomAccessSliceStream(
            new MemoryReader(backing), baseOffset: 0, length: 16, bufferSize: 16);

        Assert.Throws<NotSupportedException>(() => slice.Read(new byte[8], 0, 8));
    }

    [Fact]
    public async Task ReaderOverReportingBytes_IsClampedWithoutOverflow()
    {
        byte[] backing = BuildPattern(32, 37);
        using var slice = new ZipStoredEntryLocator.RandomAccessSliceStream(
            new OverReportingReader(backing), baseOffset: 0, length: 32, bufferSize: 8);

        var output = new byte[32];
        int total = await ReadFullyAsync(slice, output);

        Assert.Equal(32, total);
        Assert.Equal(backing, output);
    }

    [Fact]
    public async Task ReaderReturningNegative_IsRejected()
    {
        using var slice = new ZipStoredEntryLocator.RandomAccessSliceStream(
            new NegativeReader(), baseOffset: 0, length: 16, bufferSize: 16);

        await Assert.ThrowsAsync<InvalidDataException>(
            async () => await slice.ReadAsync(new byte[8], CancellationToken.None));
    }

    [Fact]
    public async Task LocalPackage_ZipToOutput_EndToEnd()
    {
        byte[] payload = BuildSyntheticPayload();
        string properties =
            "FILE_HASH=9f2c74dd2c6d11b3a0f8c6d2e5f7a9b1c3d5e7f9a1b3c5d7e9f1a3b5c7d9e1f\n" +
            "FILE_SIZE=512\n" +
            "METADATA_HASH=11223344556677889900aabbccddeeff\n";
        var zip = BuildZip(new[]
        {
            new ZipEntryFixture("payload.bin", payload, MethodDeflate),
            new ZipEntryFixture("payload_properties.txt", Encoding.UTF8.GetBytes(properties), MethodStored),
        });

        await using var reader = new MemoryReader(zip);
        var entries = await ZipStoredEntryLocator.ListEntriesAsync(reader, CancellationToken.None);
        var payloadEntry = entries.Single(e => e.Name == "payload.bin");
        var propertiesEntry = entries.Single(e => e.Name == "payload_properties.txt");

        string tempPath = Path.Combine(Path.GetTempPath(), $"violet_e2e_{Guid.NewGuid():N}.bin");
        try
        {
            await using (var payloadOut = File.Create(tempPath))
            {
                await ZipStoredEntryLocator.ExtractEntryAsync(reader, payloadEntry, payloadOut, CancellationToken.None);
            }

            var onDisk = await File.ReadAllBytesAsync(tempPath);
            Assert.Equal("CrAU"u8.ToArray(), onDisk.AsSpan(0, 4).ToArray());
            Assert.Equal(2UL, BinaryPrimitives.ReadUInt64BigEndian(onDisk.AsSpan(4, 8)));
            Assert.Equal(payload, onDisk);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }

        using var propertiesOut = new MemoryStream();
        await ZipStoredEntryLocator.ExtractEntryAsync(reader, propertiesEntry, propertiesOut, CancellationToken.None);
        var propertiesText = Encoding.UTF8.GetString(propertiesOut.ToArray());
        Assert.Contains("FILE_HASH=", propertiesText, StringComparison.Ordinal);
        Assert.Contains("FILE_SIZE=", propertiesText, StringComparison.Ordinal);
        Assert.Contains("METADATA_HASH=", propertiesText, StringComparison.Ordinal);
    }

    private static async Task<int> ReadFullyAsync(Stream stream, byte[] buffer)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset), CancellationToken.None);
            if (read == 0) break;
            offset += read;
        }

        return offset;
    }

    private static byte[] BuildSyntheticPayload()
    {
        var header = new byte[24];
        Encoding.ASCII.GetBytes("CrAU").CopyTo(header, 0);
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(4, 8), 2);
        // manifest size (offset 12) and metadata signature size (offset 20) stay zero.
        var blob = BuildPattern(64, 41);
        return Concat(new[] { header, blob });
    }

    private static byte[] BuildPattern(int length, int prime)
    {
        var data = new byte[length];
        for (int i = 0; i < length; i++)
        {
            data[i] = (byte)((i * prime) & 0xFF);
        }

        return data;
    }

    private static byte[] DeflateRaw(byte[] raw)
    {
        using var ms = new MemoryStream();
        using (var ds = new DeflateStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        {
            ds.Write(raw, 0, raw.Length);
        }

        return ms.ToArray();
    }

    private static byte[] BuildZip(IReadOnlyList<ZipEntryFixture> entries)
    {
        var lfhChunks = new List<byte[]>();
        var cdChunks = new List<byte[]>();
        long offset = 0;

        foreach (var entry in entries)
        {
            byte[] compressed = entry.Method == MethodDeflate ? DeflateRaw(entry.Raw) : entry.Raw;
            uint crc = Crc32.Compute(entry.Raw);
            byte[] name = Encoding.UTF8.GetBytes(entry.Name);

            var lfh = new byte[30 + name.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(lfh.AsSpan(0, 4), 0x04034b50);
            BinaryPrimitives.WriteUInt16LittleEndian(lfh.AsSpan(4, 2), 20);
            BinaryPrimitives.WriteUInt16LittleEndian(lfh.AsSpan(8, 2), entry.Method);
            BinaryPrimitives.WriteUInt32LittleEndian(lfh.AsSpan(14, 4), crc);
            BinaryPrimitives.WriteUInt32LittleEndian(lfh.AsSpan(18, 4), (uint)compressed.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(lfh.AsSpan(22, 4), (uint)entry.Raw.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(lfh.AsSpan(26, 2), (ushort)name.Length);
            name.CopyTo(lfh, 30);

            var cd = new byte[46 + name.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(cd.AsSpan(0, 4), 0x02014b50);
            BinaryPrimitives.WriteUInt16LittleEndian(cd.AsSpan(4, 2), 20);
            BinaryPrimitives.WriteUInt16LittleEndian(cd.AsSpan(6, 2), 20);
            BinaryPrimitives.WriteUInt16LittleEndian(cd.AsSpan(10, 2), entry.Method);
            BinaryPrimitives.WriteUInt32LittleEndian(cd.AsSpan(16, 4), crc);
            BinaryPrimitives.WriteUInt32LittleEndian(cd.AsSpan(20, 4), (uint)compressed.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(cd.AsSpan(24, 4), (uint)entry.Raw.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(cd.AsSpan(28, 2), (ushort)name.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(cd.AsSpan(42, 4), (uint)offset);
            name.CopyTo(cd, 46);

            lfhChunks.Add(lfh);
            lfhChunks.Add(compressed);
            cdChunks.Add(cd);
            offset += lfh.Length + compressed.Length;
        }

        byte[] cdBytes = Concat(cdChunks.ToArray());
        var eocd = new byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(eocd.AsSpan(0, 4), 0x06054b50);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd.AsSpan(8, 2), (ushort)entries.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd.AsSpan(10, 2), (ushort)entries.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(eocd.AsSpan(12, 4), (uint)cdBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(eocd.AsSpan(16, 4), (uint)offset);

        return Concat(lfhChunks.Concat(new[] { cdBytes, eocd }).ToArray());
    }

    private static byte[] Concat(params byte[][] parts)
    {
        int total = parts.Sum(p => p.Length);
        var all = new byte[total];
        int position = 0;
        foreach (var part in parts)
        {
            part.CopyTo(all, position);
            position += part.Length;
        }

        return all;
    }

    private sealed record ZipEntryFixture(string Name, byte[] Raw, ushort Method);

    private sealed class MemoryReader : IRandomAccessReader
    {
        private readonly byte[] _data;

        public MemoryReader(byte[] data) => _data = data;

        public long BytesRead { get; private set; }

        public ValueTask<long> GetSizeAsync(CancellationToken cancellationToken)
            => ValueTask.FromResult((long)_data.Length);

        public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (offset < 0 || offset >= _data.Length || buffer.Length == 0)
            {
                return ValueTask.FromResult(0);
            }

            int available = (int)Math.Min(buffer.Length, _data.Length - offset);
            _data.AsSpan((int)offset, available).CopyTo(buffer.Span);
            BytesRead += available;
            return ValueTask.FromResult(available);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ShortReadReader : IRandomAccessReader
    {
        private readonly byte[] _data;
        private bool _first = true;

        public ShortReadReader(byte[] data) => _data = data;

        public long BytesRead => 0;

        public ValueTask<long> GetSizeAsync(CancellationToken cancellationToken)
            => ValueTask.FromResult((long)_data.Length);

        public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (_first)
            {
                _first = false;
                int fill = Math.Min(2, (int)Math.Min(buffer.Length, _data.Length - offset));
                _data.AsSpan((int)offset, fill).CopyTo(buffer.Span[..fill]);
                return ValueTask.FromResult(fill);
            }

            return ValueTask.FromResult(0);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class OverReportingReader : IRandomAccessReader
    {
        private readonly byte[] _data;

        public OverReportingReader(byte[] data) => _data = data;

        public long BytesRead => 0;

        public ValueTask<long> GetSizeAsync(CancellationToken cancellationToken)
            => ValueTask.FromResult((long)_data.Length);

        public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
        {
            int fill = Math.Min(buffer.Length, (int)Math.Max(0, _data.Length - offset));
            _data.AsSpan((int)offset, fill).CopyTo(buffer.Span[..fill]);
            // Report more bytes than the buffer can hold; the slice must clamp this.
            return ValueTask.FromResult(fill + 8);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NegativeReader : IRandomAccessReader
    {
        public long BytesRead => 0;

        public ValueTask<long> GetSizeAsync(CancellationToken cancellationToken)
            => ValueTask.FromResult(16L);

        public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
            => ValueTask.FromResult(-1);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
