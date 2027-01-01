using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Redacts absolute machine paths, executable names, and stack trace details before
    /// an error message leaves the bridge. The full exception text stays in the local log only.
    /// </summary>
    public static class BridgeErrorText
    {
        private static readonly Regex StackFrame = new(@"\s*at\s+[^\r\n]*", RegexOptions.Compiled);
        private static readonly Regex StackTraceHeader = new(@"StackTrace[:\s]*", RegexOptions.Compiled);
        private static readonly Regex UserProfilePath = new(@"C:\\Users\\[^\\\r\n]+", RegexOptions.Compiled);
        private static readonly Regex DrivePath = new(@"[A-Za-z]:\\[^\r\n]*", RegexOptions.Compiled);
        private static readonly Regex UncPath = new(@"\\\\[^\r\n\s]*", RegexOptions.Compiled);

        // Bundled or user-supplied binaries: the name tells the user nothing useful and
        // exposes the toolchain, so it collapses to a single placeholder.
        private static readonly Regex BinaryName = new(
            @"[A-Za-z0-9_.\-]+\.exe\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// Returns a copy of <paramref name="message"/> with stack frames, absolute paths,
        /// profile directories, and executable names removed. Empty/whitespace input
        /// returns an empty string.
        /// </summary>
        public static string Sanitize(string? message)
        {
            if (string.IsNullOrWhiteSpace(message)) return string.Empty;

            var text = message;
            text = StackTraceHeader.Replace(text, string.Empty);
            text = StackFrame.Replace(text, string.Empty);
            text = UserProfilePath.Replace(text, "<user>");
            text = DrivePath.Replace(text, "<path>");
            text = UncPath.Replace(text, "<unc-path>");
            text = BinaryName.Replace(text, "<tool>");

            var lines = text
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .Where(line => line.Length > 0);

            return string.Join("; ", lines);
        }
    }
}
