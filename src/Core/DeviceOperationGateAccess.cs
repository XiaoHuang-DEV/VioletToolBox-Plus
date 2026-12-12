using System;
using System.Threading;
using System.Threading.Tasks;

namespace VioletToolBox.Core;

/// <summary>
/// Bounded acquisition over the shared device-operation semaphore. A busy gate returns
/// false after the timeout instead of blocking indefinitely, so callers can report
/// "有其它设备操作在进行" explicitly. Cancellation of the caller token still throws.
/// </summary>
public static class DeviceOperationGateAccess
{
    /// <summary>Waits up to <paramref name="timeout"/>; true when acquired, false on timeout.</summary>
    public static Task<bool> TryAcquireAsync(SemaphoreSlim gate, TimeSpan timeout, CancellationToken ct = default)
        => gate.WaitAsync(timeout, ct);
}
