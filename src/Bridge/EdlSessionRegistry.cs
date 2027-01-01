using System;
using OplusEdlTool.Services;

namespace VioletToolBox.Bridge;

/// <summary>
/// Tracks which EDL port already completed the Sahara programmer handshake. A
/// full-package flash can reuse that Firehose session instead of sending the
/// programmer a second time. The registry is intentionally session-scoped: any
/// explicit stop, reset, or failed configure clears it, because the device may
/// have rebooted and the old session is no longer valid.
/// </summary>
internal sealed class EdlSessionRegistry
{
    private readonly object _gate = new();
    private string? _port;

    public void Mark(string port)
    {
        var normalized = (port ?? string.Empty).Trim();
        if (normalized.Length == 0) throw new ArgumentException("port is required", nameof(port));
        lock (_gate) _port = normalized;
    }

    public bool IsActive(string? port)
    {
        var normalized = (port ?? string.Empty).Trim();
        if (normalized.Length == 0) return false;
        lock (_gate) return string.Equals(_port, normalized, StringComparison.OrdinalIgnoreCase);
    }

    public void Clear()
    {
        lock (_gate) _port = null;
        EdlService.ResetNativeTransport();
    }
}
