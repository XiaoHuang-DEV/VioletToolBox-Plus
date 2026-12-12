using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Payload_Dumper_C_.Core;

/// <summary>
/// Meizu firmware link handling ported from the upstream ROM download helpers:
/// the <c>flyme.com/zh/download?key=</c> entry link answers with a 30x redirect to
/// the real firmware resource, which requires the flyme.com Referer header; the
/// firmware-res resource links need the same Referer. <c>ApplyViolettoolSignIfNeeded</c>
/// is intentionally not carried over, since payload reading has no signed-route step.
/// </summary>
public static class MeizuPayloadSource
{
    public const string DefaultReferer = "https://www.flyme.com/firmware.html";
    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) SmartTool";

    public static string CleanLink(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var s = value.Trim();
        s = s.Trim('`', '"', '\'', ' ');
        return s.Trim();
    }

    public static bool IsHttpOrHttpsUrl(string input)
    {
        return Uri.TryCreate(input, UriKind.Absolute, out var uri) &&
               (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsMeizuDownloadEntryLink(string url)
    {
        url = CleanLink(url);
        return !string.IsNullOrWhiteSpace(url) &&
               url.Contains("flyme.com/zh/download?key=", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsMeizuFirmwareResourceLink(string url)
    {
        url = CleanLink(url);
        return !string.IsNullOrWhiteSpace(url) &&
               url.Contains("firmware-res.flyme.com/", StringComparison.OrdinalIgnoreCase);
    }

    public static Dictionary<string, string> BuildMeizuRequestHeaders(string referer)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        referer = CleanLink(referer);
        if (!string.IsNullOrWhiteSpace(referer))
        {
            headers["Referer"] = referer;
        }

        headers["User-Agent"] = UserAgent;
        return headers;
    }

    /// <summary>
    /// Escapes path segments for the request without the upstream signed-route step.
    /// Absolute URIs go through <see cref="Uri.ToString"/>; hand-built host/path strings
    /// keep the scheme host and escape each path segment.
    /// </summary>
    public static string NormalizeUrlForRequest(string url)
    {
        url = CleanLink(url);
        if (string.IsNullOrWhiteSpace(url)) return string.Empty;

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return uri.ToString();
        }

        var schemeSepIndex = url.IndexOf("://", StringComparison.Ordinal);
        if (schemeSepIndex < 0) return url;

        var pathStart = url.IndexOf('/', schemeSepIndex + 3);
        if (pathStart < 0) return url;

        var basePart = url[..pathStart];
        var rest = url[pathStart..];

        string pathPart;
        string queryPart = string.Empty;
        var queryIndex = rest.IndexOf('?', StringComparison.Ordinal);
        if (queryIndex >= 0)
        {
            pathPart = rest[..queryIndex];
            queryPart = rest[queryIndex..];
        }
        else
        {
            pathPart = rest;
        }

        var escapedPath = string.Join("/",
            pathPart.Split('/')
                .Select(seg => Uri.EscapeDataString(seg)));

        return basePart + escapedPath + queryPart;
    }

    /// <summary>
    /// Classifies a remote input and attaches the Meizu headers when the link belongs to
    /// the flyme firmware surface. The entry link itself is not resolved here; callers
    /// run <see cref="ResolveEntryAsync"/> first and then <see cref="NormalizeUrlForRequest"/>.
    /// </summary>
    public static (string Url, IReadOnlyDictionary<string, string> Headers, bool NeedsRedirectResolve) PrepareRemoteSource(string input)
    {
        input = CleanLink(input);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!IsHttpOrHttpsUrl(input))
        {
            return (input, headers, false);
        }

        var needsResolve = IsMeizuDownloadEntryLink(input);
        if (needsResolve || IsMeizuFirmwareResourceLink(input))
        {
            headers = BuildMeizuRequestHeaders(DefaultReferer);
        }

        return (input, headers, needsResolve);
    }

    /// <summary>
    /// Manually follows a single 301/302/303/307/308 for the download entry link with
    /// redirects disabled; relative Location headers resolve against the request URL.
    /// Returns the unchanged url for non-entry links, null when no Location arrives.
    /// </summary>
    public static async Task<string?> ResolveEntryAsync(
        string url,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken cancellationToken)
    {
        url = CleanLink(url);
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!IsMeizuDownloadEntryLink(url)) return url;

        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler);

        if (headers is not null)
        {
            foreach (var header in headers)
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        int statusCode = (int)response.StatusCode;
        if (statusCode is 301 or 302 or 303 or 307 or 308)
        {
            var location = response.Headers.Location;
            if (location == null) return null;
            if (!location.IsAbsoluteUri)
            {
                location = new Uri(new Uri(url), location);
            }

            // A Location pointing at a non-HTTP scheme (file:, ftp:, ...) must never reach the
            // downloader; the same-origin policy downstream is anchored on the final URL, so
            // an unchecked hop here would sidestep it.
            if (!string.Equals(location.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(location.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return location.ToString();
        }

        return response.RequestMessage?.RequestUri?.ToString() ?? url;
    }
}
