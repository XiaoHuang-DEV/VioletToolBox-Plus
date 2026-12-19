using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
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
using OplusEdlTool.Services;
using VioletToolBox.Core;

namespace WpfApp1
{
    /// <summary>
    /// WPF shell window: hosts the HeroUI v3 React UI rendered by WebView2.
    /// All native capabilities (device detection / reboot / file dialogs / EDL Firehose) are exposed to the frontend through the message bridge.
    /// </summary>
    public partial class WebUIWindow : Window
    {
        private const string HostName = "app.violet";

        private static readonly JsonSerializerOptions DeviceInfoJsonOptions = new() { WriteIndented = true };
        private static readonly Regex PropLineRegex = new(@"\[(?<key>[^\]]+)\]:\s*\[(?<value>.*)\]", RegexOptions.Compiled);
        private static readonly Regex MemTotalRegex = new(@"MemTotal:\s*(\d+)", RegexOptions.Compiled);
        private static readonly Regex MemAvailableRegex = new(@"MemAvailable:\s*(\d+)", RegexOptions.Compiled);
        private static readonly Regex BatteryTempRegex = new(@"temperature:\s*(\d+)", RegexOptions.Compiled);
        private static readonly Regex BatteryLevelRegex = new(@"level:\s*(\d+)", RegexOptions.Compiled);
        private static readonly Regex CpuHardwareRegex = new(@"Hardware\s*:\s*(.+)", RegexOptions.Compiled);
        private static readonly Regex CpuModelRegex = new(@"model name\s*:\s*(.+)", RegexOptions.Compiled);
        private static readonly Regex SnapdragonRegex = new(@"sm\d+", RegexOptions.Compiled);

        private string _webRoot;
        private string _adbExe;
        private string? _toolsDir;
        private string? _toolsDirHint;
        private Task<CoreWebView2Environment>? _envTask;
        private static Task<CoreWebView2Environment>? _sharedEnvTask;
        private bool _roundedRegionScheduled;
        private int _processFailReloadCount;
        private bool _runtimeShutdownStarted;
        private static readonly ConcurrentDictionary<int, Process> RunningProcesses = new();

        internal static void KillTrackedProcesses()
        {
            foreach (var entry in RunningProcesses)
            {
                try
                {
                    if (!entry.Value.HasExited)
                        entry.Value.Kill(entireProcessTree: true);
                }
                catch
                {
                    // The process may have exited between enumeration and the kill call.
                }
                finally
                {
                    RunningProcesses.TryRemove(entry.Key, out _);
                }
            }
        }

