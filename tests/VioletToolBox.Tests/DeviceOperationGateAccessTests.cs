using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Bounded gate acquisition coverage: a free semaphore acquires immediately; a held
/// semaphore times out and returns false instead of blocking indefinitely, so the bridge
/// can report "有其它设备操作在进行" explicitly.
/// </summary>
public sealed class DeviceOperationGateAccessTests
{
    [Fact]
    public async Task FreeGateAcquiresImmediately()
    {
        using var gate = new SemaphoreSlim(1, 1);
        Assert.True(await DeviceOperationGateAccess.TryAcquireAsync(gate, TimeSpan.FromSeconds(2)));
        gate.Release();
    }

    [Fact]
    public async Task HeldGateTimesOutWithoutBlocking()
    {
        using var gate = new SemaphoreSlim(1, 1);
        gate.Wait(); // another operation holds the gate
        Assert.False(await DeviceOperationGateAccess.TryAcquireAsync(gate, TimeSpan.FromMilliseconds(50)));
        gate.Release();
    }
}
