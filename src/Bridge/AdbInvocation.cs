using System;
using System.Collections.Generic;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Builds the command line for an adb invocation that has to address one
    /// device, and decides which device a command should address.
    /// </summary>
    public static class AdbInvocation
    {
        private static readonly char[] FastbootLineSeparators = ['\r', '\n'];
        private static readonly char[] FastbootTokenSeparators = [' ', '\t'];

        /// <summary>
        /// Prefixes <paramref name="arguments"/> with <c>-s serial</c>. An empty
        /// serial keeps the arguments untouched so single-device hosts behave as
        /// before: adb then resolves the only connected device itself.
        /// </summary>
        public static string WithSerial(string? serial, string arguments)
        {
            var target = serial?.Trim();
            return string.IsNullOrEmpty(target) ? arguments : $"-s {target} {arguments}";
        }

        /// <summary>
        /// Returns the device to operate on: the only connected one, or the
        /// explicit <paramref name="selected"/> serial when several are attached
        /// and that serial is still connected. Returns null when the choice is
        /// ambiguous, which callers turn into a "pick one" error.
        /// </summary>
        public static string? Pick(string? selected, IReadOnlyList<string> connected)
        {
            if (connected is null || connected.Count == 0) return null;
            if (connected.Count == 1) return connected[0];
            var target = selected?.Trim();
            if (string.IsNullOrEmpty(target)) return null;
            foreach (var serial in connected)
            {
                if (string.Equals(serial, target, StringComparison.Ordinal)) return serial;
            }
            return null;
        }

        /// <summary>
        /// Parses `fastboot devices` output into device serials. A line contributes
        /// its first token when the trailing state field is `fastboot`; blank,
        /// header and malformed lines are skipped.
        /// </summary>
        public static List<string> ParseFastbootSerials(string? output)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(output)) return result;
            foreach (var line in output.Split(FastbootLineSeparators, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0) continue;
                var parts = trimmed.Split(FastbootTokenSeparators, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                var state = parts[1];
                if (!state.Equals("fastboot", StringComparison.OrdinalIgnoreCase) &&
                    !trimmed.EndsWith("fastboot", StringComparison.OrdinalIgnoreCase)) continue;
                result.Add(parts[0]);
            }
            return result;
        }
    }
}
