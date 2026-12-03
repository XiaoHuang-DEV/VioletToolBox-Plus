using System.Buffers.Binary;
using System.Text;
using Payload_Dumper_C_.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class ZipStoredEntryLocatorTests
{
    [Fact]
    public async Task StoredEntryExactLengthIsExtracted()
    {
        const int payloadLength = 8;
        byte[] zipLikeBytes = BuildStoredEntry(Encoding.UTF8.GetBytes("12345678"));
        var entry = new ZipStoredEntryLocator.ZipEntryInfo("payload.bin", payloadLength, payloadLength, 0, 0);
        using var output = new MemoryStream();

        await using var reader = new ByteArrayReader(zipLikeBytes);
        await ZipStoredEntryLocator.ExtractEntryAsync(reader, entry, output, CancellationToken.None);

        Assert.Equal(Encoding.UTF8.GetBytes("12345678"), output.ToArray());
    }

    [Fact]
    public async Task StoredEntryShortReadThrowsInsteadOfSucceeding()
    {
        byte[] zipLikeBytes = BuildStoredEntry(Encoding.UTF8.GetBytes("1234"));
        var entry = new ZipStoredEntryLocator.ZipEntryInfo("payload.bin", 8, 8, 0, 0);
        using var output = new MemoryStream();

        await using var reader = new ByteArrayReader(zipLikeBytes);
        var exception = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ZipStoredEntryLocator.ExtractEntryAsync(reader, entry, output, CancellationToken.None));

        Assert.Contains("读取不完整", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StoredEntrySizeMismatchIsRejectedBeforeWriting()
    {
        byte[] zipLikeBytes = BuildStoredEntry(Encoding.UTF8.GetBytes("12345678"));
        var entry = new ZipStoredEntryLocator.ZipEntryInfo("payload.bin", 4, 8, 0, 0);
        using var output = new MemoryStream();

        await using var reader = new ByteArrayReader(zipLikeBytes);
        var exception = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ZipStoredEntryLocator.ExtractEntryAsync(reader, entry, output, CancellationToken.None));

        Assert.Contains("大小不一致", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, output.Length);
    }

    private static byte[] BuildStoredEntry(byte[] data)
    {
        var header = new byte[30];
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0, 4), 0x04034b50);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28, 2), 0);

        var result = new byte[header.Length + data.Length];
        header.CopyTo(result, 0);
        data.CopyTo(result, header.Length);
        return result;
    }

    private sealed class ByteArrayReader : IRandomAccessReader
    {
        private readonly byte[] _data;
        private long _bytesRead;

        public ByteArrayReader(byte[] data)
        {
            _data = data;
        }

        public long BytesRead => _bytesRead;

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
            _bytesRead += available;
            return ValueTask.FromResult(available);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
