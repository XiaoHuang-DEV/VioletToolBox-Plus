using System;
using System.Text.Json;

namespace WpfApp1.MCP
{
    /// <summary>
    /// Pre-deserialization validation for incoming JSON-RPC requests. The SDK binds the
    /// <c>tools/call</c> tool name as a required string; a missing name otherwise fails the
    /// generated JSON contract and surfaces as a generic internal error (-32603). Detecting it
    /// here lets the host return an invalid-params error (-32602) instead.
    /// </summary>
    internal static class McpRequestGuard
    {
        /// <summary>Error message for a tools/call request without the required tool name.</summary>
        public const string MissingToolNameMessage = "缺少 tools/call 必需参数 name";

        private const string ToolsCallMethod = "tools/call";

        /// <summary>
        /// True when the request is a <c>tools/call</c> whose <c>name</c> is absent, not a
        /// string, or whitespace. Other methods and malformed param shapes are left to the
        /// SDK's regular validation pipeline.
        /// </summary>
        public static bool IsToolCallWithoutName(string? method, JsonElement? @params)
        {
            if (!string.Equals(method, ToolsCallMethod, StringComparison.Ordinal)) return false;
            if (@params is not { } parameters || parameters.ValueKind != JsonValueKind.Object) return true;
            if (!parameters.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String) return true;
            return string.IsNullOrWhiteSpace(name.GetString());
        }
    }
}
