using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using VioletToolBox.Bridge;
using VioletToolBox.Core.Host;
using VioletToolBox.Desktop.Web;

namespace VioletToolBox.Desktop;

/// <summary>
/// Avalonia shell window: hosts the React UI rendered by the platform web view
/// (WebView2 on Windows, WKWebView on macOS). All native capabilities reach the
/// page through the shared <see cref="WebUIBridge"/>; this window only owns the
/// web view, the trust boundary, the native dialogs and the message forwarding.
/// </summary>
public partial class MainWindow : Window, IWebUIHost
{
    private const string HostName = "app.violet";

    private readonly WebUIBridge _bridge;
    private readonly string _webRoot;
    private readonly NativeWebViewSurface _surface;
    private readonly string? _startPage;
    private readonly LoopbackStaticServer? _server;
    private readonly HostOriginContext _originContext;
    private double _zoom = ZoomPolicy.Default;
    private Uri? _activeDocumentUri;

    public MainWindow()
        : this(App.StartPage) { }

    private MainWindow(string? startPage)
    {
        _startPage = startPage;
        _webRoot = Path.Combine(AppContext.BaseDirectory, "WebUIDist");
        _bridge = new WebUIBridge(this);
        InitializeComponent();

        _server = TryStartLoopbackServer();
        _originContext = new HostOriginContext(_webRoot, HostName, _server?.BaseUri);

        _surface = new NativeWebViewSurface(WebView);
        AttachSurface();
        AttachMenus();

        Closing += (_, _) =>
        {
            _bridge.ShutdownRuntime();
            _server?.Dispose();
        };
        Loaded += (_, _) => NavigateStartPage();
    }

    private LoopbackStaticServer? TryStartLoopbackServer()
    {
        if (!Directory.Exists(_webRoot)) return null;
        try
        {
            return new LoopbackStaticServer(_webRoot);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[webview] loopback server failed to start: {ex.Message}");
            return null;
        }
    }

    private void AttachSurface()
    {
        _surface.NavigationStarting += (_, request) =>
        {
            if (!IsTrustedNavigation(request.Uri))
            {
                Debug.WriteLine($"[webview] blocked navigation: {request.Uri}");
                request.Cancel = true;
                return;
            }
            _activeDocumentUri = request.Uri;
        };
        _surface.NavigationCompleted += async (_, _) =>
        {
            if (IsTrustedNavigation(_surface.Source))
            {
                _activeDocumentUri = _surface.Source;
            }
            await InstallShimAsync();
        };
        _surface.NewWindowRequested += (_, uri) => OpenExternal(uri);
        _surface.MessageReceived += OnMessageReceived;
    }

    // ─────────────────────────── Trust boundary ───────────────────────────

    private bool IsTrustedNavigation(Uri? uri) => HostOriginPolicy.IsTrustedNavigation(uri, _originContext);

    private bool IsTrustedOrigin(Uri? source) => HostOriginPolicy.IsTrustedOrigin(source, _originContext);

