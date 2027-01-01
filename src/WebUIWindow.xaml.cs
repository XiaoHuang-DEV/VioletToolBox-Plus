using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using VioletToolBox.Bridge;
using VioletToolBox.Core;
using VioletToolBox.Core.Host;

namespace WpfApp1
{
    /// <summary>
    /// WPF shell window: hosts the HeroUI v3 React UI rendered by WebView2.
    /// All native capabilities (device detection / reboot / file dialogs / EDL Firehose) are exposed to the frontend through the message bridge.
    /// </summary>
    public partial class WebUIWindow : Window, IWebUIHost
    {
        private const string HostName = "app.violet";

        private readonly WebUIBridge _bridge;
        private string _webRoot;

        /// <summary>Bridge used by the MCP stdio host, which runs without a page.</summary>
        internal WebUIBridge Bridge => _bridge;

        private Task<CoreWebView2Environment>? _envTask;
        private static Task<CoreWebView2Environment>? _sharedEnvTask;
        private bool _roundedRegionScheduled;
        private int _processFailReloadCount;

        private static Task<CoreWebView2Environment> EnsureEnvironmentTask()
        {
            if (_sharedEnvTask is null)
            {
                _sharedEnvTask = CoreWebView2Environment.CreateAsync(
                    null, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "WebView2Cache"));
                _ = _sharedEnvTask.ContinueWith(
                    t => _ = t.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted,
                    TaskScheduler.Default);
            }
            return _sharedEnvTask;
        }

        /// <summary>
        /// Starts WebView2 environment creation while the consent window is still open,
        /// so the shell does not pay that cost after the user accepts.
        /// </summary>
        internal static void StartEnvironmentPrewarm()
        {
            _ = EnsureEnvironmentTask();
        }

        private async Task<CoreWebView2Environment> GetEnvironmentAsync()
        {
            var task = _envTask ?? EnsureEnvironmentTask();
            try
            {
                return await task;
            }
            catch
            {
                // A failed warm-up must not poison the actual startup; retry once.
                _sharedEnvTask = null;
                _envTask = EnsureEnvironmentTask();
                return await _envTask;
            }
        }

