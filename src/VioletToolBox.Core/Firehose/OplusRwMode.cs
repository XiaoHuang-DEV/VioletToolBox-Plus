using System;
using System.Collections.Generic;

namespace VioletToolBox.Core.Firehose
{
    /// <summary>
    /// Validation and normalization for the oplus <c>special_rw_mode</c> selector. The mode
    /// picks which copy of the on-device GPT the proprietary loader reads or writes: the
    /// backup GPT first, then the primary GPT. Empty means no mode override.
    /// </summary>
    public static class OplusRwMode
    {
        /// <summary>Read/write against the backup GPT copy.</summary>
        public const string GptBackup = "oplus_gptbackup";

        /// <summary>Read/write against the primary GPT copy.</summary>
        public const string GptMain = "oplus_gptmain";

        private static readonly HashSet<string> KnownModes = new(StringComparer.OrdinalIgnoreCase)
        {
            GptBackup,
            GptMain,
        };

        /// <summary>All recognized non-empty mode strings.</summary>
        public static IReadOnlyList<string> Known { get; } = new[] { GptBackup, GptMain };

        /// <summary>True when the mode is one of the recognized oplus GPT selectors.</summary>
        public static bool IsKnown(string? mode) =>
            !string.IsNullOrWhiteSpace(mode) && KnownModes.Contains(mode.Trim());

        /// <summary>
        /// Normalizes a mode to its canonical lowercase spelling. An empty or whitespace mode
        /// stays empty; unrecognized modes are returned unchanged so the existing write path
        /// keeps rejecting them through its own guard rather than silently remapping.
        /// </summary>
        public static string Normalize(string? mode)
        {
            if (string.IsNullOrWhiteSpace(mode)) return string.Empty;
            var trimmed = mode.Trim();
            return KnownModes.Contains(trimmed) ? trimmed.ToLowerInvariant() : trimmed;
        }

        /// <summary>Parses a mode into the canonical spelling. Unknown modes fail the parse.</summary>
        public static bool TryParse(string? mode, out string normalized)
        {
            normalized = string.Empty;
            if (string.IsNullOrWhiteSpace(mode)) return true;
            var trimmed = mode.Trim();
            if (!KnownModes.Contains(trimmed)) return false;
            normalized = trimmed.ToLowerInvariant();
            return true;
        }
    }
}
