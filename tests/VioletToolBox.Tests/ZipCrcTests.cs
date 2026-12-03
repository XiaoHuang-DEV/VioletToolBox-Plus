using System.Buffers.Binary;
using System.Text;
using Payload_Dumper_C_.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class ZipCrcTests
{
    [Fact]
    public void ChecksumMatchesKnownVector()
    {
        byte[] input = Encoding.ASCII.GetBytes("123456789");
        Assert.Equal(0xCBF43926u, Crc32.Compute(input));
    }

    [Fact]
    public async Task StoredEntryMatchingCrcIsExtracted()
    {
        byte[] data = Encoding.UTF8.GetBytes("12345678");
        uint crc = Crc32.Compute(data);
        var entry = new ZipStoredEntryLocator.ZipEntryInfo("payload.bin", data.Length, data.Length, 0, 0, crc);
        await using var reader = new ByteArrayReader(BuildStoredEntry(data));
        using var output = new MemoryStream();

        await ZipStoredEntryLocator.ExtractEntryAsync(reader, entry, output, CancellationToken.None);

        Assert.Equal(data, output.ToArray());
    }

    [Fact]
    public async Task StoredEntryTamperedCrcIsRejected()
    {
        byte[] data = Encoding.UTF8.GetBytes("12345678");
        var entry = new ZipStoredEntryLocator.ZipEntryInfo("payload.bin", data.Length, data.Length, 0, 0, 0x01234567u);
        await using var reader = new ByteArrayReader(BuildStoredEntry(data));
        using var output = new MemoryStream();

        var exception = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ZipStoredEntryLocator.ExtractEntryAsync(reader, entry, output, CancellationToken.None));

        Assert.Contains("CRC32", exception.Message, StringComparison.Ordinal);
    }

    private static byte[] BuildStoredEntry(byte[] data)
    {
        const string name = "payload.bin";
        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        var header = new byte[30];
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0, 4), 0x04034b50);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26, 2), (ushort)nameBytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28, 2), 0);

        var result = new byte[header.Length + nameBytes.Length + data.Length];
        header.CopyTo(result, 0);
        nameBytes.CopyTo(result, header.Length);
        data.CopyTo(result, header.Length + nameBytes.Length);
        return result;
    }

    private sealed class ByteArrayReader : IRandomAccessReader
    {
        private readonly byte[] _data;

        public ByteArrayReader(byte[] data)
        {
            _data = data;
        }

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
}
