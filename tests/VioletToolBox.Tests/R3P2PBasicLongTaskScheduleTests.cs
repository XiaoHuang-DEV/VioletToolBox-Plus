using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// R3-P2P schedule coverage for detached bridge long tasks. The slot token must
/// not be handed to the scheduler: when it is already cancelled before the task
/// is scheduled, <see cref="Task.Run(Action, CancellationToken)"/> skips the body
/// and the terminal event/slot cleanup never run. The safe seam always starts the
/// body, which observes the token itself and still reaches its terminal path.
/// </summary>
[Collection(DetachedTaskCounterGroup.Name)]
public sealed class R3P2PBasicLongTaskScheduleTests
{
    [Fact]
    public async Task PreCancelledToken_BodyStillRunsAndTerminalPathIsReached()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        CancellationToken ct = cts.Token;

        var bodyEntered = false;
        var terminalEventEmitted = false;

        var task = LongTaskCancelHelper.RunDetachedBodyAsync(async token =>
        {
            bodyEntered = true;
            try
            {
                token.ThrowIfCancellationRequested();
                await Task.CompletedTask;
            }
            catch (OperationCanceledException)
            {
                terminalEventEmitted = true;
            }
        }, ct);

        await task;

        Assert.True(bodyEntered);
        Assert.True(terminalEventEmitted);
    }

    [Fact]
    public async Task LiveToken_BodyRunsToCompletion()
    {
        var bodyRan = false;

        await LongTaskCancelHelper.RunDetachedBodyAsync(
            _ =>
            {
                bodyRan = true;
                return Task.CompletedTask;
            },
            CancellationToken.None);

        Assert.True(bodyRan);
    }

    [Fact]
    public async Task PreCancelled_DetachedBodySkipsSideEffectWrite_TerminatesCancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        CancellationToken ct = cts.Token;

        var bodyEntered = false;
        var writeInvoked = 0;
        var state = "running";

        var task = LongTaskCancelHelper.RunDetachedBodyAsync(async token =>
        {
            bodyEntered = true;
            try
            {
                // Mirror the repair inner Task.Run seam: the scheduler token stays
                // None and the delegate observes the slot token itself.
                await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    Interlocked.Increment(ref writeInvoked);
                }, CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                state = "cancelled";
            }
        }, ct);

        await task;

        Assert.True(bodyEntered);
        Assert.Equal(0, writeInvoked);
        Assert.Equal("cancelled", state);
    }

    [Fact]
    public async Task ModuleInstall_PreCancelled_NoRunnerStepRuns_TerminatesCancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        CancellationToken ct = cts.Token;

        var pushCalls = 0;
        var rootCheckCalls = 0;
        var installCalls = 0;
        var state = "running";

        var task = LongTaskCancelHelper.RunDetachedBodyAsync(async token =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                Interlocked.Increment(ref pushCalls);
                Interlocked.Increment(ref rootCheckCalls);
                Interlocked.Increment(ref installCalls);
                await Task.CompletedTask;
            }
            catch (OperationCanceledException)
            {
                state = "cancelled";
            }
        }, ct);

        await task;

        Assert.Equal(0, pushCalls);
        Assert.Equal(0, rootCheckCalls);
        Assert.Equal(0, installCalls);
        Assert.Equal("cancelled", state);
    }

    [Fact]
    public async Task ModuleInstall_CancelMidFlight_AbortsInFlightStep_SkipsInstall()
    {
        using var cts = new CancellationTokenSource();
        var stepEntered = new ManualResetEventSlim();
        var stepReleased = new TaskCompletionSource();
        var pushCalls = 0;
        var rootCheckCalls = 0;
        var installCalls = 0;
        var state = "running";

        var task = LongTaskCancelHelper.RunDetachedBodyAsync(async token =>
        {
            try
            {
                Interlocked.Increment(ref pushCalls);
                stepEntered.Set();
                // In-flight push step parks on the gate; the cancel must be the only
                // signal that releases this wait, so do not complete the gate from the
                // test until the body has terminated.
                await stepReleased.Task.WaitAsync(token);
                // Re-check the slot token at the next step boundary, mirroring the
                // production per-process cancellation check; a cancel that raced the
                // gate release aborts here instead of falling through to root check/install.
                token.ThrowIfCancellationRequested();
                Interlocked.Increment(ref rootCheckCalls);
                Interlocked.Increment(ref installCalls);
            }
            catch (OperationCanceledException)
            {
                state = "cancelled";
            }
        }, cts.Token);

        Assert.True(stepEntered.Wait(TimeSpan.FromSeconds(2)));
        cts.Cancel();

        await task;

        // Release the gate only after the terminal path has run; it has no effect on
        // the assertions, which are read after the task completes.
        stepReleased.TrySetResult();

        Assert.Equal(1, pushCalls);
        Assert.Equal(0, rootCheckCalls);
        Assert.Equal(0, installCalls);
        Assert.Equal("cancelled", state);
    }
}
