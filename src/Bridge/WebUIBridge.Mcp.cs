using System;
using System.Threading.Tasks;
using VioletToolBox.Core.Host;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// MCP extension of WebUIBridge (partial): MCP event sink + tool warmup.
    /// Reuses the existing bridge implementation (InvokeBridgeAsync) so the same logic serves both WebView and MCP.
    /// </summary>
    public partial class WebUIBridge
    {
        /// <summary>
        /// MCP event sink. Once set, all bridge-layer PushEvents (log / progress / done, etc.)
        /// go through this callback instead; the MCP host forwards them as log notifications into the event buffer. Stays null in WebView mode.
        /// </summary>
        internal Action<string, object?>? McpEventSink { get; set; }

        /// <summary>Tool catalog warmup in MCP headless mode (equivalent to ProbeToolsAsync in WebView mode).</summary>
        internal void WarmToolsForMcp()
        {
            var probe = ProbeToolsAsync();
            _ = probe.ContinueWith(task =>
            {
                if (task.Exception is null) return;
                var error = task.Exception.GetBaseException();
                CrashLog.Write("mcp-warmup", error);
                Console.Error.WriteLine($"[mcp] tool warmup failed: {error.Message}");
            }, TaskScheduler.Default);
        }
    }
}
