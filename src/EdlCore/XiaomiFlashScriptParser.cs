using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace OplusEdlTool.Services
{
    /// <summary>
    /// Action carried by one parsed fastboot line of a Xiaomi <c>flash_all*.bat</c> script.
    /// Only the verbs the controlled replay path admits are modeled; every other fastboot
    /// line (reboot, devices, vendor-specific oem helpers) stays <see cref="Unsupported"/>
    /// so the bridge can refuse it instead of guessing.
    /// </summary>
    public enum XiaomiScriptAction
    {
        Flash,
        Erase,
        SetActive,
        Oem,
        Unsupported,
    }

    /// <summary>
    /// One controlled step extracted from a script line. <see cref="Partition"/> already
    /// carries the Slot A rewrite (<c>_ab</c> -&gt; <c>_a</c>) when the caller enabled it;
    /// <see cref="ImageRelativePath"/> keeps the package-relative image token (the
    /// <c>%~dp0images/</c> prefix stripped) so the bridge can resolve it against the
    /// script directory without trusting the raw batch text.
    /// </summary>
    public sealed record XiaomiScriptStep(
        int Index,
        int LineNumber,
        string RawLine,
        XiaomiScriptAction Action,
        string Partition,
        string? ImageRelativePath,
        bool ValidPartitionName,
        bool ImageMissing,
        bool IsCrcList)
    {
        public bool Replayable =>
            Action is XiaomiScriptAction.Flash or XiaomiScriptAction.Erase or XiaomiScriptAction.SetActive
            && ValidPartitionName
            && !ImageMissing;
    }

    /// <summary>
    /// Pure line-oriented parser for Xiaomi flash-all batch scripts. It never touches the
    /// filesystem: image existence is reported through an optional caller-supplied predicate,
    /// and device execution stays in the bridge behind the shared fastboot / partition gates.
    /// </summary>
    public static class XiaomiFlashScriptParser
    {
        private static readonly Regex PartitionNamePattern =
            new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant);

        private static readonly string[] ImagePrefixes =
        {
            "%~dp0images/",
            "%~dp0images\\",
        };

        /// <summary>
        /// Parses batch lines into ordered steps. Comment lines (<c>::</c>, <c>rem</c>),
        /// <c>@echo</c> / <c>echo</c> lines and blank lines are ignored. When
        /// <paramref name="imageExists"/> is supplied, a flash step whose image token does
        /// not resolve through the predicate is flagged <see cref="XiaomiScriptStep.ImageMissing"/>.
        /// </summary>
        public static XiaomiScriptParseResult Parse(
            IEnumerable<string> lines,
            bool slotA,
            Func<string, bool>? imageExists = null)
        {
            var steps = new List<XiaomiScriptStep>();
            var hasSetActiveA = false;
            var hasOemLock = false;
            var index = 0;
            var lineNumber = 0;

            foreach (var raw in lines ?? Array.Empty<string>())
            {
                lineNumber++;
                var trimmed = (raw ?? string.Empty).Trim();
                if (IsIgnoredLine(trimmed)) continue;

                var tokens = Tokenize(trimmed);
                if (tokens.Count == 0 || !tokens[0].Equals("fastboot", StringComparison.OrdinalIgnoreCase))
                    continue;

                var verbIndex = tokens.FindIndex(t =>
                    t.Equals("flash", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("erase", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("set_active", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("oem", StringComparison.OrdinalIgnoreCase));
                if (verbIndex < 0 || verbIndex + 1 >= tokens.Count)
                {
                    steps.Add(UnsupportedStep(index++, lineNumber, trimmed));
                    continue;
                }

                var verb = tokens[verbIndex].ToLowerInvariant();
                switch (verb)
                {
                    case "flash":
                    {
                        var partition = NormalizeImageToken(tokens[verbIndex + 1]);
                        var effective = ApplySlotAMapping(partition, slotA);
                        var image = verbIndex + 2 < tokens.Count
                            ? NormalizeImageToken(tokens[verbIndex + 2])
                            : null;
                        var missing = image is not null && imageExists != null && !imageExists(image);
                        steps.Add(new XiaomiScriptStep(
                            index++, lineNumber, trimmed, XiaomiScriptAction.Flash,
                            effective, image, IsValidPartitionName(partition), missing,
                            IsCrcListPartition(partition)));
                        break;
                    }
                    case "erase":
                    {
                        var partition = NormalizeImageToken(tokens[verbIndex + 1]);
                        var effective = ApplySlotAMapping(partition, slotA);
                        steps.Add(new XiaomiScriptStep(
                            index++, lineNumber, trimmed, XiaomiScriptAction.Erase,
                            effective, null, IsValidPartitionName(partition), false,
                            IsCrcListPartition(partition)));
                        break;
                    }
                    case "set_active":
                    {
                        var slot = NormalizeImageToken(tokens[verbIndex + 1]).ToLowerInvariant();
                        if (slot == "a") hasSetActiveA = true;
                        steps.Add(new XiaomiScriptStep(
                            index++, lineNumber, trimmed, XiaomiScriptAction.SetActive,
                            slot, null, slot is "a" or "b", false, false));
                        break;
                    }
                    case "oem":
                    {
                        var sub = NormalizeImageToken(tokens[verbIndex + 1]).ToLowerInvariant();
                        if (sub == "lock") hasOemLock = true;
                        steps.Add(new XiaomiScriptStep(
                            index++, lineNumber, trimmed, XiaomiScriptAction.Oem,
                            sub, null, true, false, false));
                        break;
                    }
                }
            }

            return new XiaomiScriptParseResult(steps, hasSetActiveA, hasOemLock);
        }

        /// <summary>
        /// Slot A rewrite: a <c>_ab</c> slotless-ish name becomes <c>_a</c>; other names
        /// are returned unchanged. Only applied when Slot A mode is on; the user script
        /// file itself is never modified.
        /// </summary>
        public static string ApplySlotAMapping(string partition, bool slotA)
        {
            if (!slotA || string.IsNullOrEmpty(partition)) return partition;
            return partition.EndsWith("_ab", StringComparison.OrdinalIgnoreCase)
                ? partition[..^3] + "_a"
                : partition;
        }

        internal static bool IsValidPartitionName(string name) =>
            !string.IsNullOrEmpty(name) &&
            !name.Contains("..", StringComparison.Ordinal) &&
            PartitionNamePattern.IsMatch(name);

        internal static bool IsCrcListPartition(string partition) =>
            partition.Equals("crclist", StringComparison.OrdinalIgnoreCase) ||
            partition.Equals("sparsecrclist", StringComparison.OrdinalIgnoreCase);

        private static bool IsIgnoredLine(string trimmed)
        {
            if (trimmed.Length == 0) return true;
            if (trimmed.StartsWith("::", StringComparison.Ordinal)) return true;
            var lower = trimmed.ToLowerInvariant();
            if (lower.StartsWith("rem", StringComparison.Ordinal) && (trimmed.Length == 3 || char.IsWhiteSpace(trimmed[3]))) return true;
            if (lower.StartsWith("@echo", StringComparison.Ordinal) || lower.StartsWith("echo", StringComparison.Ordinal)) return true;
            return false;
        }

        private static List<string> Tokenize(string line)
        {
            var tokens = new List<string>();
            var current = new System.Text.StringBuilder();
            var quoted = false;
            foreach (var ch in line)
            {
                if (ch == '"') { quoted = !quoted; continue; }
                if (char.IsWhiteSpace(ch) && !quoted)
                {
                    if (current.Length > 0) { tokens.Add(current.ToString()); current.Clear(); }
                    continue;
                }
                current.Append(ch);
            }
            if (current.Length > 0) tokens.Add(current.ToString());
            return tokens;
        }

        private static string NormalizeImageToken(string token)
        {
            var value = token.Trim();
            foreach (var prefix in ImagePrefixes)
            {
                if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    value = value[prefix.Length..];
                    break;
                }
            }
            return value.Trim('\\', '/');
        }

        private static XiaomiScriptStep UnsupportedStep(int index, int lineNumber, string raw) =>
            new(index, lineNumber, raw, XiaomiScriptAction.Unsupported, "", null, false, false, false);
    }

    /// <summary>
    /// Result of a script parse: ordered steps plus script-wide signals the upstream
    /// auto-checks (a <c>set_active a</c> line, an <c>oem lock</c> line).
    /// </summary>
    public sealed record XiaomiScriptParseResult(
        IReadOnlyList<XiaomiScriptStep> Steps,
        bool HasSetActiveA,
        bool HasOemLock);
}
