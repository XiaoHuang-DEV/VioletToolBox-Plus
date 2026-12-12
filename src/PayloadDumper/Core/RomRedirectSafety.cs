using System;

namespace Payload_Dumper_C_.Core;

/// <summary>
/// Admission rules for download links produced by the Meizu resolver and the local
/// C16 resolution service. A resolver answer is untrusted input: the entry page can
/// point anywhere, and the local service is a plain HTTP endpoint, so every final
/// URL must be re-checked before the downloader or aria2 sees it.
/// </summary>
public static class RomRedirectSafety
{
    /// <summary>Meizu-controlled registrable domains; subdomains match by suffix.</summary>
    private static readonly string[] MeizuDomains = { "flyme.com", "meizu.com" };

    /// <summary>
    /// Validates a hop resolved from a flyme.com entry link. Only http/https on a
    /// Meizu domain is accepted; the entry redirects to CDN hosts under those
    /// domains, so a stricter same-origin rule would reject every real answer.
    /// </summary>
    public static Uri ValidateMeizuRedirect(Uri original, Uri resolved)
    {
        EnsureHttpScheme(resolved);
        if (!IsMeizuHost(resolved.Host))
        {
            throw new InvalidOperationException(
                $"固件重定向指向非魅族域名（{resolved.Host}），已拒绝");
        }

        return resolved;
    }

    /// <summary>
    /// Validates a URL returned by the local C16 resolution service. The service may
    /// answer with any mirror, so only the scheme and internal-address guards apply.
    /// </summary>
    public static Uri ValidateResolvedDownload(Uri resolved)
    {
        EnsureHttpScheme(resolved);
        if (IsInternalHost(resolved.Host))
        {
            throw new InvalidOperationException(
                $"解析结果指向内网地址（{resolved.Host}），已拒绝");
        }

        return resolved;
    }

    private static void EnsureHttpScheme(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(
                $"下载链接使用非 http/https 协议（{uri.Scheme}），已拒绝");
        }
    }

    private static bool IsMeizuHost(string host)
    {
        foreach (var domain in MeizuDomains)
        {
            if (string.Equals(host, domain, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInternalHost(string host)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (!System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var address)) return false;

        if (System.Net.IPAddress.IsLoopback(address)) return true;
        if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal) return true;

        var bytes = address.GetAddressBytes();
        if (bytes.Length != 4) return false;

        return bytes[0] == 10
            || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
            || (bytes[0] == 192 && bytes[1] == 168)
            || (bytes[0] == 169 && bytes[1] == 254)
            || bytes[0] == 127;
    }
}
