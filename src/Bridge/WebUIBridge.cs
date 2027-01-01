using System;
using System.Collections.Concurrent;
using System.Text.Json;
using VioletToolBox.Core.Host;
using VioletToolBox.Core.Platform;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Message bridge shared by every desktop shell. The shell owns the window, the web view and
    /// the native dialogs; this class owns the route table, the device work and the long-running
    /// workflows, and reaches the page only through <see cref="IWebUIHost"/>.
    /// </summary>
    public sealed partial class WebUIBridge
    {
        private readonly IWebUIHost _host;

        /// <summary>
        /// Short-TTL cache for resolved tool paths. A tool's on-disk location does not change
        /// during a session except through the provisioner install flow, which invalidates the
        /// cache explicitly; the TTL keeps a newly dropped binary visible without re-probing on
        /// every status poll.
        /// </summary>
        private readonly ConcurrentDictionary<string, CachedToolResolution> _toolResolutionCache =
            new(StringComparer.Ordinal);

        private static readonly TimeSpan ToolResolutionCacheTtl = TimeSpan.FromSeconds(3);

        public WebUIBridge(IWebUIHost host)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _adbExe = ToolResolver.Resolve(ToolNames.Adb).FullPath ?? ToolResolver.ExpectedPath(ToolNames.Adb);

            // Warm the tool catalog off the shell thread; a missing Tools folder only means the
            // user has to supply the proprietary binaries, and FindToolsDir records the reason.
            _ = ProbeToolsAsync();
        }

        /// <summary>Resolves a tool through the bridge-level short-TTL cache.</summary>
        private ToolResolution ResolveCached(string logicalName)
        {
            var now = DateTime.UtcNow;
            if (_toolResolutionCache.TryGetValue(logicalName, out var cached) &&
                now - cached.ResolvedAt < ToolResolutionCacheTtl)
            {
                return cached.Resolution;
            }

            var resolution = ToolResolver.Resolve(logicalName);
            _toolResolutionCache[logicalName] = new CachedToolResolution(resolution, now);
            return resolution;
        }

        /// <summary>Drops every cached path resolution; called after a provisioner install.</summary>
        private void InvalidateToolResolutionCache() => _toolResolutionCache.Clear();

        private readonly record struct CachedToolResolution(ToolResolution Resolution, DateTime ResolvedAt);

        /// <summary>Shell surface used for window state, file dialogs and payload delivery.</summary>
        public IWebUIHost Host => _host;

        private void Post(object payload) => _host.PostJson(JsonSerializer.Serialize(payload));

        // ─────────────────────────── Window state ───────────────────────────

        private object? MinimizeWindow()
        {
            _host.Minimize();
            return null;
        }

        private object? ToggleMaximizeWindow()
        {
            _host.ToggleMaximize();
            return null;
        }

        private object? CloseWindow()
        {
            _host.CloseWindow();
            return null;
        }

        // ─────────────────────────── File dialogs ───────────────────────────

        private object? PickFile(JsonElement args)
        {
            var title = args.GetProperty("title").GetString() ?? "选择文件";
            var filter = args.GetProperty("filter").GetString() ?? "所有文件 (*.*)|*.*";
            var path = _host.PickOpenFile(title, filter);
            return path is null ? null : new { path };
        }

        private object? PickFiles(JsonElement args)
        {
            var title = args.GetProperty("title").GetString() ?? "选择文件";
            var filter = args.GetProperty("filter").GetString() ?? "所有文件 (*.*)|*.*";
            var paths = _host.PickOpenFiles(title, filter);
            return paths is null ? null : new { paths };
        }

        private object? PickFolder(JsonElement args)
        {
            var title = args.GetProperty("title").GetString() ?? "选择文件夹";
            var path = _host.PickFolder(title);
            return path is null ? null : new { path };
        }
    }
}