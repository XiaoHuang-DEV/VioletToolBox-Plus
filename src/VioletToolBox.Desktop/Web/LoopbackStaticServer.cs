using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VioletToolBox.Desktop.Web;

/// <summary>
/// In-process static file server that substitutes for the WPF host's WebView2
/// virtual host mapping. The packaged SPA runs under a stable, non-opaque
/// http://127.0.0.1:<port>/<token>/ origin instead of the opaque file:// origin.
///
/// Trust boundaries:
/// - Bound to the IPv4 loopback address only; never 0.0.0.0 or an IPv6 address.
/// - The random per-session path prefix is required for every request.
/// - A non-matching Origin or Referer header is rejected even on GET.
/// - Paths are normalized through <see cref="LoopbackPathGuard"/> so traversal
///   outside the WebUIDist folder is impossible.
/// - The listener is disposed when the shell window closes.
///
/// Runtime note: actual navigation, localStorage and CSP behavior under
/// WKWebView and WebKitGTK cannot be exercised on this Linux build; see
/// docs/HOST-PARITY.md for the unverified list.
/// </summary>
internal sealed class LoopbackStaticServer : IDisposable
{
    private const int RequestHeaderLimit = 16 * 1024;
    // A stable loopback port keeps the WebView origin, and therefore localStorage,
    // identical across launches. The range sits below the usual ephemeral range so
    // another local process is unlikely to hold one of these ports.
    private const int PreferredPort = 47100;
    private const int PreferredPortAttempts = 16;
    private static readonly Encoding HeaderEncoding = Encoding.ASCII;

    private readonly string _webRoot;
    private readonly Socket _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptTask;
    private bool _disposed;

    public string Token { get; }

    public int Port { get; }

    public Uri BaseUri { get; }

    public LoopbackStaticServer(string webRoot)
    {
        _webRoot = webRoot;
        Token = CreateToken();
        _listener = BindPreferredListener();
        _listener.Listen(16);
        Port = ((IPEndPoint)_listener.LocalEndPoint!).Port;
        BaseUri = new Uri($"http://127.0.0.1:{Port}/{Token}/");
        _acceptTask = AcceptLoopAsync();
    }

