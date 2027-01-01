using System;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Core;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Device operation gate: serializes destructive device work and rejects a second caller
    /// instead of queueing it behind an in-flight flash or transfer.
    /// </summary>
    public sealed partial class WebUIBridge
    {
        private static readonly SemaphoreSlim DeviceOperationGate = new(1, 1);

        // Bounded acquisition for short device operations: a busy gate rejects explicitly
        // instead of waiting indefinitely on another in-flight flash/transfer.
        private static readonly TimeSpan DeviceOperationGateTimeout = TimeSpan.FromSeconds(15);

        /// <summary>
        /// Waits up to <see cref="DeviceOperationGateTimeout"/> for the device operation gate.
        /// Returns false when the timeout elapses (another operation holds the gate) so the
        /// caller can report "有其它设备操作在进行" instead of blocking silently.
        /// </summary>
        internal static Task<bool> TryAcquireDeviceOperationGateAsync(CancellationToken ct = default)
            => DeviceOperationGateAccess.TryAcquireAsync(DeviceOperationGate, DeviceOperationGateTimeout, ct);
    }
}