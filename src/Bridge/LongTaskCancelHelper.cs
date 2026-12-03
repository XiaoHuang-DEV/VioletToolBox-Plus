using System.Threading;

namespace WpfApp1;

/// <summary>
/// Pure decision for cancelling a long-task cancellation source. Kept free of
/// WPF and event dependencies so the no-active-task, cancellation, and
/// idempotence rules can be verified in isolation.
/// </summary>
internal static class LongTaskCancelHelper
{
    /// <summary>Outcome of a cancel request against one long-task slot.</summary>
    internal readonly record struct Outcome(bool Ok, bool Cancelled)
    {
        /// <summary>No active source: nothing was cancelled, no exception was thrown.</summary>
        public static Outcome NoActive => new(false, false);

        /// <summary>A cancel signal was sent to the active source.</summary>
        public static Outcome SignalSent => new(true, true);
    }

    /// <summary>
    /// Requests cancellation on <paramref name="cts"/>. A null or already
    /// released source is a no-op: returns <see cref="Outcome.NoActive"/>
    /// without throwing. Calling again on the same source is safe.
    /// </summary>
    public static Outcome Cancel(CancellationTokenSource? cts)
    {
        if (cts is null) return Outcome.NoActive;
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            return Outcome.NoActive;
        }

        return Outcome.SignalSent;
    }

    /// <summary>
    /// Schedules a detached long-task body on the thread pool without handing the
    /// slot token to the scheduler. Passing an already-cancelled token to
    /// <see cref="Task.Run(System.Action, CancellationToken)"/> would skip the
    /// delegate body entirely, so the terminal event and slot cleanup would never
    /// run. The body always starts and observes the slot token through its own
    /// cancellation checks; the scheduler token stays <see cref="CancellationToken.None"/>.
    /// </summary>
    internal static Task RunDetachedBodyAsync(Func<CancellationToken, Task> body, CancellationToken cancellationToken)
        => Task.Run(() => body(cancellationToken), CancellationToken.None);
}

/// <summary>
/// Orchestrates the preflight, atomic write/erase, and flush stages of a destructive
/// TWRP operation. Cancellation is honored promptly during preflight; once the atomic
/// stage starts, a cancel request is recorded but cannot interrupt the dd or the
/// following sync. A half-written partition is worse than a completed write that is
/// afterwards reported as cancelled.
///
/// Residual risk (not solved by this gate): power loss or process kill during the dd or
/// sync window leaves no automatic rollback; the partition may be partially written and
/// requires a full reflash to recover.
/// </summary>
internal static class AtomicStageRunner
{
    /// <summary>
    /// Runs <paramref name="preflight"/> under the caller's cancellation token, so a cancel
    /// aborts promptly before any device mutation. Then runs <paramref name="atomic"/> and
    /// <paramref name="flush"/> with cancellation suppressed; a cancel recorded during that
    /// window is surfaced only after <paramref name="flush"/> has completed.
    /// </summary>
    /// <returns>True when a cancel was requested during the atomic/flush window.</returns>
    public static async Task<bool> RunAsync(
        Func<CancellationToken, Task> preflight,
        Func<Task> atomic,
        Func<Task> flush,
        CancellationToken cancellationToken)
    {
        await preflight(cancellationToken);

        var tracker = new AtomicCancelTracker();
        using var registration = tracker.Arm(cancellationToken);

        await atomic();
        await flush();

        return tracker.CancelRequested;
    }

    private sealed class AtomicCancelTracker
    {
        private int _cancelRequested;

        public bool CancelRequested => Volatile.Read(ref _cancelRequested) == 1;

        public IDisposable Arm(CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                Interlocked.Exchange(ref _cancelRequested, 1);
                return NullDisposable.Instance;
            }

            return cancellationToken.Register(() => Interlocked.Exchange(ref _cancelRequested, 1));
        }
    }

    private sealed class NullDisposable : IDisposable
    {
        public static readonly NullDisposable Instance = new();

        public void Dispose()
        {
        }
    }
}