    private static void OpenExternal(Uri uri)
    {
        // Only http(s) links leave the shell for the system browser; file:,
        // javascript:, data: and custom schemes stay blocked.
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            Debug.WriteLine($"[webview] blocked new window: {uri}");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[webview] failed to open external link: {ex.Message}");
        }
    }

    // ─────────────────────────── Page load ───────────────────────────

    private void NavigateStartPage()
    {
        var route = string.IsNullOrWhiteSpace(_startPage) ? "" : "#/" + _startPage.TrimStart('/');
        if (_server is null)
        {
            _surface.NavigateToString(
                "<html><body style='font-family:sans-serif;padding:40px;'><h2>界面资源缺失</h2><p>请重新安装应用程序或联系维护者</p></body></html>",
                null);
            return;
        }

        var target = new Uri(_server.BaseUri, "index.html" + route);
        _activeDocumentUri = target;
        _surface.Navigate(target);
    }

    private async Task InstallShimAsync()
    {
        try
        {
            await _surface.InvokeScriptAsync(BridgeShim.Source);
            await ApplyZoomAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[webview] bridge shim install failed: {ex.Message}");
        }
    }

    // ─────────────────────────── Menus and accelerators ───────────────────────────

    private void AttachMenus()
    {
        if (OperatingSystem.IsMacOS())
        {
            // On macOS the native menu is exported to the system menu bar; the
            // in-window menu bar stays hidden.
            NativeMenu.SetMenu(this, BuildNativeMenu());
            WindowMenu.IsVisible = false;
        }
        else
        {
            AttachWindowMenu();
        }
    }

    private static KeyModifiers PrimaryModifiers =>
        Application.Current?.PlatformSettings?.HotkeyConfiguration?.CommandModifiers ?? KeyModifiers.Control;

    private NativeMenu BuildNativeMenu()
    {
        var cmd = PrimaryModifiers;
        var menu = new NativeMenu();

        var file = new NativeMenuItem("文件")
        {
            Menu = new NativeMenu
            {
                NativeItem("重新加载", new KeyGesture(Key.R, cmd), ActReload),
                new NativeMenuItemSeparator(),
                NativeItem("退出", new KeyGesture(Key.Q, cmd), ActQuit),
            },
        };

        var edit = new NativeMenuItem("编辑")
        {
            Menu = new NativeMenu
            {
                NativeItem("复制", new KeyGesture(Key.C, cmd), ActCopy),
                NativeItem("粘贴", new KeyGesture(Key.V, cmd), ActPaste),
                NativeItem("全选", new KeyGesture(Key.A, cmd), ActSelectAll),
            },
        };

        var view = new NativeMenuItem("视图")
        {
            Menu = new NativeMenu
            {
                NativeItem("放大", new KeyGesture(Key.OemPlus, cmd), () => _ = ActZoomIn()),
                NativeItem("缩小", new KeyGesture(Key.OemMinus, cmd), () => _ = ActZoomOut()),
                NativeItem("重置缩放", new KeyGesture(Key.D0, cmd), () => _ = ActZoomReset()),
                new NativeMenuItemSeparator(),
                NativeItem("全屏", new KeyGesture(Key.F, cmd | KeyModifiers.Shift), ActToggleFullScreen),
                new NativeMenuItemSeparator(),
                // The Avalonia WebView 12.1.2 wrapper does not expose a devtools entry;
                // keep the item disabled instead of silently doing nothing.
                new NativeMenuItem("开发者工具") { IsEnabled = false },
            },
        };

        var help = new NativeMenuItem("帮助")
        {
            Menu = new NativeMenu
            {
                NativeItem("关于", null, ActShowAbout),
            },
        };

        menu.Add(file);
        menu.Add(edit);
        menu.Add(view);
        menu.Add(help);
        return menu;
    }

    private static NativeMenuItem NativeItem(string header, KeyGesture? gesture, Action action)
    {
        var item = new NativeMenuItem(header);
        if (gesture is not null) item.Gesture = gesture;
        item.Click += (_, _) => action();
        return item;
    }

    private void AttachWindowMenu()
    {
        var cmd = PrimaryModifiers;

        WindowMenu.Items.Add(new MenuItem
        {
            Header = "文件",
            Items =
            {
                WindowItem("重新加载", new KeyGesture(Key.R, cmd), ActReload),
                new Separator(),
                WindowItem("退出", new KeyGesture(Key.Q, cmd), ActQuit),
            },
        });

        WindowMenu.Items.Add(new MenuItem
        {
            Header = "编辑",
            Items =
            {
                WindowItem("复制", new KeyGesture(Key.C, cmd), ActCopy),
                WindowItem("粘贴", new KeyGesture(Key.V, cmd), ActPaste),
                WindowItem("全选", new KeyGesture(Key.A, cmd), ActSelectAll),
            },
        });

        WindowMenu.Items.Add(new MenuItem
        {
            Header = "视图",
            Items =
            {
                WindowItem("放大", new KeyGesture(Key.OemPlus, cmd), () => _ = ActZoomIn()),
                WindowItem("缩小", new KeyGesture(Key.OemMinus, cmd), () => _ = ActZoomOut()),
                WindowItem("重置缩放", new KeyGesture(Key.D0, cmd), () => _ = ActZoomReset()),
                new Separator(),
                WindowItem("全屏", new KeyGesture(Key.F, cmd | KeyModifiers.Shift), ActToggleFullScreen),
                new Separator(),
                // The Avalonia WebView 12.1.2 wrapper does not expose a devtools entry;
                // keep the item disabled instead of silently doing nothing.
                new MenuItem { Header = "开发者工具", IsEnabled = false },
            },
        });

        WindowMenu.Items.Add(new MenuItem
        {
            Header = "帮助",
            Items =
            {
                WindowItem("关于", null, ActShowAbout),
            },
        });
    }

    private static MenuItem WindowItem(string header, KeyGesture? hotkey, Action action)
    {
        var item = new MenuItem { Header = header };
        if (hotkey is not null) item.HotKey = hotkey;
        item.Click += (_, _) => action();
        return item;
    }

    // ─────────────────────────── Menu actions ───────────────────────────

    private void ActReload() => _surface.Reload();

    private void ActQuit() => Close();

    private void ActCopy() => _surface.Copy();

    private void ActPaste() => _surface.Paste();

    private void ActSelectAll() => _surface.SelectAll();

    private async Task ActZoomIn()
    {
        _zoom = ZoomPolicy.Increase(_zoom);
        await ApplyZoomAsync();
    }

    private async Task ActZoomOut()
    {
        _zoom = ZoomPolicy.Decrease(_zoom);
        await ApplyZoomAsync();
    }

    private async Task ActZoomReset()
    {
        _zoom = ZoomPolicy.Default;
        await ApplyZoomAsync();
    }

    private void ActToggleFullScreen() =>
        WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;

    private void ActShowAbout() => _ = new AboutDialog().ShowDialog(this);

    private async Task ApplyZoomAsync()
    {
        try
        {
            // CSS zoom is the available lever: the web view wrapper has no native
            // zoom API. Chromium reflows on zoom; WebKit rendering of the same
            // property is not verified on a real macOS runtime in this environment.
            var factor = _zoom.ToString("0.0#", CultureInfo.InvariantCulture);
            await _surface.InvokeScriptAsync($"document.documentElement.style.zoom = '{factor}';");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[webview] zoom apply failed: {ex.Message}");
        }
    }

    // ─────────────────────────── Message bridge ───────────────────────────

    private void OnMessageReceived(object? sender, string body)
    {
        // The trust-boundary origin check runs on the message ingress thread (the
        // UI thread) before anything reaches the bridge; it must not move to a
        // background thread. NativeWebView only updates Source after navigation
        // completes, while the page bundle sends its first requests earlier, so
        // fall back to the trusted URI recorded when navigation started.
        var source = _surface.Source;
        var effectiveSource = source is null || !source.IsAbsoluteUri || source.AbsoluteUri == "about:blank"
            ? _activeDocumentUri
            : source;
        if (!IsTrustedOrigin(effectiveSource))
        {
            Debug.WriteLine($"[bridge] rejected message from untrusted origin: {effectiveSource}");
            return;
        }

        string method;
        int id;
        JsonElement args;
        try
        {
            using var doc = JsonDocument.Parse(body);
            method = doc.RootElement.GetProperty("method").GetString() ?? "";
            id = doc.RootElement.GetProperty("id").GetInt32();
            args = doc.RootElement.TryGetProperty("args", out var a) ? a : default;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[bridge] parse error: {ex}");
            return;
        }

        // Bridge dispatch runs on a pool thread: synchronous bridge branches such
        // as file.pick must not block the UI thread while a native dialog is open.
        _ = Task.Run(() => HandleAsync(method, args, id));
    }

    private async Task HandleAsync(string method, JsonElement args, int id)
    {
        try
        {
            var result = await _bridge.InvokeBridgeAsync(method, args);
            ((IWebUIHost)this).PostJson(JsonSerializer.Serialize(new { id, ok = true, data = result }));
        }
        catch (Exception ex)
        {
            ((IWebUIHost)this).PostJson(JsonSerializer.Serialize(
                new { id, ok = false, error = BridgeErrorText.Sanitize(ex.Message) }));
        }
    }

    // ─────────────────────────── IWebUIHost ───────────────────────────

    string IWebUIHost.WebRoot => _webRoot;

    void IWebUIHost.PostJson(string json)
    {
        // Bridge callbacks run on device and workflow threads; the WebView control only
        // accepts calls on the UI thread, so pushes are marshalled before they reach it.
        var dispatcher = Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        if (dispatcher.CheckAccess())
        {
            _surface.PostJson(json);
            return;
        }

        dispatcher.Post(() => _surface.PostJson(json));
    }

    bool IWebUIHost.TryInvokeOnUiThread(Action action)
    {
        var dispatcher = Dispatcher;
        if (dispatcher is null) return false;
        if (dispatcher.CheckAccess())
            action();
        else
            dispatcher.Invoke(action);
        return true;
    }

    void IWebUIHost.Minimize() => RunOnUiThread(() => WindowState = WindowState.Minimized);

    void IWebUIHost.ToggleMaximize() => RunOnUiThread(() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);

    void IWebUIHost.CloseWindow() => InvokeOnUiThread(Close);

    string? IWebUIHost.PickOpenFile(string title, string filter)
    {
        var picked = FilePickers.OpenFile(StorageProvider, Dispatcher, title, filter, allowMultiple: false);
        return picked is { Count: > 0 } ? picked[0] : null;
    }

    string[]? IWebUIHost.PickOpenFiles(string title, string filter) =>
        FilePickers.OpenFile(StorageProvider, Dispatcher, title, filter, allowMultiple: true)?.ToArray();

    string? IWebUIHost.PickFolder(string title) => FilePickers.OpenFolder(StorageProvider, Dispatcher, title);

    string? IWebUIHost.PickSaveFile(string title, string filter, string fileName) =>
        FilePickers.SaveFile(StorageProvider, Dispatcher, title, filter, fileName);

    private void RunOnUiThread(Action action)
    {
        var dispatcher = Dispatcher;
        if (dispatcher is null) return;
        if (dispatcher.CheckAccess())
            action();
        else
            dispatcher.Post(action);
    }

    private void InvokeOnUiThread(Action action)
    {
        var dispatcher = Dispatcher;
        if (dispatcher is null)
        {
            action();
            return;
        }
        if (dispatcher.CheckAccess())
            action();
        else
            dispatcher.Invoke(action);
    }
}
