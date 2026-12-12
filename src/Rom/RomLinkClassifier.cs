using System;
using System.Collections.Generic;
using System.Linq;

namespace WpfApp1.Rom
{
    /// <summary>
    /// Pure classification of Meizu firmware links, ported from upstream
    /// <c>RomDownload.cs</c> (IsMeizuDownloadEntryLink / IsMeizuUnsignedFirmwareLink,
    /// link preference at the remote extraction entry). No network or filesystem
    /// dependency; safe to unit test with arbitrary strings.
    /// </summary>
    internal static class RomLinkClassifier
    {
        private const string MeizuEntryMarker = "flyme.com/zh/download?key=";
        private const string MeizuUnsignedHost = "firmware-res.flyme.com/";
        private const string MeizuSignedMarker = "auth_key=";

        /// <summary>True when the URL is a flyme.com download entry page that must be
        /// followed through its 302 redirect before a direct firmware URL appears.</summary>
        public static bool IsMeizuDownloadEntryLink(string? url)
        {
            url = Clean(url);
            return !string.IsNullOrWhiteSpace(url) &&
                   url.Contains(MeizuEntryMarker, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>True when the URL points at the unsigned firmware-res host without an
        /// auth_key query parameter; such links are not preferred for direct download.</summary>
        public static bool IsMeizuUnsignedFirmwareLink(string? url)
        {
            url = Clean(url);
            if (string.IsNullOrWhiteSpace(url)) return false;
            if (!url.Contains(MeizuUnsignedHost, StringComparison.OrdinalIgnoreCase)) return false;
            return !url.Contains(MeizuSignedMarker, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Picks the first candidate that is neither a flyme entry page nor an unsigned
        /// firmware-res link; falls back to the first non-empty link when every candidate
        /// is filtered. Empty input yields an empty result.
        /// </summary>
        public static string? PreferMeizuDirectLink(IEnumerable<string?> links)
        {
            var cleaned = (links ?? Enumerable.Empty<string?>())
                .Select(Clean)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var preferred = cleaned.FirstOrDefault(x =>
                !IsMeizuDownloadEntryLink(x) && !IsMeizuUnsignedFirmwareLink(x));

            return preferred ?? cleaned.FirstOrDefault();
        }

        private static string Clean(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            return value.Trim().Trim('`', '"', '\'', ' ').Trim();
        }
    }
}
