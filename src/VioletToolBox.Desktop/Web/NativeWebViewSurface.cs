using Avalonia.Controls;

namespace VioletToolBox.Desktop.Web;

/// <summary>
/// <see cref="IWebSurface"/> implementation backed by the Avalonia
/// <see cref="NativeWebView"/> control. The control picks the platform engine
/// internally: WebView2 on Windows, WKWebView on macOS.
/// </summary>
internal sealed class NativeWebViewSurface : IWebSurface
{
    private readonly NativeWebView _webView;

    public event EventHandler<string>? MessageReceived;
    public event EventHandler<NavigationRequest>? NavigationStarting;
    public event EventHandler<Uri>? NavigationCompleted;
    public event EventHandler<Uri>? NewWindowRequested;

    public NativeWebViewSurface(NativeWebView webView)
    {
        _webView = webView;
        _webView.WebMessageReceived += OnWebMessageReceived;
        _webView.NavigationStarted += OnNavigationStarted;
        _webView.NavigationCompleted += OnNavigationCompleted;
        _webView.NewWindowRequested += OnNewWindowRequested;
    }

    public Uri? Source => _webView.Source;

    public void Navigate(Uri url) => _webView.Navigate(url);

    public void NavigateToString(string html, Uri? baseUri) => _webView.NavigateToString(html, baseUri);

    public void Reload() => _webView.Refresh();

    public void Copy() => _webView.TryGetCommandManager()?.Copy();

    public void Paste() => _webView.TryGetCommandManager()?.Paste();

    public void SelectAll() => _webView.TryGetCommandManager()?.SelectAll();

    public Task<string?> InvokeScriptAsync(string script) => _webView.InvokeScript(script);

    public void PostJson(string json)
    {
        // The reply/envelope is handed to the page-side listeners registered by the shim.
        var script = BridgeShim.BuildDispatchScript(json);
        _ = InvokeScriptIgnoringFailureAsync(script);
    }

    /// <summary>
    /// Runs a host-to-page script and swallows engine failures. A push can land while the
    /// page is navigating; the request then has no listener and the engine reports an error.
    /// </summary>
    private async Task InvokeScriptIgnoringFailureAsync(string script)
    {
        try
        {
            await _webView.InvokeScript(script).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Nothing to recover: the page owns the retry through its next request.
        }
    }

    private void OnWebMessageReceived(object? sender, WebMessageReceivedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.Body)) MessageReceived?.Invoke(this, e.Body);
    }

    private void OnNavigationStarted(object? sender, WebViewNavigationStartingEventArgs e)
    {
        if (e.Request is null) return;
        var request = new NavigationRequest(e.Request);
        NavigationStarting?.Invoke(this, request);
        e.Cancel = request.Cancel;
    }

    private void OnNavigationCompleted(object? sender, WebViewNavigationCompletedEventArgs e)
    {
        if (e.Request is not null) NavigationCompleted?.Invoke(this, e.Request);
    }

    private void OnNewWindowRequested(object? sender, WebViewNewWindowRequestedEventArgs e)
    {
        if (e.Request is null) return;
        e.Handled = true;
        NewWindowRequested?.Invoke(this, e.Request);
    }
}
