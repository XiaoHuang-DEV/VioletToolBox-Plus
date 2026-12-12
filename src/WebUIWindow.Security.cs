using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using VioletToolBox.Core;

namespace WpfApp1
{
    public partial class WebUIWindow
    {
        private static readonly SemaphoreSlim DeviceOperationGate = new(1, 1);

        // Bounded acquisition for short device operations: a busy gate rejects explicitly
        // instead of waiting indefinitely on another in-flight flash/transfer.
        private static readonly TimeSpan DeviceOperationGateTimeout = TimeSpan.FromSeconds(15);

        /// <summary>
        /// Waits up to <see cref="DeviceOperationGateTimeout"/> for the device operation gate.
        /// Returns false when the timeout elapses (another operation holds the gate) so the
        /// caller can report "有其它设备操作在进行" instead of blocking silently.
        /// </summary>
        private static Task<bool> TryAcquireDeviceOperationGateAsync(CancellationToken ct = default)
            => DeviceOperationGateAccess.TryAcquireAsync(DeviceOperationGate, DeviceOperationGateTimeout, ct);

        /// <summary>
        /// Installs the WebView2 trust boundary before any page is loaded.
        /// Only the local virtual host may navigate; all messages must come from that origin.
        /// </summary>
        private void ConfigureWebViewSecurity()
        {
            if (WebView.CoreWebView2 is null)
                throw new InvalidOperationException("WebView2 core is not initialized.");

            WebView.CoreWebView2.NavigationStarting += (_, e) =>
            {
                if (!IsTrustedNavigation(e.Uri))
                {
                    Debug.WriteLine($"[webview] blocked navigation: {e.Uri}");
                    e.Cancel = true;
                }
            };

            WebView.CoreWebView2.FrameNavigationStarting += (_, e) =>
            {
                if (!IsTrustedNavigation(e.Uri))
                {
                    Debug.WriteLine($"[webview] blocked frame navigation: {e.Uri}");
                    e.Cancel = true;
                }
            };

            WebView.CoreWebView2.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) &&
                    (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                {
                    // External documentation/download links belong in the user's browser. Only
                    // http(s) is handed off; file:, javascript:, data: and custom schemes stay blocked.
                    try
                    {
                        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[webview] failed to open external link: {ex.Message}");
                    }
                }
                else
                {
                    Debug.WriteLine($"[webview] blocked new window: {e.Uri}");
                }
            };

            WebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
        }

        private static bool IsTrustedNavigation(string? uri)
        {
            if (string.IsNullOrWhiteSpace(uri))
                return false;

            if (string.Equals(uri, "about:blank", StringComparison.OrdinalIgnoreCase))
                return true;

            return IsTrustedOrigin(uri);
        }

        private static bool IsTrustedOrigin(string? source)
        {
            if (string.IsNullOrWhiteSpace(source))
                return false;

            if (!Uri.TryCreate(source, UriKind.Absolute, out var parsed))
                return false;

            if (!string.Equals(parsed.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                return false;

            if (!string.Equals(parsed.Host, "app.violet", StringComparison.OrdinalIgnoreCase))
                return false;

            return parsed.Port is -1 or 443;
        }
    }
}
