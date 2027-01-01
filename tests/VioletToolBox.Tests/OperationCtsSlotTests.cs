using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class OperationCtsSlotTests
{
    private static bool IsDisposed(CancellationTokenSource cts)
    {
        try
        {
            _ = cts.Token;
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    [Fact]
    public void TryGetToken_EmptySlot_ReturnsFalse()
    {
        using var slot = new OperationCtsSlot();

        Assert.False(slot.TryGetToken(out var token));
        Assert.Equal(CancellationToken.None, token);
    }

    [Fact]
    public void TryGetToken_ActiveSource_ReturnsToken()
    {
        using var slot = new OperationCtsSlot();
        var cts = new CancellationTokenSource();
        slot.Replace(cts);

        Assert.True(slot.TryGetToken(out var token));
        Assert.Equal(cts.Token, token);

        slot.Clear(cts);
    }

    [Fact]
    public void Replace_CancelsAndDisposesPreviousSource()
    {
        using var slot = new OperationCtsSlot();
        var first = new CancellationTokenSource();

        slot.Replace(first);
        slot.Replace(new CancellationTokenSource());

        Assert.True(first.IsCancellationRequested);
        Assert.True(IsDisposed(first));
    }

    [Fact]
    public void TryGetToken_AfterDispose_ReturnsFalseWithoutThrowing()
    {
        var slot = new OperationCtsSlot();
        slot.Replace(new CancellationTokenSource());

        slot.Dispose();

        Assert.False(slot.TryGetToken(out var token));
        Assert.Equal(CancellationToken.None, token);
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        var slot = new OperationCtsSlot();
        slot.Replace(new CancellationTokenSource());

        slot.Dispose();
        slot.Dispose();

        Assert.False(slot.TryGetToken(out _));
    }

    [Fact]
    public void Clear_WrongInstance_DoesNotClearOrDisposeCurrent()
    {
        using var slot = new OperationCtsSlot();
        var current = new CancellationTokenSource();
        var stale = new CancellationTokenSource();

        slot.Replace(current);
        slot.Clear(stale);

        Assert.True(slot.TryGetToken(out _));
        Assert.False(IsDisposed(current));

        stale.Dispose();
    }

    [Fact]
    public void Clear_MatchingInstance_ClearsAndDisposes()
    {
        using var slot = new OperationCtsSlot();
        var current = new CancellationTokenSource();

        slot.Replace(current);
        slot.Clear(current);

        Assert.False(slot.TryGetToken(out _));
        Assert.True(IsDisposed(current));
    }

    [Fact]
    public async Task ConcurrentReplace_AllObservedSourcesAreCancelled_NoLostCancellation()
    {
        using var slot = new OperationCtsSlot();
        var observed = new ConcurrentBag<CancellationTokenSource>();

        void Worker()
        {
            for (var i = 0; i < 500; i++)
            {
                var cts = new CancellationTokenSource();
                observed.Add(cts);
                slot.Replace(cts);
            }
        }

        var worker1 = Task.Run(Worker);
        var worker2 = Task.Run(Worker);
        await Task.WhenAll(worker1, worker2);

        slot.Dispose();

        Assert.Equal(1000, observed.Count);
        foreach (var cts in observed)
        {
            Assert.True(cts.IsCancellationRequested);
        }
    }
}