        internal void ShutdownRuntime()
        {
            if (_runtimeShutdownStarted) return;
            _runtimeShutdownStarted = true;

            foreach (var cts in new[]
                     {
                         _edlCts, _basicCts.Current, _vfCts.Current, _payloadCts, _moduleCts.Current,
                         _ougaCts, _transferCts, _repairCts, _downgradeCts
                     })
            {
                try { cts?.Cancel(); } catch { }
            }

            // Best-effort: give detached bodies a short window to wrap up; shutdown
            // must not wait on them past the timeout.
            try
            {
                LongTaskCancelHelper.WaitForActiveDetachedTasksAsync(TimeSpan.FromSeconds(3))
                    .GetAwaiter().GetResult();
            }
            catch { }

            KillTrackedProcesses();
            ProcessRunner.KillAll();
            DownloadPause();
        }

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
            _adbExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "platform-tools", "adb.exe");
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
                ShutdownRuntime();
            };
            // Warm up the tool catalog cache (background; does not contend with the UI)
            _ = ProbeToolsAsync();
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

        /// <summary>Persist crash/init exceptions to a log (%LocalAppData%\VioletToolBox\crash.log); failure must not block the main flow.</summary>
        private static void LogCrash(string source, Exception ex)
        {
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VioletToolBox");
                Directory.CreateDirectory(dir);
                File.AppendAllText(
                    Path.Combine(dir, "crash.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex}\n");
            }
            catch
            {
                // A log write failure must not block the main flow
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
                    LogCrash("WebView2", new InvalidOperationException($"界面渲染异常({e.ProcessFailedKind})，自动重载第 {_processFailReloadCount} 次"));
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
                LogCrash("WebView2初始化", ex);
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

        private async Task ProbeToolsAsync()
        {
            // Warm up the tool catalog cache (for EDL). A missing Tools folder only
            // means the user has to supply the proprietary binaries; FindToolsDir
            // records the reason so the first EDL call reports it verbatim.
            await Task.Run(() =>
            {
                try { FindToolsDir(); }
                catch { }
            });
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

        /// <summary>
        /// Core message bridge dispatch: run the bridge implementation by method name and return the result (shared by WebView and MCP).
        /// Long tasks keep the "return immediately + PushEvent progress" semantics; exceptions propagate upward for the caller to handle.
        /// </summary>
        internal async Task<object?> InvokeBridgeAsync(string method, JsonElement args)
        {
            object? result = method switch
            {
                    "shell.minimize" => Minimize(),
                    "shell.maximize" => ToggleMaximize(),
                    "shell.close" => CloseWindow(),
                    "device.refresh" => await RefreshDeviceAsync(),
                    "device.reboot" => await RebootAsync(args),
                    "device.list" => await DeviceListAsync(),
                    "device.select" => await DeviceSelectImpl(args),
                    "device.extraReboot" => await DeviceExtraRebootAsync(args),
                    "device.switchSlot" => await DeviceSwitchSlotAsync(args),
                    "device.wirelessConnect" => await DeviceWirelessConnectAsync(args),
                    "device.saveInfo" => await DeviceSaveInfoAsync(),
                    "notice.fetch" => await NoticeFetchAsync(),
                    "file.pick" => PickFile(args),
                    "file.pickMany" => PickFiles(args),
                    "folder.pick" => PickFolder(args),
                    "cmd.exec" => await ExecAsync(args),
                    // ── Basic flashing (ADB root maintenance / read-back / GPT backup / Xiaomi flash) ──
                    "basic.adbExec" => await BasicAdbExec(args),
                    "basic.fixAdb" => await BasicFixAdb(),
                    "basic.switchMtp" => await BasicSwitchMtp(args),
                    "basic.forceUsbSettings" => await BasicForceUsbSettings(args),
                    "basic.readDdr" => await BasicReadDdr(),
                    "basic.readPartition" => await BasicReadPartition(args),
                    "basic.backupGpt" => await BasicBackupGpt(args),
                    "basic.xiaomiFlash" => BasicXiaomiFlash(args),
                    "basic.stop" => BasicStop(),
                    "basic.enableDiagPort" => await BasicEnableDiagPort(args),
                    "edl.detect" => await DetectEdlPortAsync(),
                    "edl.enterFirehose" => await EnterFirehoseAsync(args),
                    "edl.cloudLoaders" => await EdlCloudLoadersAsync(),
                    "edl.cloudDownload" => await EdlCloudDownloadAsync(args),
                    "edl.parseXml" => ParseRawProgramXml(args),
                    // ── General basics ──
                    "tool.paths" => GetToolPaths(),
                    "shell.openExternal" => OpenExternal(args),
                    "shell.openCmd" => await OpenCmdConsoleAsync(),
                    "shell.openDeviceManager" => OpenDeviceManager(),
                    // ── ROM zone ──
                    "rom.series" => await RomCatalogAsync(args, "series", includeBrand: true, includeSeries: false),
                    "rom.devices" => await RomCatalogAsync(args, "devices", includeBrand: true, includeSeries: true),
                    "rom.versions" => await RomVersionsAsync(args),
                    "rom.downloadLink" => await RomDownloadLinkAsync(args),
                    "rom.lenovoQuery" => await RomLenovoQueryImpl(args),
                    "rom.launchDownloader" => RomLaunchDownloaderImpl(args),
                    "rom.repairNetwork" => await RomRepairNetworkImpl(args),
                    "rom.lenovoPresets" => RomLenovoPresetsImpl(),
                    "rom.extractPartition" => await RomExtractPartitionImpl(args),
                    "rom.extractCancel" => RomExtractCancelImpl(),
                    // ── Offline patch directory ──
                    "repair.catalog.series" => await RomCatalogAsync(args, "series", includeBrand: true, includeSeries: false, forceAfterSales: true),
                    "repair.catalog.devices" => await RomCatalogAsync(args, "devices", includeBrand: true, includeSeries: true, forceAfterSales: true),
                    "repair.run" => RepairRunImpl(args),
                    "repair.confirm.resolve" => RepairConfirmResolve(args),
                    "repair.stop" => RepairStop(),
                    // ── Resumable download ──
                    "download.engineStatus" => DownloadEngineStatus(),
                    "download.start" => await DownloadStart(args),
                    "download.pause" => DownloadPause(),
                    // ── Download zone ──
                    "downloadZone.fetchList" => await DownloadZoneFetchListAsync(args),
                    "downloadZone.launchExe" => DownloadZoneLaunchExe(args),
                    // ── Screen mirroring ──
                    "mirror.start" => MirrorStart(args),
                    "mirror.stop" => MirrorStop(args),
                    "mirror.keyEvent" => await MirrorKeyEventImpl(args),
                    "mirror.screenshot" => await MirrorScreenshotImpl(args),
                    "mirror.autoReconnect" => MirrorAutoReconnect(args),
                    "mirror.autoMirror" => MirrorAutoMirror(args),
                    // ── Ouga fastboot flash ──
                    "ouga.detect" => await OugaDetectAsync(),
                    "ouga.loadImageFolder" => OugaLoadImageFolder(args),
                    "ouga.loadAfterSalesFolder" => OugaLoadImageFolder(args),
                    "ouga.unpackPayload" => OugaUnpackPayloadImpl(args),
                    "ouga.extractPartition" => OugaExtractPartitionImpl(args),
                    "ouga.flashStart" => OugaFlashStartImpl(args),
                    "ouga.fixFastbootD" => OugaFixFastbootDImpl(args),
                    "ouga.arbCheck" => await OugaArbCheckImpl(args),
                    "ouga.autoBrick" => OugaAutoBrickImpl(args),
                    "ouga.cancel" => OugaCancel(),
                    // ── Ouga standalone tools ──
                    "tools.superMerge" => await ToolsSuperMergeImpl(args),
                    "tools.ofpExtract" => await ToolsOfpExtractImpl(args),
                    "tools.opsExtract" => await ToolsOpsExtractImpl(args),
                    "tools.ofpSuperMerge" => await ToolsOfpSuperMergeImpl(args),
                    "tools.flashScript" => ToolsFlashScriptImpl(args),
                    // ── Visible flashing ──
                    "vf.detect" => await VfDetectAsync(),
                    "vf.readTable" => await VfReadTableAsync(args),
                    "vf.readPartitions" => await VfReadPartitionsAsync(args),
                    "vf.backupGpt" => await VfBackupGptAsync(args),
                    "vf.writeSelected" => VfWriteSelected(args),
                    "vf.eraseSelected" => VfEraseSelected(args),
                    "vf.parseScript" => VfParseScript(args),
                    "vf.replayScript" => VfReplayScript(args),
                    "vf.backupBatch" => await VfBackupBatchAsync(args),
                    "vf.stop" => VfStop(),
                    "vf.loadRomFolder" => await VfLoadRomFolder(args),
                    "vf.loadRomFile" => await VfLoadRomFileImpl(args),
                    "edl.readTable" => await EdlReadTableAsync(args),
                    "edl.backupPartitions" => await EdlBackupPartitions(args),
                    "edl.flashPreflight" => await Task.Run(() => EdlFlashPreflight(args)),
                    "edl.flashSelected" => await EdlFlashSelected(args),
                    "edl.erasePartitions" => await EdlErasePartitions(args),
                    "edl.flashRom" => await Task.Run(() => EdlFlashRom(args)),
                    "edl.stop" => EdlStop(),
                    "edl.factoryReset" => await EdlFactoryReset(args),
                    "edl.backupGpt" => await EdlBackupGpt(args),
                    "edl.backupModemFingerprint" => await EdlBackupModemFingerprint(args),
                    "edl.forceOem" => await EdlForceOem(args),
                    "edl.formatLun" => await EdlFormatLun(args),
                    "edl.writeGpt" => await EdlWriteGpt(args),
                    "edl.slotRead" => await EdlSlotRead(args),
                    "edl.slotSwitch" => await EdlSlotSwitch(args),
                    "edl.readVersionInfo" => await EdlReadVersionInfo(args),
                    "edl.rebootToEdl" => await EdlRebootToEdl(args),
                    "edl.rebootToRecovery" => await EdlRebootToRecovery(args),
                    "edl.rebootToFastbootd" => await EdlRebootToFastbootd(args),
                    "edl.ocdt.analyze" => EdlOcdtAnalyze(args),
                    "edl.ocdt.generate" => EdlOcdtGenerate(args),
                    "edl.exportLogs" => EdlExportLogs(args),
                    // ── TWRP partition operations (Android generic) ──
                    "twrp.readTable" => await TwrpReadTable(),
                    "twrp.backupPartition" => TwrpBackupPartition(args),
                    "twrp.writePartition" => TwrpWritePartition(args),
                    "twrp.erasePartition" => TwrpErasePartition(args),
                    // ── Downgrade assistant ──
                    "downgrade.run" => DowngradeRun(args),
                    "downgrade.cancel" => DowngradeCancel(),
                    "downgrade.packageMetadata" => await DowngradePackageMetadataImpl(args),
                    // ── Payload offline patch ──
                    "payload.parse" => await PayloadParseImpl(args),
                    "payload.extract" => PayloadExtractImpl(args),
                    "payload.cancel" => PayloadCancelImpl(),
                    // ── Module zone ──
                    "module.hiddenRoot" => ModuleHiddenRootImpl(args),
                    "module.downloadPackage" => ModuleDownloadPackageImpl(args),
                    "module.installDetectApps" => ModuleInstallDetectAppsImpl(args),
                    "module.install" => ModuleInstallImpl(args),
                    "module.cancel" => ModuleCancel(),
                    // ── Offline patch / auto-root / Root manager ──
                    "patch.schemes" => PatchSchemesImpl(),
                    "patch.gkiBuild" => await PatchGkiBuildImpl(args),
                    "patch.planOffline" => PatchPlanOfflineImpl(args),
                    "patch.offlineRun" => PatchOfflineRunImpl(args),
                    "patch.flashPatchedImage" => PatchFlashPatchedImageImpl(args),
                    "patch.autoRootProbe" => await PatchAutoRootProbeImpl(args),
                    "patch.autoRootRun" => PatchAutoRootRunImpl(args),
                    "root.detectManager" => await RootDetectManagerImpl(args),
                    // ── AVB offline analysis / re-sign ──
                    "avb.analyze" => AvbAnalyzeImpl(args),
                    "avb.sign" => AvbSignImpl(args),
                    // ── Backup / transfer / app management ──
                    "contacts.exportVcf" => await ContactsExportVcfImpl(args),
                    "transfer.push" => TransferPushImpl(args),
                    "transfer.pull" => TransferPullImpl(args),
                    "transfer.pushMany" => TransferPushManyImpl(args),
                    "transfer.pullMany" => TransferPullManyImpl(args),
                    "transfer.cancel" => TransferCancelImpl(),
                    "app.installApks" => await AppInstallApksImpl(args),
                    "fs.rootProbe" => await FsRootProbeImpl(args),
                    "fs.list" => await FsListImpl(args),
                    "fs.create" => await FsCreateImpl(args),
                    "fs.delete" => await FsDeleteImpl(args),
                    "fs.preview" => await FsPreviewImpl(args),
                    "app.resolveNames" => await AppResolveNamesImpl(args),
                    "app.rootInstall" => await AppRootInstallImpl(args),
                    "app.freeze" => await AppFreezeImpl(args),
                    "app.unfreeze" => await AppUnfreezeImpl(args),
                    "app.clearData" => await AppClearDataImpl(args),
                    "app.freezeMiuiUpdater" => await AppFreezeMiuiUpdaterImpl(args),
                    "app.restoreMiuiUpdater" => await AppRestoreMiuiUpdaterImpl(args),
                    "mcp.listTools" => McpListTools(),
                    "skill.export" => SkillExport(),
                    _ => throw new InvalidOperationException($"未知方法: {method}")
                };
            return result;
        }

        private async Task HandleAsync(string method, JsonElement args, int id)
        {
            try
            {
                var result = await InvokeBridgeAsync(method, args);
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

        private void PushEvent(string method, object? args = null)
        {
            // MCP mode (no WebView): events go through MCP log/progress notifications to avoid loss
            var sink = McpEventSink;
            if (sink != null)
            {
                try { sink(method, args); } catch { }
                return;
            }
            Post(new { type = "event", method, args });
        }

        private object? Minimize()
        {
            WindowState = WindowState.Minimized;
            return null;
        }

        private object? ToggleMaximize()
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return null;
        }

        private object? CloseWindow()
        {
            Close();
            return null;
        }

        // ─────────────────────────── Device detection / reboot ───────────────────────────

        private static (string? Serial, string Transport) FirstAdbDevice(string adbOut)
        {
            foreach (var line in adbOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var t = line.Trim();
                if (t.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
                var parts = t.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[1] == "device")
                    return (parts[0], "ADB");
            }
            return (null, "");
        }

        private async Task<object> RefreshDeviceAsync()
        {
            if (!File.Exists(_adbExe))
                return new
                {
                    connected = false, connectionType = "", serial = "", deviceName = "",
                    deviceCode = "", androidVersion = "", unlockStatus = "", versionInfo = "", kernelVersion = "",
                    buildDate = "", abPartition = "-", cpuVendor = "", cpuCode = "", cpuName = "", os = "", selinux = "",
                    batteryTemp = 0, batteryLevel = 0, storageUsedPercent = 0.0, storageUsed = "0.00GB", storageTotal = "0GB",
                    memoryUsedPercent = 0.0, memoryUsed = "0.00GB", memoryTotal = "0GB"
                };

            var (serial, _) = FirstAdbDevice((await RunProcessAsync(_adbExe, "devices")).Out);
            if (serial == null)
                return await ProbeFastbootDeviceAsync();

            // The probes below are independent and read-only: run them concurrently so a
            // refresh pays one adb round-trip instead of five sequential ones.
            var propsTask = RunAdbAsync(serial, $"shell getprop");
            var memTask = RunAdbAsync(serial, $"shell cat /proc/meminfo");
            var batTask = RunAdbAsync(serial, $"shell dumpsys battery");
            var dfTask = TolerateAsync(RunAdbAsync(serial, $"shell df /data"));
            var cpuTask = TolerateAsync(RunAdbAsync(serial, $"shell cat /proc/cpuinfo"));

            var props = new Dictionary<string, string>();
            var keys = new[]
            {
                "ro.product.model", "ro.product.device", "ro.build.version.release",
                "ro.build.version.incremental", "ro.build.version.release_or_codename",
                "ro.build.date", "ro.boot.slot_suffix", "ro.hardware", "ro.board.platform",
                "ro.product.cpu.abilist", "ro.boot.selinux", "ro.boot.flash.locked",
                "ro.kernel.version"
            };
            var (allCode, allOut, _) = await propsTask;
            if (allCode == 0)
            {
                foreach (var line in allOut.Split('\n'))
                {
                    var m = PropLineRegex.Match(line);
                    if (m.Success) props[m.Groups["key"].Value] = m.Groups["value"].Value.Trim();
                }
            }
            else
            {
                foreach (var k in keys)
                {
                    var (code, out_, _) = await RunAdbAsync(serial, $"shell getprop {k}");
                    if (code == 0) props[k] = out_.Trim();
                }
            }

            var (memCode, memOut, _) = await memTask;
            double memTotalGb = 0, memFreeGb = 0;
            if (memCode == 0)
            {
                foreach (var line in memOut.Split('\n'))
                {
                    var m = MemTotalRegex.Match(line);
                    if (m.Success) memTotalGb = long.Parse(m.Groups[1].Value) / 1024.0 / 1024.0;
                    m = MemAvailableRegex.Match(line);
                    if (m.Success) memFreeGb = long.Parse(m.Groups[1].Value) / 1024.0 / 1024.0;
                }
            }
            var memUsedPercent = memTotalGb > 0 ? Math.Max(0, (memTotalGb - memFreeGb) / memTotalGb * 100) : 0;

            var (batCode, batOut, _) = await batTask;
            double temp = 0;
            int batteryLevel = 0;
            if (batCode == 0)
            {
                var m = BatteryTempRegex.Match(batOut);
                if (m.Success) temp = int.Parse(m.Groups[1].Value) / 10.0;
                var levelMatch = BatteryLevelRegex.Match(batOut);
                if (levelMatch.Success && int.TryParse(levelMatch.Groups[1].Value, out var parsedLevel))
                    batteryLevel = Math.Clamp(parsedLevel, 0, 100);
            }

            // ── Real storage: adb shell df /data ──
            double storageUsedPercent = 0, storageUsedGb = 0, storageTotalGb = 0;
            try
            {
                var (dfCode, dfOut, _) = await dfTask;
                if (dfCode == 0)
                {
                    foreach (var line in dfOut.Split('\n'))
                    {
                        var t = line.Trim();
                        if (!t.StartsWith("/")) continue;
                        var cols = t.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (cols.Length < 6) continue;
                        // Columns: filesystem size used avail use% mount
                        if (long.TryParse(cols[1], out var blocks1k) && blocks1k > 0 &&
                            long.TryParse(cols[2], out var used1k) &&
                            double.TryParse(cols[4].TrimEnd('%'), out var usePct))
                        {
                            storageTotalGb = blocks1k / 1024.0 / 1024.0;
                            storageUsedGb = used1k / 1024.0 / 1024.0;
                            storageUsedPercent = Math.Clamp(usePct, 0, 100);
                            break;
                        }
                    }
                }
            }
            catch { /* Keep 0 placeholders on parse failure*/ }

            // ── Real CPU: ro.board.platform → cpuCode; /proc/cpuinfo Hardware → cpuName; vendor inferred from platform ──
            var cpuCode = props.GetValueOrDefault("ro.board.platform", "");
            var cpuName = "";
            try
            {
                var (ciCode, ciOut, _) = await cpuTask;
                if (ciCode == 0)
                {
                    var hm = CpuHardwareRegex.Match(ciOut);
                    if (hm.Success) cpuName = hm.Groups[1].Value.Trim();
                    else
                    {
                        var nm = CpuModelRegex.Match(ciOut);
                        if (nm.Success) cpuName = nm.Groups[1].Value.Trim();
                    }
                }
            }
            catch { }
            var cpuVendor = "";
            if (cpuCode.Contains("qcom", StringComparison.OrdinalIgnoreCase) ||
                cpuCode.StartsWith("msm") || SnapdragonRegex.IsMatch(cpuCode))
                cpuVendor = "Qualcomm";
            else if (cpuCode.StartsWith("mt", StringComparison.OrdinalIgnoreCase) ||
                     cpuCode.Contains("mtk", StringComparison.OrdinalIgnoreCase))
                cpuVendor = "MediaTek";

            var kernelVersion = props.GetValueOrDefault("ro.kernel.version", "");
            if (string.IsNullOrWhiteSpace(kernelVersion))
            {
                var (kc, ko, _) = await RunAdbAsync(serial, $"shell uname -r");
                if (kc == 0) kernelVersion = ko.Trim();
            }

            return BuildDevicePayload(new
            {
                serial,
                model = props.GetValueOrDefault("ro.product.model"),
                device = props.GetValueOrDefault("ro.product.device"),
                android = props.GetValueOrDefault("ro.build.version.release"),
                unlock = props.GetValueOrDefault("ro.boot.flash.locked", "") == "1" ? "已锁定" : (props.ContainsKey("ro.boot.flash.locked") ? "已解锁" : ""),
                version = props.GetValueOrDefault("ro.build.version.incremental"),
                kernel = kernelVersion,
                buildDate = props.GetValueOrDefault("ro.build.date", ""),
                abSlot = props.GetValueOrDefault("ro.boot.slot_suffix", ""),
                selinux = props.GetValueOrDefault("ro.boot.selinux", ""),
                temp,
                batteryLevel,
                memTotalGb,
                memUsedPercent,
                storageUsedPercent,
                storageUsedGb,
                storageTotalGb,
                cpuVendor,
                cpuCode,
                cpuName
            });
        }

        private static async Task<(int Code, string Out, string Err)> TolerateAsync(
            Task<(int Code, string Out, string Err)> task)
        {
            try { return await task; }
            catch { return (-1, "", ""); }
        }

        private static object BuildDevicePayload(dynamic? d)
        {
            if (d == null)
                return new
                {
                    connected = false, connectionType = "", serial = "", deviceName = "", deviceCode = "",
                    androidVersion = "", unlockStatus = "", versionInfo = "", kernelVersion = "", buildDate = "",
                    abPartition = "-", cpuVendor = "", cpuCode = "", cpuName = "", os = "", selinux = "",
                    batteryTemp = 0, batteryLevel = 0, storageUsedPercent = 0.0, storageUsed = "0.00GB", storageTotal = "0GB",
                    memoryUsedPercent = 0.0, memoryUsed = "0.00GB", memoryTotal = "0GB",
                    fastbootProduct = "", fastbootUnlocked = "", fastbootSlot = ""
                };
            string gb(double v) => $"{v:0.00}GB";
            string OrEmpty(object? v) => v == null ? "" : v.ToString() ?? "";
            double OrDouble(object? v, double def = 0) => v is double x ? x : def;
            return new
            {
                connected = true,
                connectionType = "ADB",
                serial = (string)d.serial,
                deviceName = (string)d.model,
                deviceCode = (string)d.device,
                androidVersion = (string)d.android,
                unlockStatus = (string)d.unlock,
                versionInfo = (string)d.version,
                kernelVersion = (string)d.kernel,
                buildDate = (string)d.buildDate,
                abPartition = string.IsNullOrEmpty((string)d.abSlot) ? "-" : (string)d.abSlot,
                cpuVendor = OrEmpty(d.cpuVendor),
                cpuCode = OrEmpty(d.cpuCode),
                cpuName = OrEmpty(d.cpuName),
                os = "Android",
                selinux = (string)d.selinux,
                batteryTemp = (double)d.temp,
                batteryLevel = (int)d.batteryLevel,
                storageUsedPercent = OrDouble(d.storageUsedPercent),
                storageUsed = gb(OrDouble(d.storageUsedGb)),
                storageTotal = gb(OrDouble(d.storageTotalGb)),
                memoryUsedPercent = (double)d.memUsedPercent,
                memoryUsed = gb((double)d.memTotalGb * ((double)d.memUsedPercent / 100.0)),
                memoryTotal = gb((double)d.memTotalGb),
                fastbootProduct = "", fastbootUnlocked = "", fastbootSlot = ""
            };
        }

        // ── Fastboot probe: when no ADB device answers, list fastboot devices and read the
        // product / unlocked / current-slot variables. A failed probe keeps the empty state instead
        // of popping an error dialog.
        private async Task<object> ProbeFastbootDeviceAsync()
        {
            if (!File.Exists(FastbootExe)) return BuildDevicePayload(null);

            string? fbSerial = null;
            try
            {
                var (_, out_, _) = await RunProcessAsync(FastbootExe, "devices", timeoutSeconds: 15);
                foreach (var line in out_.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var t = line.Trim();
                    if (!t.EndsWith("fastboot", StringComparison.OrdinalIgnoreCase)) continue;
                    fbSerial = t.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)[0];
                    break;
                }
            }
            catch
            {
                fbSerial = null;
            }

            if (fbSerial == null) return BuildDevicePayload(null);

            string product = "", unlocked = "", slot = "";
            try { product = await ReadFastbootVarAsync(fbSerial, "product"); } catch { }
            try { unlocked = await ReadFastbootVarAsync(fbSerial, "unlocked"); } catch { }
            try { slot = await ReadFastbootVarAsync(fbSerial, "current-slot"); } catch { }

            return BuildFastbootPayload(fbSerial, product, unlocked, slot);
        }

        private async Task<string> ReadFastbootVarAsync(string serial, string variable)
        {
            var (_, out_, err) = await RunProcessAsync(FastbootExe, $"-s {serial} getvar {variable}", timeoutSeconds: 15);
            var combined = (out_ + "\n" + err).Trim();
            var m = System.Text.RegularExpressions.Regex.Match(combined, $@"{System.Text.RegularExpressions.Regex.Escape(variable)}:\s*(.+)");
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        private static object BuildFastbootPayload(string serial, string product, string unlocked, string slot)
        {
            var unlockedText = System.Text.RegularExpressions.Regex.IsMatch(unlocked, @"unlocked:\s*yes", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? "已解锁"
                : System.Text.RegularExpressions.Regex.IsMatch(unlocked, @"unlocked:\s*no", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? "已锁定" : "";
            return new
            {
                connected = true,
                connectionType = "Fastboot",
                serial,
                deviceName = product,
                deviceCode = "",
                androidVersion = "",
                unlockStatus = unlockedText,
                versionInfo = "",
                kernelVersion = "",
                buildDate = "",
                abPartition = string.IsNullOrEmpty(slot) ? "-" : slot,
                cpuVendor = "",
                cpuCode = "",
                cpuName = "",
                os = "Fastboot",
                selinux = "",
                batteryTemp = 0,
                batteryLevel = 0,
                storageUsedPercent = 0.0,
                storageUsed = "0.00GB",
                storageTotal = "0GB",
                memoryUsedPercent = 0.0,
                memoryUsed = "0.00GB",
                memoryTotal = "0GB",
                fastbootProduct = product,
                fastbootUnlocked = unlocked,
                fastbootSlot = slot
            };
        }

        private async Task<object> RebootAsync(JsonElement args)
        {
            var mode = args.GetProperty("mode").GetString() ?? "system";
            var normalized = VioletToolBox.Core.RebootModes.Normalize(mode);
            if (!await TryAcquireDeviceOperationGateAsync())
                return new { ok = false, reason = "busy", message = "有其它设备操作在进行，请等待当前操作完成后再试" };
            try
            {
                var serial = await RequireSingleAdbSerialAsync();
                var cmd = normalized == "edl" ? "reboot edl" : $"reboot {normalized}";
                var (code, out_, err) = await RunAdbAsync(serial, $"{cmd}");
                if (code != 0 && !string.IsNullOrWhiteSpace(err)) throw new InvalidOperationException(err.Trim());
                return new { ok = true, mode = normalized };
            }
            finally
            {
                DeviceOperationGate.Release();
            }
        }

        // ── Extra reboot-style actions (sideload / oem edl / power off): dispatched only
        // through the RebootExtraCommands whitelist; never the generic shell path.
        private async Task<object> DeviceExtraRebootAsync(JsonElement args)
        {
            var key = Str(args, "mode");
            if (!RebootExtraCommands.TryGet(key, out var command))
                throw new InvalidOperationException($"未登记的重启指令: {key}");
            if (command.ConfirmWord is not null) RequireConfirm(args, command.ConfirmWord);

            if (!await TryAcquireDeviceOperationGateAsync())
                return new { ok = false, reason = "busy", message = "有其它设备操作在进行，请等待当前操作完成后再试" };
            try
            {
                if (command.Transport == RebootExtraTransport.Fastboot)
                {
                    var serial = await RequireSingleFastbootSerialAsync();
                    var (code, out_, err) = await RunProcessAsync(FastbootExe, $"-s {serial} {command.Arguments}", timeoutSeconds: 30);
                    var combined = (out_ + "\n" + err).Trim();
                    if (code != 0)
                        throw new InvalidOperationException($"fastboot {command.Arguments} 失败（exit={code}）: {TruncateBridge(combined, 300)}");
                }
                else
                {
                    var serial = await RequireSingleAdbSerialAsync();
                    var (code, out_, err) = await RunAdbAsync(serial, $"{command.Arguments}", timeoutSeconds: 30);
                    if (code != 0 && !string.IsNullOrWhiteSpace(err)) throw new InvalidOperationException(err.Trim());
                }

                return new { ok = true, mode = command.Key };
            }
            finally
            {
                DeviceOperationGate.Release();
            }
        }

        // ── Fastboot A/B slot switch: backend re-reads current-slot, validates a/b and
        // computes the opposite slot; the SWITCH-SLOT confirm word gates the write.
        private async Task<object> DeviceSwitchSlotAsync(JsonElement args)
        {
            RequireConfirm(args, "SWITCH-SLOT");
            if (!await TryAcquireDeviceOperationGateAsync())
                return new { ok = false, reason = "busy", message = "有其它设备操作在进行，请等待当前操作完成后再试" };
            try
            {
                var serial = await RequireSingleFastbootSerialAsync();
                var current = await ReadFastbootVarAsync(serial, "current-slot");
                var m = System.Text.RegularExpressions.Regex.Match(current, @"current-slot:\s*([ab])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!m.Success || !FastbootSlot.IsValid(m.Groups[1].Value))
                    throw new InvalidOperationException("无法读取当前槽位（current-slot），已拒绝切换");

                var target = FastbootSlot.Opposite(m.Groups[1].Value);
                var (code, out_, err) = await RunProcessAsync(FastbootExe, $"-s {serial} set_active {target}", timeoutSeconds: 30);
                var combined = (out_ + "\n" + err).Trim();
                if (code != 0 || System.Text.RegularExpressions.Regex.IsMatch(combined, @"\b(FAILED|FAIL|error)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    throw new InvalidOperationException($"切换槽位失败（exit={code}）: {TruncateBridge(combined, 300)}");

                return new { ok = true, previous = m.Groups[1].Value, target };
            }
            finally
            {
                DeviceOperationGate.Release();
            }
        }

        // ── Wired-to-wireless debug: adb tcpip <port> then adb connect <ip>:<port>.
        // IPv4 and port are validated before any child process runs; tcpip failure reports
        // the missing USB connection instead of a generic error.
        private async Task<object> DeviceWirelessConnectAsync(JsonElement args)
        {
            var input = Str(args, "endpoint");
            if (!WirelessDebugEndpoint.TryParse(input, out var ip, out var port, out var reason))
                throw new InvalidOperationException(reason);

            if (!await TryAcquireDeviceOperationGateAsync())
                return new { ok = false, reason = "busy", message = "有其它设备操作在进行，请等待当前操作完成后再试" };
            try
            {
                var serial = await RequireSingleAdbSerialAsync();
                var (tcpipCode, tcpipOut, tcpipErr) = await RunAdbAsync(serial, $"tcpip {port}", timeoutSeconds: 30);
                if (tcpipCode != 0)
                {
                    var detail = string.IsNullOrWhiteSpace(tcpipErr) ? tcpipOut : tcpipErr;
                    throw new InvalidOperationException($"开启无线调试失败，请确认设备已通过 USB 连接并授权调试；{BridgeErrorText.Sanitize(detail)}");
                }

                await Task.Delay(1500);
                var (connCode, connOut, connErr) = await RunProcessAsync(_adbExe, $"connect {ip}:{port}", timeoutSeconds: 30);
                var connText = (connOut + "\n" + connErr).Trim();
                if (connCode != 0 ||
                    connText.Contains("cannot connect", StringComparison.OrdinalIgnoreCase) ||
                    connText.Contains("failed", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"连接设备失败：{BridgeErrorText.Sanitize(connText)}");
                }

                return new { ok = true, endpoint = $"{ip}:{port}", detail = connText };
            }
            finally
            {
                DeviceOperationGate.Release();
            }
        }

        // ── Read-only serial listing across ADB and fastboot for the home multi-device picker.
        private async Task<object> DeviceListAsync()
        {
            var adbSerials = new List<string>();
            if (File.Exists(_adbExe))
            {
                try
                {
                    var (_, out_, _) = await RunProcessAsync(_adbExe, "devices", timeoutSeconds: 15);
                    adbSerials = ParseAdbSerials(out_);
                }
                catch { }
            }

            var fastbootSerials = new List<string>();
            if (File.Exists(FastbootExe))
            {
                try
                {
                    var (_, out_, _) = await RunProcessAsync(FastbootExe, "devices", timeoutSeconds: 15);
                    foreach (var line in out_.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        var t = line.Trim();
                        if (!t.EndsWith("fastboot", StringComparison.OrdinalIgnoreCase)) continue;
                        fastbootSerials.Add(t.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)[0]);
                    }
                }
                catch { }
            }

            return new { ok = true, adb = adbSerials.ToArray(), fastboot = fastbootSerials.ToArray() };
        }

        // ── Save the current device snapshot to a user-chosen text file.
        private async Task<object> DeviceSaveInfoAsync()
        {
            var payload = await RefreshDeviceAsync();
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "保存设备信息",
                Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
                FileName = "violet-device-info.txt"
            };
            if (dlg.ShowDialog(this) != true) return new { ok = false, cancelled = true };

            var path = SafePath.ValidateUserOutputFile(dlg.FileName, "savePath");
            var json = JsonSerializer.Serialize(payload, DeviceInfoJsonOptions);
            await File.WriteAllTextAsync(path, json, Encoding.UTF8);
            return new { ok = true, path };
        }

        // ── Broadcast notice feed: configurable through VIOLET_NOTICE_FEED_URL; any fetch or
        // parse failure returns an empty list so the bar hides silently without an error popup.
        private async Task<object> NoticeFetchAsync()
        {
            var feedUrl = Environment.GetEnvironmentVariable("VIOLET_NOTICE_FEED_URL");
            if (string.IsNullOrWhiteSpace(feedUrl)) feedUrl = BroadcastNoticeFeed.DefaultFeedUrl;
            if (!Uri.TryCreate(feedUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return new { ok = false, items = Array.Empty<object>() };
            }

            try
            {
                using var client = new HttpClient { Timeout = BroadcastNoticeFeed.FetchTimeout };
                var text = await client.GetStringAsync(feedUrl);
                var items = BroadcastNoticeFeed.Parse(text);
                return new
                {
                    ok = true,
                    items = items.Select(i => new { text = i.Text, url = i.Url }).ToArray()
                };
            }
            catch
            {
                return new { ok = false, items = Array.Empty<object>() };
            }
        }

        // ─────────────────────────── File dialogs ───────────────────────────

        private object? PickFile(JsonElement args)
        {
            var title = args.GetProperty("title").GetString() ?? "选择文件";
            var filter = args.GetProperty("filter").GetString() ?? "所有文件 (*.*)|*.*";
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter, Multiselect = false };
            return dlg.ShowDialog(this) == true ? new { path = dlg.FileName } : null;
        }

        private object? PickFiles(JsonElement args)
        {
            var title = args.GetProperty("title").GetString() ?? "选择文件";
            var filter = args.GetProperty("filter").GetString() ?? "所有文件 (*.*)|*.*";
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter, Multiselect = true };
            return dlg.ShowDialog(this) == true ? new { paths = dlg.FileNames } : null;
        }

        private object? PickFolder(JsonElement args)
        {
            var title = args.GetProperty("title").GetString() ?? "选择文件夹";
            using var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = title, UseDescriptionForTitle = true };
            return dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK ? new { path = dlg.SelectedPath } : null;
        }

        // ─────────────────────────── Command execution ───────────────────────────

        private async Task<object> ExecAsync(JsonElement args)
        {
            var cmd = args.GetProperty("cmd").GetString() ?? "";
            var cmdArgs = args.GetProperty("args").EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
            var cwd = args.TryGetProperty("cwd", out var cwdEl) && cwdEl.ValueKind == JsonValueKind.String ? cwdEl.GetString() : null;
            var exe = ResolveAllowedExecutable(cmd);
            var safeCwd = NormalizeWorkingDirectory(cwd);
            GuardExecCommand(exe, cmdArgs, args, safeCwd);
            var serialize = ShouldSerializeDeviceCommand(exe, cmdArgs);
            if (serialize && !await TryAcquireDeviceOperationGateAsync())
                return new { code = -1, @out = "", err = "有其它设备操作在进行，请等待当前操作完成后再试" };
            try
            {
                if (serialize && Path.GetFileName(exe).Equals("fastboot.exe", StringComparison.OrdinalIgnoreCase))
                    await ValidateRawFastbootFlashAsync(exe, cmdArgs, safeCwd);
                var timeoutSeconds = serialize ? 1800 : 60;
                var (code, out_, err) = await RunProcessWithArgsAsync(exe, cmdArgs, safeCwd, timeoutSeconds);
                return new { code, @out = out_, err };
            }
            finally
            {
                if (serialize) DeviceOperationGate.Release();
            }
        }

        // Raw fastboot flash via cmd.exec must still prove the image fits the target
        // partition before fastboot is allowed to touch the device.
        private async Task ValidateRawFastbootFlashAsync(string exe, IReadOnlyList<string> cmdArgs, string? cwd)
        {
            var targets = GetFastbootFlashTargets(cmdArgs);
            if (targets.Count == 0) return;

            string? serial = null;
            for (var i = 0; i < cmdArgs.Count; i++)
            {
                var token = cmdArgs[i].Trim();
                if (token == "-s" && i + 1 < cmdArgs.Count) serial = cmdArgs[++i];
                else if (token.StartsWith("-s", StringComparison.Ordinal) && token.Length > 2) serial = token[2..];
            }
            if (string.IsNullOrWhiteSpace(serial))
                throw new InvalidOperationException("fastboot flash 必须通过 -s 指定唯一设备序列号，已拒绝");

            foreach (var (partition, imagePath) in targets)
            {
                var full = Path.IsPathRooted(imagePath) || string.IsNullOrWhiteSpace(cwd)
                    ? imagePath
                    : Path.Combine(cwd, imagePath);
                var imageSize = (ulong)new FileInfo(full).Length;
                var target = partition;
                ulong partitionSize = 0;
                var resolved = false;
                for (var attempt = 0; attempt < 2 && !resolved; attempt++)
                {
                    var (code, out_, err) = await RunProcessWithArgsAsync(
                        exe, new[] { "-s", serial!, "getvar", $"partition-size:{target}" }, cwd, 15);
                    var text = out_ + "\n" + err;
                    var match = Regex.Match(text,
                        $@"(?im)^\s*(?:\(bootloader\)\s*)?partition-size:{Regex.Escape(target)}:\s*(?<value>.+?)\s*$");
                    if (code == 0 && match.Success && TryParseFastbootSize(match.Groups["value"].Value, out partitionSize) && partitionSize > 0)
                    {
                        resolved = true;
                        break;
                    }
                    if (attempt == 0 && !partition.EndsWith("_a", StringComparison.OrdinalIgnoreCase) &&
                        !partition.EndsWith("_b", StringComparison.OrdinalIgnoreCase))
                    {
                        var (sc, sout, serr) = await RunProcessWithArgsAsync(
                            exe, new[] { "-s", serial!, "getvar", "current-slot" }, cwd, 15);
                        var slotMatch = Regex.Match(sout + "\n" + serr, @"current-slot:\s*([ab])", RegexOptions.IgnoreCase);
                        if (sc == 0 && slotMatch.Success) target = $"{partition}_{slotMatch.Groups[1].Value}";
                        else break;
                    }
                }
                if (!resolved || partitionSize == 0)
                    throw new InvalidOperationException($"无法获取分区 {partition} 的容量，已拒绝 fastboot flash");
                if (imageSize > partitionSize)
                    throw new InvalidOperationException(
                        $"镜像大小 {imageSize} 字节超过分区 {target} 容量 {partitionSize} 字节，已拒绝 fastboot flash");
            }
        }

        private static string ResolveAllowedExecutable(string file)
        {
            if (string.IsNullOrWhiteSpace(file))
                throw new InvalidOperationException("缺少可执行文件名");

            var name = Path.GetFileName(file);
            if (!AllowedExecutables.Contains(name))
                throw new InvalidOperationException($"不允许执行该程序: {name}");

            if (name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
            {
                var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                if (File.Exists(explorer)) return explorer;
            }

            if (name.Equals("taskkill.exe", StringComparison.OrdinalIgnoreCase))
            {
                var taskkill = Path.Combine(Environment.SystemDirectory, "taskkill.exe");
                if (File.Exists(taskkill)) return taskkill;
            }

            var full = Path.IsPathRooted(file)
                ? Path.GetFullPath(file)
                : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, file));

            var baseDir = Path.GetFullPath(AppContext.BaseDirectory);
            var baseWithSeparator = baseDir.EndsWith(Path.DirectorySeparatorChar)
                ? baseDir
                : baseDir + Path.DirectorySeparatorChar;

            if (!full.StartsWith(baseWithSeparator, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"可执行文件必须位于程序目录内: {file}");
            if (!File.Exists(full))
                throw new InvalidOperationException($"可执行文件不存在: {file}");

            return full;
        }

        private async Task<(int Code, string Out, string Err)> RunProcessAsync(string file, string arguments, string? cwd = null, int timeoutSeconds = 0, CancellationToken cancellationToken = default)
        {
            var psi = new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            if (!string.IsNullOrEmpty(cwd)) psi.WorkingDirectory = cwd;
            return await RunProcessCoreAsync(psi, timeoutSeconds, cancellationToken);
        }

        private async Task<(int Code, string Out, string Err)> RunProcessWithArgsAsync(
            string file, IReadOnlyList<string> arguments, string? cwd = null, int timeoutSeconds = 0,
            CancellationToken cancellationToken = default)
        {
            var psi = new ProcessStartInfo(file)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var argument in arguments)
                psi.ArgumentList.Add(argument);
            if (!string.IsNullOrEmpty(cwd)) psi.WorkingDirectory = cwd;
            return await RunProcessCoreAsync(psi, timeoutSeconds, cancellationToken);
        }

        // Watchdog backstop for callers that pass timeoutSeconds: 0. The dd
        // write/erase paths suppress cancellation, so this timer is their only
        // safeguard against a hung child; one hour is kept generous to avoid
        // killing a normal large-partition flash mid-write.
        private const int DefaultUnboundedTimeoutSeconds = 3600;

        private static async Task<(int Code, string Out, string Err)> RunProcessCoreAsync(
            ProcessStartInfo psi, int timeoutSeconds, CancellationToken cancellationToken = default)
        {
            using var p = Process.Start(psi);
            if (p is null) return (-1, "", "外部程序启动失败");

            var effectiveTimeoutSeconds = timeoutSeconds <= 0
                ? DefaultUnboundedTimeoutSeconds
                : timeoutSeconds;

            RunningProcesses[p.Id] = p;
            try
            {
                var outTask = VioletToolBox.Core.BoundedProcessOutput.ReadAsync(p.StandardOutput, cancellationToken: cancellationToken);
                var errTask = VioletToolBox.Core.BoundedProcessOutput.ReadAsync(p.StandardError, cancellationToken: cancellationToken);
                var waitTask = p.WaitForExitAsync(cancellationToken);

                using var delayCts = new CancellationTokenSource();
                var delayTask = Task.Delay(TimeSpan.FromSeconds(effectiveTimeoutSeconds), delayCts.Token);
                var completed = await Task.WhenAny(waitTask, delayTask);
                if (completed == delayTask)
                {
                    try { p.Kill(entireProcessTree: true); } catch { }
                    var exited = p.WaitForExit(3000);
                    var (stdout, stderr) = await ReadProcessOutputBoundedAsync(outTask, errTask);
                    var exitNote = exited
                        ? $"外部程序超时({effectiveTimeoutSeconds}s)已终止"
                        : $"外部程序超时({effectiveTimeoutSeconds}s)，终止后 3 秒内仍未退出，已放弃等待输出流";
                    return (-1, stdout, stderr + $"\n[VioletToolBox] {exitNote}: {Path.GetFileName(psi.FileName)}");
                }
                delayCts.Cancel();

                try
                {
                    await waitTask;
                }
                catch (OperationCanceledException)
                {
                    try { p.Kill(entireProcessTree: true); } catch { }
                    var exited = p.WaitForExit(3000);
                    if (!exited)
                    {
                        var (stdout, stderr) = await ReadProcessOutputBoundedAsync(outTask, errTask);
                        throw new InvalidOperationException(
                            $"外部程序取消后 3 秒内未退出，已放弃等待输出流: {Path.GetFileName(psi.FileName)}\n{stdout}\n{stderr}");
                    }
                    await ReadProcessOutputBoundedAsync(outTask, errTask);
                    throw;
                }
                var (finalOut, finalErr) = await ReadProcessOutputBoundedAsync(outTask, errTask);
                return (p.ExitCode, finalOut, finalErr);
            }
            finally
            {
                RunningProcesses.TryRemove(p.Id, out _);
            }
        }

        /// <summary>
        /// Drains stdout/stderr only for a bounded time. A process that ignores Kill would
        /// otherwise keep these ReadToEnd tasks pending forever.
        /// </summary>
        private static async Task<(string Stdout, string Stderr)> ReadProcessOutputBoundedAsync(
            Task<string> stdoutTask,
            Task<string> stderrTask)
        {
            try
            {
                await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(2));
                return (await stdoutTask, await stderrTask);
            }
            catch (TimeoutException)
            {
                return ("", "[VioletToolBox] 输出流未在 2 秒内关闭，已放弃等待");
            }
        }

        // ─────────────────────────── EDL / Firehose ───────────────────────────

        private async Task<object> DetectEdlPortAsync()
        {
            var bin = FindToolsDir();
            if (bin == null)
                return new { port = (string?)null, error = _toolsDirHint ?? "缺少刷写组件，请按提示放置后重试" };
            var ports = await DetectEdlPortsAsync();
            if (ports.Count == 0)
                return new { port = (string?)null, error = (string?)"未检测到 9008 端口，请确认设备处于 EDL 模式" };
            if (ports.Count > 1)
                return new
                {
                    port = (string?)null,
                    error = (string?)($"检测到多个 9008 端口（{string.Join(", ", ports)}），请断开多余设备后重试")
                };
            return new { port = (string?)ports[0], error = (string?)null };
        }

        /// <summary>
        /// Tools folder with no content requirement; null when the folder is absent.
        /// Callers that only need a bundled helper (simg2img, lsusb) use this one.
        /// </summary>
        private static string? FindToolsFolder()
        {
            var dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 6; i++)
            {
                var candidate = Path.Combine(dir, "Tools");
                if (Directory.Exists(candidate)) return Path.GetFullPath(candidate);
                var parent = Directory.GetParent(dir);
                if (parent == null) break;
                dir = parent.FullName;
            }
            return null;
        }

        /// <summary>
        /// EDL tools folder, valid only when fh_loader.exe and QSaharaServer.exe are
        /// there. The folder is shipped without them and the user has to add the
        /// binaries, so the reason for a rejection is kept for the first EDL call.
        /// </summary>
        private string? FindToolsDir()
        {
            if (_toolsDir != null) return _toolsDir;
            var folder = FindToolsFolder();
            if (folder == null) return null;
            var missing = ProprietaryTools.Missing(folder, ProprietaryTools.Edl);
            if (missing.Length > 0)
            {
                _toolsDirHint ??= ProprietaryTools.EdlMissingMessage();
                return null;
            }
            _toolsDir = folder;
            _toolsDirHint = null;
            return _toolsDir;
        }

        private async Task<object> EnterFirehoseAsync(JsonElement args)
        {
            var port = args.GetProperty("port").GetString() ?? "";
            var devprg = args.GetProperty("devprg").GetString() ?? "";
            var digest = args.TryGetProperty("digest", out var dg) ? dg.GetString() : null;
            var sig = args.TryGetProperty("sig", out var sg) ? sg.GetString() : null;
            var requireDigest = args.TryGetProperty("requireDigest", out var rd) ? rd.GetBoolean() : true;
            var verify = args.TryGetProperty("verify", out var vf) ? vf.GetBoolean() : true;
            if (string.IsNullOrEmpty(port)) throw new InvalidOperationException("缺少 9008 端口");
            port = await ResolveEdlPortAsync(port);
            if (EdlProgrammerLocator.IsPackageDirectory(devprg))
            {
                // Directory / extracted package: locate the programmer inside; explicit
                // digest/sig values supplied by the caller still win over package picks.
                var located = EdlProgrammerLocator.ResolvePackageDirectory(devprg, requiresOplusPackage: requireDigest);
                devprg = located.ProgrammerPath;
                if (requireDigest)
                {
                    digest = string.IsNullOrWhiteSpace(digest) ? located.DigestPath : BridgePathPolicy.EnsureRegularFile(digest, "digest");
                    sig = string.IsNullOrWhiteSpace(sig) ? located.SignaturePath : BridgePathPolicy.EnsureRegularFile(sig, "sig");
                }
            }
            else
            {
                devprg = BridgePathPolicy.EnsureRegularFile(devprg, "devprg");
                if (requireDigest)
                {
                    digest = BridgePathPolicy.EnsureRegularFile(digest, "digest");
                    sig = BridgePathPolicy.EnsureRegularFile(sig, "sig");
                }
            }

            var storage = (args.TryGetProperty("storage", out var st) && st.ValueKind == JsonValueKind.String
                ? st.GetString() ?? "ufs"
                : "ufs").ToLowerInvariant();
            if (storage is not ("ufs" or "emmc"))
                throw new InvalidOperationException("storage 仅支持 ufs 或 emmc");

            var cts = new CancellationTokenSource();
            lock (_longTaskCtsGate)
            {
                _firehoseCts?.Cancel();
                _firehoseCts = cts;
            }
            var ct = cts.Token;
            var gateAcquired = false;

            var svc = new EdlService(
                line => { SessionLogBuffer.RecordComm(line); SessionLogBuffer.RecordUi("edl", "info", line); PushEventSafe("log", new { channel = "edl", level = "info", message = line }); },
                percent => PushEventSafe("progress", new { percent }));
            svc.StorageType = storage;

            try
            {
                await DeviceOperationGate.WaitAsync(ct);
                gateAcquired = true;
                using var ownerScope = ProcessRunner.WithOwner("edl");
                ct.ThrowIfCancellationRequested();
                PushEvent("log", new { channel = "edl", level = "info", message = $"发送编程器 {Path.GetFileName(devprg)} 到 {port}" });
                var ok = await svc.SendProgrammerAsync(port, devprg, ct);
                if (!ok)
                {
                    PushEvent("log", new { channel = "edl", level = "error", message = "QSaharaServer 发送编程器失败" });
                    throw new InvalidOperationException("发送编程器失败");
                }
                PushEvent("log", new { channel = "edl", level = "success", message = "编程器已加载" });

                if (!string.IsNullOrEmpty(digest) && File.Exists(digest))
                {
                    PushEvent("log", new { channel = "edl", level = "info", message = "发送摘要" });
                    if (!await svc.SendDigestsAsync(port, digest, ct))
                    {
                        PushEvent("log", new { channel = "edl", level = "error", message = "发送摘要失败" });
                        throw new InvalidOperationException("发送摘要失败");
                    }
                }

                if (verify)
                {
                    PushEvent("log", new { channel = "edl", level = "info", message = "校验连接" });
                    if (!await svc.SendVerifyAsync(port, ct))
                    {
                        PushEvent("log", new { channel = "edl", level = "error", message = "Firehose 连接校验失败" });
                        throw new InvalidOperationException("Firehose 连接校验失败");
                    }
                }

                if (!string.IsNullOrEmpty(sig) && File.Exists(sig))
                {
                    PushEvent("log", new { channel = "edl", level = "info", message = "发送签名表" });
                    if (!await svc.SendSignatureAsync(port, sig, ct))
                    {
                        PushEvent("log", new { channel = "edl", level = "error", message = "发送签名表失败" });
                        throw new InvalidOperationException("发送签名表失败");
                    }
                }

                if (verify)
                {
                    PushEvent("log", new { channel = "edl", level = "info", message = "初始化 SHA256" });
                    if (!await svc.SendSha256InitAsync(port, ct))
                    {
                        PushEvent("log", new { channel = "edl", level = "error", message = "Firehose SHA256 初始化失败" });
                        throw new InvalidOperationException("Firehose SHA256 初始化失败");
                    }
                }

                PushEvent("log", new { channel = "edl", level = "info", message = $"配置存储 ({storage})" });
                if (!await svc.ConfigureAsync(port, ct))
                {
                    PushEvent("log", new { channel = "edl", level = "error", message = "Firehose 存储配置失败" });
                    throw new InvalidOperationException("Firehose 存储配置失败");
                }

                _edlSession.Mark(port);
                PushEvent("log", new { channel = "edl", level = "success", message = "Firehose 会话建立完成" });
                return new { ok = true };
            }
            catch
            {
                _edlSession.Clear();
                throw;
            }
            finally
            {
                if (gateAcquired) DeviceOperationGate.Release();
                lock (_longTaskCtsGate)
                {
                    if (ReferenceEquals(_firehoseCts, cts)) _firehoseCts = null;
                }
                try { cts.Dispose(); } catch { }
            }
        }

        private static object ParseRawProgramXml(JsonElement args)
        {
            // Accept one file (file/path, legacy callers) or a same-directory batch
            // (paths), which is how Oplus packages split partitions across multiple
            // rawprogram XML files. Missing inputs are an error, not an empty result:
            // MCP callers must not mistake an unreadable package for a valid empty one.
            var requested = new List<string>();
            if (args.TryGetProperty("paths", out var pa) && pa.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in pa.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String) continue;
                    var value = item.GetString();
                    if (!string.IsNullOrWhiteSpace(value))
                        requested.Add(value.Trim());
                }
            }

            if (requested.Count == 0)
            {
                string? path = null;
                if (args.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String)
                    path = f.GetString();
                else if (args.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String)
                    path = p.GetString();
                if (!string.IsNullOrWhiteSpace(path))
                    requested.Add(path.Trim());
            }

            var paths = requested
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (paths.Count == 0)
                throw new InvalidOperationException("未提供 rawprogram XML 路径（file、path、paths 至少需要一个）");

            var missing = paths.Where(p => !File.Exists(p)).ToList();
            if (missing.Count > 0)
                throw new FileNotFoundException($"rawprogram XML 不存在：{string.Join("、", missing)}");

            var list = new List<object>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in paths)
            {
                System.Xml.Linq.XDocument doc;
                try
                {
                    doc = System.Xml.Linq.XDocument.Load(path);
                }
                catch (Exception ex)
                {
                    throw new InvalidDataException($"无法解析 rawprogram XML：{path}", ex);
                }

                foreach (var prg in doc.Descendants("program"))
                {
                    var name = (string?)prg.Attribute("label") ?? "";
                    var lun = (string?)prg.Attribute("physical_partition_number") ?? "";
                    if (!seen.Add($"{lun}|{name}")) continue;

                    var startText = (string?)prg.Attribute("start_sector") ?? "";
                    var numText = (string?)prg.Attribute("num_partition_sectors") ?? "";
                    var sectorSize = 4096UL;
                    if (!ulong.TryParse((string?)prg.Attribute("SECTOR_SIZE_IN_BYTES"), out sectorSize) || sectorSize == 0) sectorSize = 4096UL;

                    var endText = "";
                    var sizeText = "";
                    if (ulong.TryParse(startText, out var first) && ulong.TryParse(numText, out var sectors) && sectors > 0)
                    {
                        endText = (first + sectors - 1).ToString();
                        sizeText = (sectors * sectorSize).ToString();
                    }

                    list.Add(new
                    {
                        name,
                        lun,
                        start = startText,
                        end = endText,
                        size = sizeText,
                        file = (string?)prg.Attribute("filename") ?? ""
                    });
                }
            }

            if (list.Count == 0)
                throw new InvalidDataException("rawprogram XML 中未找到 program 分区");

            return list;
        }
    }
}
