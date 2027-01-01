using System;
using System.Diagnostics;

namespace VioletToolBox.Bridge;

/// <summary>
/// Best-effort dispatch for bridge events. A listener that throws must never
/// crash a background long task, so failures are recorded here and not rethrown.
/// </summary>
internal static class EventPushSafe
{
    /// <summary>
    /// Invokes <paramref name="push"/>. Any exception is recorded through the
    /// bridge debug trace and swallowed; <paramref name="recordFailure"/> lets
    /// tests observe the captured exception without constructing a WPF window.
    /// </summary>
    internal static void Invoke(Action push, Action<Exception>? recordFailure = null)
    {
        try
        {
            push();
        }
        catch (Exception ex)
        {
            recordFailure?.Invoke(ex);
            Debug.WriteLine($"[bridge] event push failed: {ex}");
        }
    }
}
