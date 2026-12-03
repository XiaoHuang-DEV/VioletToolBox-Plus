using System.Buffers.Binary;
using System.Text;
using Payload_Dumper_C_.Core;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Regression tests for the S3 slice fixes that target sources already linked into
/// the test project: manifest block-size validation and stored-entry CRC verification
/// on the direct range-read path.
/// </summary>
public sealed class R3S3RegressionTests
{
    [Fact]
    public void ValidateBlockSizeRejectsZero()
    {
        var exception = Assert.Throws<InvalidDataException>(() =>
            PayloadBounds.ValidateBlockSize(0, "manifest"));

        Assert.Contains("block size", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateBlockSizeRejectsNonPowerOfTwo()
    {
        Assert.Throws<InvalidDataException>(() =>
            PayloadBounds.ValidateBlockSize(3072, "manifest"));
    }

    [Fact]
    public void ValidateBlockSizeAcceptsPowerOfTwo()
    {
        PayloadBounds.ValidateBlockSize(4096, "manifest");
    }

    [Fact]
    public async Task VerifyStoredEntryCrcPassesOnMatchingChecksum()
    {
        byte[] data = Encoding.UTF8.GetBytes("12345678");
        uint crc = Crc32.Compute(data);
        var entry = new ZipStoredEntryLocator.ZipEntryInfo("payload.bin", data.Length, data.Length, 0, 0, crc);
        await using var reader = new ByteArrayReader(BuildStoredEntry(data));

        await ZipStoredEntryLocator.VerifyStoredEntryCrcAsync(reader, entry, CancellationToken.None);
    }

    [Fact]
    public async Task VerifyStoredEntryCrcRejectsMismatchedChecksum()
    {
        byte[] data = Encoding.UTF8.GetBytes("12345678");
        var entry = new ZipStoredEntryLocator.ZipEntryInfo("payload.bin", data.Length, data.Length, 0, 0, 0x01234567u);
        await using var reader = new ByteArrayReader(BuildStoredEntry(data));

        var exception = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ZipStoredEntryLocator.VerifyStoredEntryCrcAsync(reader, entry, CancellationToken.None));

        Assert.Contains("CRC32", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task VerifyStoredEntryCrcRejectsNonStoredMethod()
    {
        byte[] data = Encoding.UTF8.GetBytes("12345678");
        var entry = new ZipStoredEntryLocator.ZipEntryInfo("payload.bin", data.Length, data.Length, 8, 0);
        await using var reader = new ByteArrayReader(BuildStoredEntry(data));

        var exception = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ZipStoredEntryLocator.VerifyStoredEntryCrcAsync(reader, entry, CancellationToken.None));

        Assert.Contains("Stored", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task VerifyStoredEntryCrcRejectsSizeMismatch()
    {
        byte[] data = Encoding.UTF8.GetBytes("12345678");
        var entry = new ZipStoredEntryLocator.ZipEntryInfo("payload.bin", 4, 8, 0, 0);
        await using var reader = new ByteArrayReader(BuildStoredEntry(data));

        var exception = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ZipStoredEntryLocator.VerifyStoredEntryCrcAsync(reader, entry, CancellationToken.None));

        Assert.Contains("大小不一致", exception.Message, StringComparison.Ordinal);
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
