namespace VioletToolBox.Desktop.Web;

/// <summary>
/// Navigation request reported by the web view before a page loads. The host
/// cancels it when the target origin fails the trust boundary.
/// </summary>
internal sealed class NavigationRequest(Uri uri)
{
    public Uri Uri { get; } = uri;

    public bool Cancel { get; set; }
}

/// <summary>
/// Thin abstraction over the native web view so the bridge and trust boundary
/// never reference the Avalonia WebView control or its platform adapters.
/// Windows hosts WebView2, macOS hosts WKWebView; both are provided by the
/// Avalonia WebView package and selected by the adapter at runtime.
/// </summary>
internal interface IWebSurface
{
    /// <summary>Raised when the page posts a message to the host.</summary>
    event EventHandler<string>? MessageReceived;

    /// <summary>Raised before a top-level navigation starts.</summary>
    event EventHandler<NavigationRequest>? NavigationStarting;

    /// <summary>Raised after the top-level document finishes rendering.</summary>
    event EventHandler<Uri>? NavigationCompleted;

    /// <summary>Raised when the page requests a new window or external link.</summary>
    event EventHandler<Uri>? NewWindowRequested;

    /// <summary>URI of the document currently displayed, or null before the first load.</summary>
    Uri? Source { get; }

    void Navigate(Uri url);

    void NavigateToString(string html, Uri? baseUri);

    /// <summary>Reloads the current document in the web view.</summary>
    void Reload();

    /// <summary>Copies the current selection to the system clipboard.</summary>
    void Copy();

    /// <summary>Pastes the system clipboard at the current insertion point.</summary>
    void Paste();

    /// <summary>Selects all editable content in the focused frame.</summary>
    void SelectAll();

    Task<string?> InvokeScriptAsync(string script);

    /// <summary>Pushes one JSON envelope to the page message listeners.</summary>
    void PostJson(string json);
}
