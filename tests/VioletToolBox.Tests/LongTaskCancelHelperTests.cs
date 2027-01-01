using System.Threading;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

[Collection(DetachedTaskCounterGroup.Name)]
public sealed class LongTaskCancelHelperTests
{
    [Fact]
    public void Cancel_NoActiveSource_ReportsNotOkNotCancelledWithoutThrowing()
    {
        var outcome = LongTaskCancelHelper.Cancel(null);

        Assert.False(outcome.Ok);
        Assert.False(outcome.Cancelled);
    }

    [Fact]
    public void Cancel_ActiveSource_SignalsTokenAndReportsCancelled()
    {
        using var cts = new CancellationTokenSource();

        var outcome = LongTaskCancelHelper.Cancel(cts);

        Assert.True(outcome.Ok);
        Assert.True(outcome.Cancelled);
        Assert.True(cts.IsCancellationRequested);
        Assert.True(cts.Token.IsCancellationRequested);
    }

    [Fact]
    public void Cancel_RepeatedCall_IsIdempotent()
    {
        using var cts = new CancellationTokenSource();

        var first = LongTaskCancelHelper.Cancel(cts);
        var second = LongTaskCancelHelper.Cancel(cts);

        Assert.True(first.Cancelled);
        Assert.True(second.Ok);
        Assert.True(second.Cancelled);
        Assert.True(cts.IsCancellationRequested);
    }

    [Fact]
    public void Cancel_DisposedSource_ReportsNoActiveWithoutThrowing()
    {
        var cts = new CancellationTokenSource();
        cts.Dispose();

        var outcome = LongTaskCancelHelper.Cancel(cts);

        Assert.False(outcome.Ok);
        Assert.False(outcome.Cancelled);
    }

    [Fact]
    public async Task AtomicStage_CancelDuringAtomicWindow_StillRunsAtomicAndFlushThenReportsCancelled()
    {
        using var cts = new CancellationTokenSource();
        var preflightRan = false;
        var atomicRan = false;
        var flushRan = false;

        var cancelled = await AtomicStageRunner.RunAsync(
            preflight: token => { preflightRan = true; return Task.CompletedTask; },
            atomic: async () => { cts.Cancel(); atomicRan = true; await Task.CompletedTask; },
            flush: () => { flushRan = true; return Task.CompletedTask; },
            cancellationToken: cts.Token);

        Assert.True(preflightRan);
        Assert.True(atomicRan);
        Assert.True(flushRan);
        Assert.True(cancelled);
    }

    [Fact]
    public async Task AtomicStage_PreflightCancelled_AbortsBeforeAtomicAndFlush()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var atomicRan = false;
        var flushRan = false;

        await Assert.ThrowsAsync<OperationCanceledException>(() => AtomicStageRunner.RunAsync(
            preflight: token => { token.ThrowIfCancellationRequested(); return Task.CompletedTask; },
            atomic: () => { atomicRan = true; return Task.CompletedTask; },
            flush: () => { flushRan = true; return Task.CompletedTask; },
            cancellationToken: cts.Token));

        Assert.False(atomicRan);
        Assert.False(flushRan);
    }

    [Fact]
    public async Task AtomicStage_PreflightValidationFailure_DoesNotEnterAtomicOrFlush()
    {
        var atomicRan = false;
        var flushRan = false;

        await Assert.ThrowsAsync<InvalidOperationException>(() => AtomicStageRunner.RunAsync(
            preflight: _ => throw new InvalidOperationException("validation failed"),
            atomic: () => { atomicRan = true; return Task.CompletedTask; },
            flush: () => { flushRan = true; return Task.CompletedTask; },
            cancellationToken: CancellationToken.None));

        Assert.False(atomicRan);
        Assert.False(flushRan);
    }

    [Fact]
    public async Task RunDetachedBody_RegistersThenRemovesAfterCompletion()
    {
        var started = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int baseline = LongTaskCancelHelper.ActiveDetachedTaskCount;

        Task detached = LongTaskCancelHelper.RunDetachedBodyAsync(
            async _ =>
            {
                started.SetResult(null);
                await release.Task;
            },
            CancellationToken.None);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(LongTaskCancelHelper.ActiveDetachedTaskCount >= baseline + 1);

        release.SetResult(null);
        await detached;

        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (LongTaskCancelHelper.ActiveDetachedTaskCount > baseline && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }
        Assert.True(LongTaskCancelHelper.ActiveDetachedTaskCount <= baseline);
    }

    [Fact]
    public async Task AtomicStage_NoCancel_ReportsNotCancelled()
    {
        using var cts = new CancellationTokenSource();

        var cancelled = await AtomicStageRunner.RunAsync(
            preflight: _ => Task.CompletedTask,
            atomic: () => Task.CompletedTask,
            flush: () => Task.CompletedTask,
            cancellationToken: cts.Token);

        Assert.False(cancelled);
    }
}
