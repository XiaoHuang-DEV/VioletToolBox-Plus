using System;
using System.Text.Json;
using System.Threading.Tasks;

using VioletToolBox.Bridge;

namespace WpfApp1.MCP;

/// <summary>
/// Testable bridge-invocation pipeline shared by the stdio host and the test
/// suite. The chain is: consent gate → schema-driven argument filtering →
/// bridge delegate. The host supplies the real <see cref="WebUIWindow"/> bridge;
/// tests supply a fake delegate so the filtering contract can be exercised
/// without starting the MCP transport.
/// </summary>
internal static class McpInvocation
{
    /// <summary>Bridge method contract mirroring <see cref="WebUIWindow.InvokeBridgeAsync"/>.</summary>
    public delegate Task<object?> BridgeInvoke(string method, JsonElement args);

    /// <summary>
    /// Runs one filtered bridge call. Returns a rejected-consent envelope when the
    /// disclaimer record is absent; otherwise forwards the filtered arguments to
    /// <paramref name="bridge"/> and wraps a null result in <c>{ ok = true }</c>.
    /// </summary>
    public static async Task<object> InvokeAsync(
        string toolName,
        string bridgeMethod,
        string schemaJson,
        JsonElement arguments,
        BridgeInvoke bridge,
        bool consentAccepted)
    {
        // Defense in depth: the stdio host already refuses to start without
        // consent, but a long-lived process must not outlive a revoked record.
        if (!consentAccepted)
        {
            return new
            {
                ok = false,
                error = "免责声明尚未同意，工具调用已拒绝，请先启动图形界面并同意免责声明"
            };
        }

        FilteredArguments filtered;
        try
        {
            filtered = McpArgumentFilter.Filter(arguments, schemaJson);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[mcp] tool '{toolName}': argument validation rejected: {ex.Message}");
            return new { ok = false, error = $"参数校验失败：{ex.Message}" };
        }

        if (filtered.DroppedKeys.Count > 0)
        {
            // Diagnostics go to stderr so stdout keeps carrying the JSON-RPC stream.
            Console.Error.WriteLine(
                $"[mcp] tool '{toolName}': dropped undeclared argument key(s): " +
                string.Join(", ", filtered.DroppedKeys));
        }

        object? result;
        try
        {
            result = await bridge(bridgeMethod, filtered.Arguments);
        }
        catch (Exception ex)
        {
            // Keep the protocol call successful and surface a sanitized envelope:
            // the MCP framework otherwise replaces the message with a generic
            // "An error occurred invoking ..." and the caller cannot act on it.
            Console.Error.WriteLine($"[mcp] tool '{toolName}' failed: {ex}");
            return new { ok = false, error = BridgeErrorText.Sanitize(ex.Message) };
        }
        return result ?? new { ok = true };
    }
}
