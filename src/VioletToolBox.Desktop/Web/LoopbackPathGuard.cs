using System;
using System.Collections.Generic;
using System.IO;

namespace VioletToolBox.Desktop.Web;

/// <summary>
/// Resolves and classifies request paths against the packaged SPA root. The
/// checks run before any file is touched, so a crafted request cannot escape
/// the WebUIDist folder even when the encoding or separator is unusual.
/// </summary>
internal static class LoopbackPathGuard
{
    private static readonly Dictionary<string, string> ContentTypes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".html"] = "text/html; charset=utf-8",
            [".js"] = "application/javascript; charset=utf-8",
            [".mjs"] = "application/javascript; charset=utf-8",
            [".css"] = "text/css; charset=utf-8",
            [".json"] = "application/json; charset=utf-8",
            [".map"] = "application/json; charset=utf-8",
            [".svg"] = "image/svg+xml",
            [".ico"] = "image/x-icon",
            [".png"] = "image/png",
            [".woff2"] = "font/woff2",
            [".otf"] = "font/otf",
            [".ttf"] = "font/ttf",
            [".wasm"] = "application/wasm",
        };

    /// <summary>
    /// Resolves a request relative path against <paramref name="webRoot"/>.
    /// Returns the full local path when the result stays inside the root,
    /// null when the path is missing, absolute, or escapes the root.
    /// </summary>
    public static string? TryResolve(string webRoot, string? rawRelativePath)
    {
        if (string.IsNullOrWhiteSpace(rawRelativePath)) return null;
        if (rawRelativePath.Contains("://", StringComparison.Ordinal)) return null;
        if (Path.IsPathRooted(rawRelativePath)) return null;
        if (rawRelativePath.Contains('\\')) return null;

        var relative = StripQueryAndFragment(rawRelativePath);
        try
        {
            relative = Uri.UnescapeDataString(relative);
        }
        catch (UriFormatException)
        {
            return null;
        }

        // After decoding, reject parent-directory segments and any residual
        // separator that survived the percent-decoding.
        if (relative.Contains("..", StringComparison.Ordinal)) return null;
        if (relative.Contains('\\')) return null;

        var rootFull = Path.GetFullPath(webRoot);
        var combined = Path.GetFullPath(Path.Combine(rootFull, relative));
        if (!string.Equals(combined, rootFull, StringComparison.OrdinalIgnoreCase)
            && !combined.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return combined;
    }

    /// <summary>Returns the Content-Type for a packaged asset, or null when the
    /// extension is not one the SPA ships.</summary>
    public static string? ContentTypeFor(string fullPath)
    {
        var ext = Path.GetExtension(fullPath);
        return ContentTypes.TryGetValue(ext, out var contentType) ? contentType : null;
    }

    private static string StripQueryAndFragment(string path)
    {
        var query = path.IndexOf('?');
        if (query >= 0) path = path[..query];
        var fragment = path.IndexOf('#');
        return fragment >= 0 ? path[..fragment] : path;
    }
}
