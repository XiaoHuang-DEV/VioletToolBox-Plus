namespace VioletToolBox.Desktop.Web;

/// <summary>
/// JavaScript compatibility shim installed into the hosted page. The bundled
/// frontend talks to the shell through a WebView2-style <c>window.chrome.webview</c>
/// object: <c>postMessage</c> sends a request to the host, and a <c>message</c>
/// listener receives replies and events. The WebView2 backend exposes that object
/// natively; the WKWebView backend only injects the <c>invokeCSharpAction</c>
/// bridge, so this shim supplies the same message surface on top of it.
/// </summary>
internal static class BridgeShim
{
    /// <summary>Shim source, executed in the page context after navigation completes.</summary>
    public const string Source = """
        (function () {
          if (typeof window === 'undefined' || window.__violetBridgeInstalled) return;
          window.__violetBridgeInstalled = true;

          var listeners = [];
          var native = window.chrome && window.chrome.webview;

          function dispatch(event) {
            for (var i = 0; i < listeners.length; i++) listeners[i](event);
          }

          var host = {
            postMessage: function (message) {
              if (native && typeof native.postMessage === 'function') {
                native.postMessage(message);
              } else if (typeof invokeCSharpAction === 'function') {
                invokeCSharpAction(JSON.stringify(message));
              }
            },
            addEventListener: function (type, handler) {
              if (type === 'message' && typeof handler === 'function') listeners.push(handler);
            },
            removeEventListener: function (type, handler) {
              if (type !== 'message') return;
              var index = listeners.indexOf(handler);
              if (index >= 0) listeners.splice(index, 1);
            }
          };

          if (native && typeof native.addEventListener === 'function') {
            native.addEventListener('message', dispatch);
          }

          window.chrome = window.chrome || {};
          window.chrome.webview = host;

          window.__violetDispatch = function (envelope) {
            dispatch({ data: envelope });
          };
        })();
        """;

    /// <summary>
    /// Builds the script that hands a host-to-page envelope to every registered
    /// message listener. The envelope is already serialized JSON and embeds as a
    /// JS object literal, mirroring the WebView2 <c>PostWebMessageAsJson</c> shape.
    /// </summary>
    public static string BuildDispatchScript(string json)
    {
        // U+2028 and U+2029 terminate a line in older JavaScript parsers, so they are
        // escaped before the envelope is embedded as an object literal.
        var escaped = json
            .Replace("\u2028", "\\u2028", StringComparison.Ordinal)
            .Replace("\u2029", "\\u2029", StringComparison.Ordinal);
        return $"window.__violetDispatch && window.__violetDispatch({escaped});";
    }
}
