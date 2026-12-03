using System;
using System.IO;
using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class BoundedStreamsTests
{
    private const long SmallCap = 16;

    [Fact]
    public async Task ReadBoundedAsync_ExactlyAtLimit_ReturnsAllBytes()
    {
        var data = new byte[SmallCap];
        new Random(42).NextBytes(data);
        await using var stream = new MemoryStream(data);

        var result = await BoundedStreams.ReadBoundedAsync(stream, SmallCap);

        Assert.Equal(data, result);
    }

    [Fact]
    public async Task ReadBoundedAsync_LimitPlusOne_Throws()
    {
        var stream = new ReadRecordingStream(new byte[SmallCap + 1]);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => BoundedStreams.ReadBoundedAsync(stream, SmallCap));

        Assert.Contains(SmallCap.ToString(), ex.Message);
    }

    [Fact]
    public async Task ReadBoundedAsync_DeclaredLengthOverLimit_FailsBeforeReading()
    {
        var stream = new ReadRecordingStream(Array.Empty<byte>());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => BoundedStreams.ReadBoundedAsync(stream, SmallCap, SmallCap + 1));

        Assert.False(stream.ReadCalled);
        Assert.Contains(SmallCap.ToString(), ex.Message);
    }

    [Fact]
    public async Task ReadBoundedAsync_DeclaredLengthAtLimit_Passes()
    {
        var data = new byte[SmallCap];
        await using var stream = new MemoryStream(data);

        var result = await BoundedStreams.ReadBoundedAsync(stream, SmallCap, SmallCap);

        Assert.Equal(SmallCap, result.Length);
    }

    [Fact]
    public async Task ReadBoundedAsync_EmptyStream_ReturnsEmpty()
    {
        await using var stream = new MemoryStream(Array.Empty<byte>());

        var result = await BoundedStreams.ReadBoundedAsync(stream, SmallCap);

        Assert.Empty(result);
    }

    private sealed class ReadRecordingStream : Stream
    {
        private readonly byte[] _data;
        private int _position;

        public ReadRecordingStream(byte[] data) => _data = data;

        public bool ReadCalled { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => _position = (int)value; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadCalled = true;
            int available = _data.Length - _position;
            if (available <= 0) return 0;
            int n = Math.Min(count, available);
            Array.Copy(_data, _position, buffer, offset, n);
            _position += n;
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
