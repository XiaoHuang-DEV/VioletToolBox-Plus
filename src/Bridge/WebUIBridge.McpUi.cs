using System.Linq;
using WpfApp1.MCP;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Read-only MCP catalog bridge: exposes the backend tool registry to the
    /// WebUI so the frontend renders destructive flags from the source of truth
    /// instead of maintaining a hand-copied list.
    /// </summary>
    public partial class WebUIBridge
    {
        /// <summary>
        /// Returns the registered tool catalog. Read-only: does not connect to
        /// or touch any device.
        /// </summary>
        private object McpListTools()
        {
            var tools = ToolCatalogView.Build();
            return new
            {
                tools = tools
                    .Select(e => new { name = e.Name, destructive = e.Destructive, confirm = e.Confirm })
                    .ToArray(),
                count = tools.Count,
                destructiveCount = tools.Count(e => e.Destructive)
            };
        }
    }
}
