using System;
using System.Threading;

namespace VioletToolBox.Bridge;

/// <summary>
/// Single-slot cancellation source with a deterministic replace/dispose lifecycle.
/// All mutable state is guarded by <see cref="_gate"/>. Token reads never throw
/// <see cref="ObjectDisposedException"/>: an empty, disposed, or released slot
/// reports <see langword="false"/> so the caller fails closed instead of crashing.
/// </summary>
internal sealed class OperationCtsSlot : IDisposable
{
    /// <summary>
    /// Timeout for a standalone command started when the shared slot is empty.
    /// The fallback source cannot be stopped through the shared slot, so it bounds itself.
    /// </summary>
    public static TimeSpan StandaloneCommandTimeout => TimeSpan.FromSeconds(30);

    private readonly object _gate = new();
    private CancellationTokenSource? _current;
    private bool _disposed;

    /// <summary>
    /// Cancels and disposes the previous source under the lock, then installs the
    /// replacement. The previous task is always signalled before the new source
    /// becomes active.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="next"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">The slot has already been disposed.</exception>
    public void Replace(CancellationTokenSource next)
    {
        ArgumentNullException.ThrowIfNull(next);
        lock (_gate)
        {
            if (_disposed)
            {
                next.Dispose();
                throw new ObjectDisposedException(nameof(OperationCtsSlot));
            }

            var previous = _current;
            _current = next;
            ReleaseLocked(previous);
        }
    }

    /// <summary>
    /// Snapshots the active cancellation token. Returns <see langword="false"/>
    /// when the slot is empty, disposed, or the active source has already been
    /// released; the caller must then treat the operation as finished or cancelled
    /// rather than register against a disposed source.
    /// </summary>
    public bool TryGetToken(out CancellationToken token)
    {
        lock (_gate)
        {
            if (_disposed || _current is null)
            {
                token = CancellationToken.None;
                return false;
            }

            try
            {
                token = _current.Token;
                return true;
            }
            catch (ObjectDisposedException)
            {
                token = CancellationToken.None;
                return false;
            }
        }
    }

    /// <summary>
    /// Clears and disposes the source only when it still matches
    /// <paramref name="expected"/>. A stale task cannot clear the slot that a
    /// later task has installed.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="expected"/> is null.</exception>
    public void Clear(CancellationTokenSource expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        lock (_gate)
        {
            if (!ReferenceEquals(_current, expected)) return;
            _current = null;
            ReleaseLocked(expected);
        }
    }

    /// <summary>
    /// Cancels the active source without clearing the slot. Best-effort: a
    /// disposed or empty slot is a no-op.
    /// </summary>
    public void CancelActive()
    {
        lock (_gate)
        {
            if (_disposed || _current is null) return;
            try { _current.Cancel(); }
            catch (ObjectDisposedException) { /* released by a concurrent Clear */ }
        }
    }

    /// <summary>Indicates whether the slot currently holds an active source.</summary>
    public bool HasActive
    {
        get
        {
            lock (_gate) return !_disposed && _current is not null;
        }
    }

    /// <summary>Snapshots the active source for shutdown-time cancellation only.</summary>
    public CancellationTokenSource? Current
    {
        get
        {
            lock (_gate) return _disposed ? null : _current;
        }
    }

    /// <summary>
    /// Cancels and disposes the active source, if any. Safe to call more than once.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseLocked(_current);
            _current = null;
        }
    }

    private static void ReleaseLocked(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { /* already released */ }
        try { cts.Dispose(); }
        catch (ObjectDisposedException) { /* already released */ }
    }
}