        public WebUIWindow()
        {
            InitializeComponent();
            _webRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "WebUIDist");
            _bridge = new WebUIBridge(this);
            RestoreWindowPlacement();
            SourceInitialized += (_, _) =>
            {
                InstallWindowHitTestHook();
                ApplyRoundedCorners();
            };
            SizeChanged += (_, _) => ScheduleRoundedRegion();
            StateChanged += (_, _) => ScheduleRoundedRegion();
            DpiChanged += (_, _) => ScheduleRoundedRegion();
            ContentRendered += (_, _) => ScheduleRoundedRegion();
            Closing += (_, _) =>
            {
                SaveWindowPlacement();
                _bridge.ShutdownRuntime();
            };
            // Startup speed: create/reuse the WebView2 environment in parallel before the window shows; await it after Loaded.
            _envTask = EnsureEnvironmentTask();
            Loaded += async (_, _) =>
            {
                await InitWebViewAsync();
                ScheduleRoundedRegion();
            };
        }

        private const int WmNcHitTest = 0x0084;
        private const int HtLeft = 10;
        private const int HtRight = 11;
        private const int HtTop = 12;
        private const int HtTopLeft = 13;
        private const int HtTopRight = 14;
        private const int HtBottom = 15;
        private const int HtBottomLeft = 16;
        private const int HtBottomRight = 17;
        private const int ResizeBorderDip = 6;

        // Windows 11 DWM rounds top-level windows with hardware anti-aliasing and
        // clips child HWND surfaces as part of the composited window. Prefer DWM
        // and only fall back to an explicit GDI region on systems where the corner
        // preference attribute is unsupported.
        private const int DwmwaWindowCornerPreference = 33;
        private const int DwmwaBorderColor = 34;
        private const int DwmwcpRound = 2;
        private const int DwmwcpDoNotRound = 1;
        private const int DwmColorNone = unchecked((int)0xFFFFFFFE);
        private const int CornerRadiusDip = 20;
        private const int DwmCornerRadiusDip = 8;
        private bool _useDwmRounding;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private delegate bool EnumChildProc(IntPtr hwnd, IntPtr param);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr parent, EnumChildProc callback, IntPtr param);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int size);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        private void ApplyRoundedCorners()
        {
            try
            {
                var handle = new WindowInteropHelper(this).Handle;
                if (handle == IntPtr.Zero) return;
                // Windows 11 composites anti-aliased rounded corners through DWM.
                // Prefer that path and only fall back to a hard native region on
                // systems where DWM rejects the corner preference.
                var preference = DwmwcpRound;
                _useDwmRounding = DwmSetWindowAttribute(
                    handle, DwmwaWindowCornerPreference, ref preference, sizeof(int)) == 0;
                var borderColor = DwmColorNone;
                _ = DwmSetWindowAttribute(handle, DwmwaBorderColor, ref borderColor, sizeof(int));
                if (_useDwmRounding)
                {
                    _ = SetWindowRgn(handle, IntPtr.Zero, true);
                    ApplyChildRoundedRegions(0);
                }
            }
            catch
            {
                _useDwmRounding = false;
                // Corner rounding is cosmetic; never block startup on it.
            }
            ApplyRoundedRegion();
        }

        private void UpdateWindowBorderForState()
        {
            if (WindowBorder == null) return;
            var maximized = WindowState == WindowState.Maximized;
            var radius = _useDwmRounding ? DwmCornerRadiusDip : CornerRadiusDip;
            WindowBorder.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(radius - 1);
            WindowBorder.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);
        }

        private void ScheduleRoundedRegion()
        {
            if (_roundedRegionScheduled) return;
            _roundedRegionScheduled = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                _roundedRegionScheduled = false;
                ApplyRoundedRegion();
            }));
        }

        private void ApplyRoundedRegion()
        {
            try
            {
                UpdateWindowBorderForState();
                var handle = new WindowInteropHelper(this).Handle;
                if (handle == IntPtr.Zero) return;

                if (_useDwmRounding)
                {
                    var preference = WindowState == WindowState.Maximized ? DwmwcpDoNotRound : DwmwcpRound;
                    _ = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref preference, sizeof(int));
                    return;
                }

                // Maximized windows already have their corners outside the work area;
                // applying a region there would cut content along the screen edge.
                if (WindowState == WindowState.Maximized)
                {
                    _ = SetWindowRgn(handle, IntPtr.Zero, true);
                    ApplyChildRoundedRegions(0);
                    return;
                }

                var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
                var radius = Math.Max(10, (int)Math.Round(CornerRadiusDip * scale));
                if (!GetWindowRect(handle, out var rect)) return;

                var width = rect.Right - rect.Left;
                var height = rect.Bottom - rect.Top;
                if (width <= 0 || height <= 0) return;

                var region = CreateRoundRectRgn(0, 0, width + 1, height + 1, radius * 2, radius * 2);
                if (region == IntPtr.Zero) return;
                if (SetWindowRgn(handle, region, true) == 0)
                    DeleteObject(region);

                // The WebView2 HWND is inset by one DIP for the shell border; keep
                // its clip one DIP inside the native region so the edge stays visible.
                var inset = Math.Max(1, (int)Math.Round(scale));
                ApplyChildRoundedRegions(Math.Max(0, radius - inset));
            }
            catch
            {
                // A failed clip leaves a square but usable window.
            }
        }

        private void ApplyChildRoundedRegions(int radius)
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;

            EnumChildWindows(handle, (child, _) =>
            {
                if (!IsWindowVisible(child)) return true;
                var className = new StringBuilder(128);
                _ = GetClassName(child, className, className.Capacity);
                var name = className.ToString();
                if (!name.StartsWith("Chrome_", StringComparison.OrdinalIgnoreCase) &&
                    !name.Equals("Intermediate D3D Window", StringComparison.OrdinalIgnoreCase))
                    return true;

                if (!GetClientRect(child, out var rect)) return true;
                var width = rect.Right - rect.Left;
                var height = rect.Bottom - rect.Top;
                if (width <= 0 || height <= 0) return true;

                if (radius <= 0)
                {
                    _ = SetWindowRgn(child, IntPtr.Zero, true);
                    return true;
                }

                var region = CreateRoundRectRgn(0, 0, width + 1, height + 1, radius * 2, radius * 2);
                if (region == IntPtr.Zero) return true;
                if (SetWindowRgn(child, region, true) == 0)
                    DeleteObject(region);
                return true;
            }, IntPtr.Zero);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out NativePoint point);

        private void InstallWindowHitTestHook()
        {
            var source = (HwndSource?)PresentationSource.FromVisual(this);
            source?.AddHook(WndProc);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WmNcHitTest) return IntPtr.Zero;

            if (!GetCursorPos(out var screenPoint)) return IntPtr.Zero;
            var clientPoint = PointFromScreen(new System.Windows.Point(screenPoint.X, screenPoint.Y));
            var x = clientPoint.X;
            var y = clientPoint.Y;
            var width = ActualWidth;
            var height = ActualHeight;

            if (WindowState != WindowState.Maximized)
            {
                var left = x >= 0 && x < ResizeBorderDip;
                var right = x <= width && x >= width - ResizeBorderDip;
                var top = y >= 0 && y < ResizeBorderDip;
                var bottom = y <= height && y >= height - ResizeBorderDip;

                int hit = 0;
                if (top && left) hit = HtTopLeft;
                else if (top && right) hit = HtTopRight;
                else if (bottom && left) hit = HtBottomLeft;
                else if (bottom && right) hit = HtBottomRight;
                else if (left) hit = HtLeft;
                else if (right) hit = HtRight;
                else if (top) hit = HtTop;
                else if (bottom) hit = HtBottom;

                if (hit != 0)
                {
                    handled = true;
                    return new IntPtr(hit);
                }
            }

            return IntPtr.Zero;
        }

        private static string WindowPlacementPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VioletToolBox", "window.json");

        private void RestoreWindowPlacement()
        {
            try
            {
                if (!File.Exists(WindowPlacementPath)) return;
                using var doc = JsonDocument.Parse(File.ReadAllText(WindowPlacementPath));
                var root = doc.RootElement;
                var width = root.TryGetProperty("width", out var w) ? w.GetDouble() : 0;
                var height = root.TryGetProperty("height", out var h) ? h.GetDouble() : 0;
                if (width >= MinWidth && height >= MinHeight)
                {
                    Width = width;
                    Height = height;
                }
                if (root.TryGetProperty("left", out var l) && root.TryGetProperty("top", out var t))
                {
                    var left = l.GetDouble();
                    var top = t.GetDouble();
                    var virtualScreen = new Rect(
                        SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                        SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
                    if (virtualScreen.Contains(new System.Windows.Point(left, top)))
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual;
                        Left = left;
                        Top = top;
                    }
                }
                if (root.TryGetProperty("maximized", out var m) && m.GetBoolean())
                    WindowState = WindowState.Maximized;
            }
            catch
            {
                // Invalid or stale placement data: fall back to defaults.
            }
        }

        private void SaveWindowPlacement()
        {
            try
            {
                var directory = Path.GetDirectoryName(WindowPlacementPath)!;
                Directory.CreateDirectory(directory);
                var restoreBounds = WindowState == WindowState.Normal
                    ? new Rect(Left, Top, ActualWidth, ActualHeight)
                    : RestoreBounds;
                var json = JsonSerializer.Serialize(new
                {
                    width = restoreBounds.Width,
                    height = restoreBounds.Height,
                    left = restoreBounds.Left,
                    top = restoreBounds.Top,
                    maximized = WindowState == WindowState.Maximized
                });
                File.WriteAllText(WindowPlacementPath, json);
            }
            catch
            {
                // Window placement persistence must never block shutdown.
            }
        }

        private async Task InitWebViewAsync()
        {
            try
            {
                // Reuses the environment task warmed up during the consent gate (or in the constructor).
                var env = await GetEnvironmentAsync();
                await WebView.EnsureCoreWebView2Async(env);
                ScheduleRoundedRegion();
                WebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
                WebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                WebView.CoreWebView2.Settings.IsZoomControlEnabled = false;
                WebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                // Let the page's `.win-drag` regions act as a native caption. Without this,
                // WebView2 reports the whole surface as client area and the shell cannot move.
                WebView.CoreWebView2.Settings.IsNonClientRegionSupportEnabled = true;
                ConfigureWebViewSecurity();

                // Stability: auto-reload when the WebView2 renderer crashes (capped at 2 to prevent loops) to avoid a blank window
                WebView.CoreWebView2.ProcessFailed += (_, e) =>
                {
                    var isRenderer = (e.ProcessFailedKind & CoreWebView2ProcessFailedKind.RenderProcessExited) != 0
                        || e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive;
                    if (!isRenderer || _processFailReloadCount >= 2) return;
                    _processFailReloadCount++;
                    CrashLog.Write("WebView2", new InvalidOperationException($"界面渲染异常({e.ProcessFailedKind})，自动重载第 {_processFailReloadCount} 次"));
                    Dispatcher.BeginInvoke(() =>
                    {
                        try { WebView.CoreWebView2?.Reload(); } catch { }
                    });
                };

                if (Directory.Exists(_webRoot))
                {
                    WebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                        HostName, _webRoot, CoreWebView2HostResourceAccessKind.DenyCors);

                    // Build asset names change on every build, so the page can load
                    // immediately and stale cache cleanup runs after first paint.
                    WebView.CoreWebView2.NavigationCompleted += (_, _) => ScheduleRoundedRegion();

                    var startPage = "";
                    var args = Environment.GetCommandLineArgs();
                    for (int i = 0; i < args.Length; i++)
                    {
                        if (args[i].StartsWith("--page=", StringComparison.OrdinalIgnoreCase))
                        {
                            startPage = args[i].Substring("--page=".Length).Trim();
                            break;
                        }
                    }
                    WebView.CoreWebView2.Navigate($"https://{HostName}/index.html#/{startPage}");
                    _ = ClearBrowsingDataIfStaleAsync(1200);
                    ScheduleRoundedRegion();
                }
                else
                {
                    // Frontend artifacts missing: load the built-in error page
                    WebView.CoreWebView2.NavigateToString(
                        "<html><body style='font-family:sans-serif;padding:40px;'><h2>界面资源缺失</h2><p>请重新安装应用程序或联系维护者</p></body></html>");
                }
            }
            catch (Exception ex)
            {
                CrashLog.Write("WebView2初始化", ex);
                // Stability: show an error page instead of a blank window when initialization fails
                try
                {
                    WebView.CoreWebView2?.NavigateToString(
                        "<html><body style='font-family:sans-serif;padding:40px;'><h2>WebView2 运行时初始化失败</h2><p>" +
                        System.Net.WebUtility.HtmlEncode(ex.Message) +
                        "</p><p>请确认已安装 Microsoft Edge WebView2 Runtime</p></body></html>");
                }
                catch { }
            }
        }

        /// <summary>Decide whether to clear the cache based on the index.html build fingerprint (changed fingerprint = new build)</summary>
        private async Task ClearBrowsingDataIfStaleAsync(int delayMs = 0)
        {
            try
            {
                if (delayMs > 0) await Task.Delay(delayMs);
                var indexPath = Path.Combine(_webRoot, "index.html");
                var stampFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "VioletToolBox", "webui_index_fingerprint.txt");
                var fingerprint = "";
                if (File.Exists(indexPath))
                {
                    // Take the build asset names referenced in index.html as the fingerprint
                    var html = File.ReadAllText(indexPath);
                    foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(html, @"(?:(?:index|frontend)-[A-Za-z0-9_-]+\.(?:js|css))"))
                    {
                        fingerprint += m.Groups[0].Value + ";";
                    }
                }
                var last = File.Exists(stampFile) ? File.ReadAllText(stampFile).Trim() : "";
                if (!string.IsNullOrEmpty(fingerprint) && fingerprint != last)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(stampFile) ?? Path.GetTempPath());
                    File.WriteAllText(stampFile, fingerprint);
                    await WebView.CoreWebView2.Profile.ClearBrowsingDataAsync(
                        CoreWebView2BrowsingDataKinds.CacheStorage |
                        CoreWebView2BrowsingDataKinds.DiskCache);
                }
            }
            catch { /* Fingerprint/cache-clear failure must not affect startup*/ }
        }

        // ─────────────────────────── Message bridge ───────────────────────────

        private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (!IsTrustedOrigin(e.Source))
            {
                Debug.WriteLine($"[bridge] rejected message from untrusted origin: {e.Source}");
                return;
            }

            try
            {
                var msg = JsonSerializer.Deserialize<JsonElement>(e.WebMessageAsJson);
                var method = msg.GetProperty("method").GetString() ?? "";
                var id = msg.GetProperty("id").GetInt32();
                var args = msg.TryGetProperty("args", out var a) ? a : default;
                _ = HandleAsync(method, args, id);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[bridge] parse error: {ex}");
            }
        }

        private async Task HandleAsync(string method, JsonElement args, int id)
        {
            try
            {
                var result = await _bridge.InvokeBridgeAsync(method, args);
                Post(new { id, ok = true, data = result });
            }
            catch (Exception ex)
            {
                Post(new { id, ok = false, error = BridgeErrorText.Sanitize(ex.Message) });
            }
        }

        private void Post(object payload)
        {
            var json = JsonSerializer.Serialize(payload);
            WebView.CoreWebView2?.PostWebMessageAsJson(json);
        }

        // ─────────────────────────── IWebUIHost ───────────────────────────

        string IWebUIHost.WebRoot => _webRoot;

        void IWebUIHost.PostJson(string json) => WebView.CoreWebView2?.PostWebMessageAsJson(json);

        bool IWebUIHost.TryInvokeOnUiThread(Action action)
        {
            var dispatcher = WebView?.Dispatcher;
            if (dispatcher is null) return false;
            if (dispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                dispatcher.Invoke(action);
            }
            return true;
        }

        void IWebUIHost.Minimize() => WindowState = WindowState.Minimized;

        void IWebUIHost.ToggleMaximize() =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        void IWebUIHost.CloseWindow() => Close();

        string? IWebUIHost.PickOpenFile(string title, string filter)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter, Multiselect = false };
            return dlg.ShowDialog(this) == true ? dlg.FileName : null;
        }

        string[]? IWebUIHost.PickOpenFiles(string title, string filter)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter, Multiselect = true };
            return dlg.ShowDialog(this) == true ? dlg.FileNames : null;
        }

        string? IWebUIHost.PickFolder(string title)
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = title, UseDescriptionForTitle = true };
            return dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dlg.SelectedPath : null;
        }

        string? IWebUIHost.PickSaveFile(string title, string filter, string fileName)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog { Title = title, Filter = filter, FileName = fileName };
            return dlg.ShowDialog(this) == true ? dlg.FileName : null;
        }
    }
}
