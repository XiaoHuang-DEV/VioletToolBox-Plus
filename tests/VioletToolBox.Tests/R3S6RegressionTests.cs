using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Core;
using WpfApp1.MCP;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// R3-S6 regression coverage: bounded process output truncation and the MCP event
/// buffer's sequence ordering, capacity eviction, and snapshot filtering.
/// </summary>
public sealed class R3S6RegressionTests
{
    // ── BoundedProcessOutput ──────────────────────────────────────────────

    [Fact]
    public async Task ReadBoundedStream_WithinCap_ReturnsAllText()
    {
        using var reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes("hello world")));

        var result = await BoundedProcessOutput.ReadAsync(reader, 1024);

        Assert.Equal("hello world", result);
    }

    [Fact]
    public async Task ReadBoundedStream_OverCap_TruncatesToCapKeepsPrefix()
    {
        var content = new string('a', 100);
        using var reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(content)));

        var result = await BoundedProcessOutput.ReadAsync(reader, 30);

        Assert.Equal(30, result.Length);
        Assert.Equal(new string('a', 30), result);
    }

    [Fact]
    public async Task ReadBoundedStream_EmptyReader_ReturnsEmpty()
    {
        using var reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(string.Empty)));

        var result = await BoundedProcessOutput.ReadAsync(reader, 16);

        Assert.Empty(result);
    }

    [Fact]
    public async Task ReadBoundedStream_CancelledToken_ThrowsOperationCanceled()
    {
        using var reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes("never reached")));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => BoundedProcessOutput.ReadAsync(reader, 16, cts.Token));
    }

    [Fact]
    public async Task ReadBoundedStream_NonPositiveCap_ThrowsArgumentOutOfRange()
    {
        using var reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes("x")));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => BoundedProcessOutput.ReadAsync(reader, 0));
    }

    // ── EventBuffer ────────────────────────────────────────────────────────

    [Fact]
    public void Snapshot_AfterSeq_ReturnsOnlyNewerEvents()
    {
        var buffer = new EventBuffer();
        buffer.Push("log", "first");
        buffer.Push("progress", "second");
        buffer.Push("log", "third");

        var snapshot = Serialize(buffer.Snapshot(2));
        var events = snapshot.GetProperty("events");

        Assert.Equal(1, events.GetArrayLength());
        Assert.Equal(3L, events[0].GetProperty("seq").GetInt64());
        Assert.Equal("third", events[0].GetProperty("args").GetString());
        Assert.Equal(3L, snapshot.GetProperty("lastSeq").GetInt64());
        Assert.False(snapshot.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public void Snapshot_EmptyBuffer_ReturnsEmptyFeed()
    {
        var buffer = new EventBuffer();

        var snapshot = Serialize(buffer.Snapshot(0));

        Assert.Equal(0, snapshot.GetProperty("events").GetArrayLength());
        Assert.Equal(0L, snapshot.GetProperty("lastSeq").GetInt64());
        Assert.False(snapshot.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public void Push_BeyondCapacity_EvictsOldestAndFlagsHasMore()
    {
        const int capacity = 2000;
        var buffer = new EventBuffer();
        for (var i = 1; i <= capacity + 1; i++)
        {
            buffer.Push("log", $"event-{i}");
        }

        var snapshot = Serialize(buffer.Snapshot(0));
        var events = snapshot.GetProperty("events");

        Assert.Equal(capacity, events.GetArrayLength());
        Assert.Equal(2L, events[0].GetProperty("seq").GetInt64());
        Assert.Equal(capacity + 1L, snapshot.GetProperty("lastSeq").GetInt64());
        Assert.True(snapshot.GetProperty("hasMore").GetBoolean());
    }

    private static JsonElement Serialize(object snapshot) =>
        JsonSerializer.SerializeToElement(snapshot);
}
