using System;
using System.IO;

namespace VioletToolBox.Desktop.Web;

/// <summary>
/// Immutable snapshot of the origins the Avalonia shell trusts. The record keeps
/// no Avalonia or window dependency so the same rules can be exercised headless
/// in the unit test suite.
/// </summary>
/// <param name="WebRoot">Packaged SPA directory served by the shell.</param>
/// <param name="VirtualHostName">
/// Virtual host trusted by the WPF host's WebView2 folder mapping; retained in
/// the Avalonia whitelist so the two hosts share the same set of trusted origins.
/// </param>
/// <param name="LoopbackOrigin">
/// Loopback origin owned by the in-process static server, or null when the
/// server failed to start.
/// </param>
internal sealed record HostOriginContext(string WebRoot, string VirtualHostName, Uri? LoopbackOrigin);

/// <summary>
/// Trust-boundary rules shared by the navigation filter and the message ingress
/// path. Mirrors the WPF host's <c>IsTrustedOrigin</c> checks, extended with the
/// loopback origin the Avalonia host uses instead of a WebView2 virtual host.
/// </summary>
internal static class HostOriginPolicy
{
    private const string AboutBlank = "about:blank";

    /// <summary>Top-level navigation is allowed when the target is a trusted document.</summary>
    public static bool IsTrustedNavigation(Uri? uri, HostOriginContext context)
    {
        if (uri is null) return false;
        if (IsAboutBlank(uri)) return true;
        return IsTrustedOrigin(uri, context);
    }

    /// <summary>Messages and sub-resources are accepted only from a trusted origin.</summary>
    public static bool IsTrustedOrigin(Uri? source, HostOriginContext context)
    {
        if (source is null) return false;

        // Packaged local content. file: URIs that resolve inside the WebUIDist
        // folder are the only trusted file origin.
        if (source.IsFile)
        {
            var rootFull = Path.GetFullPath(context.WebRoot);
            var local = source.LocalPath;
            return string.Equals(local, rootFull, StringComparison.OrdinalIgnoreCase)
                || local.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        // WPF virtual host retained in the Avalonia whitelist.
        if (string.Equals(source.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(source.Host, context.VirtualHostName, StringComparison.OrdinalIgnoreCase))
                return false;
            return source.Port is -1 or 443;
        }

        // The in-process loopback server. The match is exact: IPv4 loopback only,
        // the port the server actually bound to, and the scheme the server speaks.
        if (context.LoopbackOrigin is not null
            && string.Equals(source.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && IsLoopbackHost(source.Host)
            && source.Port == context.LoopbackOrigin.Port)
        {
            return true;
        }

        return false;
    }

    private static bool IsAboutBlank(Uri uri) =>
        string.Equals(uri.ToString(), AboutBlank, StringComparison.OrdinalIgnoreCase);

    private static bool IsLoopbackHost(string host) =>
        // The listener binds to the IPv4 loopback address; "localhost" and the
        // IPv6 loopback address are not matched here on purpose.
        string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase);
}