    private static Socket BindPreferredListener()
    {
        for (var offset = 0; offset < PreferredPortAttempts; offset++)
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                socket.Bind(new IPEndPoint(IPAddress.Loopback, PreferredPort + offset));
                return socket;
            }
            catch (SocketException)
            {
                socket.Dispose();
            }
        }

        var fallback = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            fallback.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            return fallback;
        }
        catch
        {
            fallback.Dispose();
            throw;
        }
    }

    private static string CreateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(16);
        return Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            Socket connection;
            try
            {
                connection = await _listener.AcceptAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (SocketException)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                break;
            }

            _ = HandleConnectionAsync(connection);
        }
    }

    private async Task HandleConnectionAsync(Socket connection)
    {
        using (connection)
        {
            try
            {
                connection.ReceiveTimeout = 5000;
                var request = await ReadHeadersAsync(connection).ConfigureAwait(false);
                if (request is null)
                {
                    await WriteStatusAsync(connection, 400, "Bad Request", null).ConfigureAwait(false);
                    return;
                }

                if (!string.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteStatusAsync(connection, 405, "Method Not Allowed", null).ConfigureAwait(false);
                    return;
                }

                if (!HostMatches(request.Host) || !OriginMatches(request.Origin) || !RefererMatches(request.Referer))
                {
                    await WriteStatusAsync(connection, 403, "Forbidden", null).ConfigureAwait(false);
                    return;
                }

                var prefix = "/" + Token + "/";
                if (!request.Path.StartsWith(prefix, StringComparison.Ordinal))
                {
                    await WriteStatusAsync(connection, 404, "Not Found", null).ConfigureAwait(false);
                    return;
                }

                var relative = request.Path.Substring(prefix.Length);
                var fullPath = LoopbackPathGuard.TryResolve(_webRoot, relative);
                if (fullPath is null || !File.Exists(fullPath))
                {
                    await WriteStatusAsync(connection, 404, "Not Found", null).ConfigureAwait(false);
                    return;
                }

                var attributes = File.GetAttributes(fullPath);
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    await WriteStatusAsync(connection, 404, "Not Found", null).ConfigureAwait(false);
                    return;
                }

                var contentType = LoopbackPathGuard.ContentTypeFor(fullPath);
                if (contentType is null)
                {
                    await WriteStatusAsync(connection, 415, "Unsupported Media Type", null).ConfigureAwait(false);
                    return;
                }

                var body = await File.ReadAllBytesAsync(fullPath, _cts.Token).ConfigureAwait(false);
                await WriteFileAsync(connection, contentType, body).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Drop the connection: a failed handshake must not leak content,
                // and asset retries belong to the web view.
            }
        }
    }

    private bool HostMatches(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        var colon = host.LastIndexOf(':');
        var hostPart = colon >= 0 ? host[..colon] : host;
        var portPart = colon >= 0 ? host[(colon + 1)..] : null;
        if (!string.Equals(hostPart, "127.0.0.1", StringComparison.OrdinalIgnoreCase)) return false;
        return portPart is null || (int.TryParse(portPart, out var port) && port == Port);
    }

    private bool OriginMatches(string? origin)
    {
        // A top-level GET navigation may carry no Origin header; a present one
        // must still match the exact loopback origin this server owns.
        if (string.IsNullOrWhiteSpace(origin)) return true;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var parsed)) return false;
        return string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && string.Equals(parsed.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
            && parsed.Port == Port;
    }

    private bool RefererMatches(string? referer)
    {
        if (string.IsNullOrWhiteSpace(referer)) return true;
        if (!Uri.TryCreate(referer, UriKind.Absolute, out var parsed)) return false;
        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(parsed.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)) return false;
        if (parsed.Port != Port) return false;
        return parsed.AbsolutePath.StartsWith("/" + Token + "/", StringComparison.Ordinal);
    }

    private async Task<ParsedRequest?> ReadHeadersAsync(Socket connection)
    {
        var buffer = new byte[RequestHeaderLimit];
        var received = 0;
        var headerEnd = -1;

        while (received < RequestHeaderLimit)
        {
            var read = await connection.ReceiveAsync(buffer.AsMemory(received), _cts.Token).ConfigureAwait(false);
            if (read == 0) return null;
            received += read;
            var text = HeaderEncoding.GetString(buffer, 0, received);
            headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (headerEnd >= 0) break;
        }

        if (headerEnd < 0) return null;
        var headerBlock = HeaderEncoding.GetString(buffer, 0, headerEnd);
        var lines = headerBlock.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        var parts = lines[0].Split(' ');
        if (parts.Length < 2) return null;

        string? host = null;
        string? origin = null;
        string? referer = null;
        for (var i = 1; i < lines.Length; i++)
        {
            var separator = lines[i].IndexOf(':');
            if (separator <= 0) continue;
            var name = lines[i][..separator].Trim();
            var value = lines[i][(separator + 1)..].Trim();
            if (string.Equals(name, "Host", StringComparison.OrdinalIgnoreCase)) host = value;
            else if (string.Equals(name, "Origin", StringComparison.OrdinalIgnoreCase)) origin = value;
            else if (string.Equals(name, "Referer", StringComparison.OrdinalIgnoreCase)) referer = value;
        }

        return new ParsedRequest(parts[0], parts[1], host, origin, referer);
    }

    private static async Task WriteFileAsync(Socket connection, string contentType, byte[] body)
    {
        var header = string.Format(CultureInfo.InvariantCulture,
            "HTTP/1.1 200 OK\r\nContent-Type: {0}\r\nContent-Length: {1}\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n",
            contentType, body.Length);
        await connection.SendAsync(HeaderEncoding.GetBytes(header), CancellationToken.None).ConfigureAwait(false);
        await connection.SendAsync(body, CancellationToken.None).ConfigureAwait(false);
    }

    private static async Task WriteStatusAsync(Socket connection, int code, string reason, string? body)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body ?? string.Empty);
        var header = HeaderEncoding.GetBytes(string.Format(CultureInfo.InvariantCulture,
            "HTTP/1.1 {0} {1}\r\nContent-Length: {2}\r\nConnection: close\r\n\r\n",
            code, reason, bodyBytes.Length));
        await connection.SendAsync(header, CancellationToken.None).ConfigureAwait(false);
        if (bodyBytes.Length > 0)
        {
            await connection.SendAsync(bodyBytes, CancellationToken.None).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try
        {
            _listener.Close();
        }
        catch (SocketException)
        {
            // Already released by the platform.
        }

        try
        {
            _acceptTask.Wait(1000);
        }
        catch (AggregateException)
        {
            // Accept loop exits through the cancellation token; no cleanup left.
        }

        _cts.Dispose();
    }

    private sealed record ParsedRequest(string Method, string Path, string? Host, string? Origin, string? Referer);
}
