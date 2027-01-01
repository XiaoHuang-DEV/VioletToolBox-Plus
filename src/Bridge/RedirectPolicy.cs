using System;

namespace VioletToolBox.Bridge;

/// <summary>
/// Fail-closed validation for manually followed HTTP redirect chains.
/// A redirect is followed only when it keeps the same origin as the request that
/// started the chain: scheme, host and port must all match. Redirects that switch
/// host, port or scheme are rejected outright instead of being logged and
/// continued, matching the policy enforced by <see cref="Payload_Dumper_C_.Core.HttpRangeReader"/>.
/// </summary>
internal static class RedirectPolicy
{
    /// <summary>Maximum number of redirect hops allowed before the chain is rejected.</summary>
    public const int MaxRedirectHops = 5;

    /// <summary>
    /// Returns whether the hop index (zero-based) is still inside the allowed
    /// redirect hop limit.
    /// </summary>
    public static bool IsRedirectHopAllowed(int hop) => hop < MaxRedirectHops;

    /// <summary>
    /// Resolves a Location header against the current URI and validates it against
    /// the original chain endpoint. Throws <see cref="InvalidOperationException"/>
    /// when the redirect uses a non-HTTP scheme or leaves the allowed origin.
    /// </summary>
    /// <param name="original">The URI the chain started from.</param>
    /// <param name="current">The URI the current redirect response points to.</param>
    /// <param name="location">The raw Location header value.</param>
    public static Uri ResolveAndValidate(Uri original, Uri current, Uri location)
    {
        var resolved = location.IsAbsoluteUri ? location : new Uri(current, location);

        if (resolved.Scheme != Uri.UriSchemeHttp && resolved.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(
                $"下载链接重定向到非 http/https 协议（{resolved.Scheme}），已拒绝");
        }

        if (!SameOrigin(original, resolved))
        {
            throw new InvalidOperationException(
                $"下载重定向更换来源: {Describe(original)} -> {Describe(resolved)}，已拒绝");
        }

        return resolved;
    }

    private static bool SameOrigin(Uri a, Uri b) =>
        string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) &&
        GetPort(a) == GetPort(b);

    private static int GetPort(Uri uri) =>
        uri.IsDefaultPort ? DefaultPort(uri.Scheme) : uri.Port;

    private static int DefaultPort(string scheme) =>
        scheme == Uri.UriSchemeHttps ? 443 : 80;

    private static string Describe(Uri uri) =>
        $"{uri.Scheme}://{uri.Host}:{GetPort(uri)}";
}
