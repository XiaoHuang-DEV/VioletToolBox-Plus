using System;

namespace WpfApp1.Rom
{
    /// <summary>
    /// Pure helpers for the resumable-download output path (ROM-38), ported from
    /// upstream <c>MainWindow.VioletDownload.cs:189-207</c> (directory vs full file
    /// path) and <c>:461-498</c> (filename guessed from the URL path). Path
    /// splitting is separator-agnostic (<c>/</c> and <c>\</c>) so the logic runs
    /// identically on the Linux test host and the Windows runtime; filesystem
    /// existence checks stay in the bridge.
    /// </summary>
    internal static class RomOutputPath
    {
        /// <summary>True when the raw input explicitly denotes a directory via a trailing
        /// slash or backslash.</summary>
        public static bool EndsWithDirectorySeparator(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var trimmed = path.Trim();
            return trimmed.EndsWith('/') || trimmed.EndsWith('\\');
        }

        /// <summary>
        /// Splits a resolved full path into its directory part and file name on either
        /// separator. When the path has no separator, the whole value becomes the file
        /// name and the directory comes back empty; the bridge resolves directory
        /// intent from the trailing separator or filesystem existence.
        /// </summary>
        public static void SplitDirectoryAndFile(string fullPath, out string directory, out string fileName)
        {
            var trimmed = (fullPath ?? string.Empty).Trim();
            var lastSep = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
            if (lastSep < 0)
            {
                directory = string.Empty;
                fileName = trimmed;
                return;
            }

            directory = trimmed[..lastSep];
            fileName = trimmed[(lastSep + 1)..];
        }

        /// <summary>
        /// Guesses the output file name from the URL path, mirroring upstream
        /// <c>GuessVioletDownloadFileNameFromUrl</c>. Returns an empty string when the
        /// URL has no path segment or the segment ends in a slash; the bridge then keeps
        /// the aria2/engine default instead of forcing a fixed name.
        /// </summary>
        public static string GuessFileNameFromUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return string.Empty;

            if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            {
                var path = uri.AbsolutePath;
                var lastSep = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
                var name = lastSep >= 0 ? path[(lastSep + 1)..] : path;
                return string.IsNullOrWhiteSpace(name) ? string.Empty : name;
            }

            return string.Empty;
        }
    }
}
