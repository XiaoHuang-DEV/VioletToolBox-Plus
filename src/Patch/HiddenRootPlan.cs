using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace VioletToolBox.Patch
{
    /// <summary>
    /// Resolves the new-style hidden-environment resource package: module zips are
    /// matched by file-name prefix instead of the fixed 1/2/3/5.zip names, and the
    /// scheme selects the su prefix plus the module install command.
    /// </summary>
    public static class HiddenRootModuleResolver
    {
        // Core modules installed in order; optional modules are added by caller flags.
        public static readonly string[] CorePrefixes = { "zygisk-next", "HMA-OSS", "omk", "yuri", "add" };
        public const string SusfsPrefix = "susfs";
        public const string RescuePrefix = "help";
        public const string LspPrefix = "lsp";

        /// <summary>Top-level zip whose file name starts with <paramref name="prefix"/> (case-insensitive).</summary>
        public static string? FindZip(IEnumerable<string> fileNames, string prefix) =>
            fileNames?
                .Where(n => string.Equals(Path.GetExtension(n), ".zip", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault(n => Path.GetFileName(n).StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

        /// <summary>Convenience overload for callers passing names directly (avoids array literals).</summary>
        public static string? FindZip(string prefix, params string[] fileNames) => FindZip(fileNames, prefix);

        /// <summary>Returns the core prefixes with no matching zip; empty when all core modules are present.</summary>
        public static IReadOnlyList<string> MissingCoreModules(IEnumerable<string> fileNames)
        {
            var names = fileNames?.ToList() ?? new List<string>();
            return CorePrefixes.Where(prefix => FindZip(names, prefix) is null).ToList();
        }

        /// <summary>Convenience overload for callers passing names directly (avoids array literals).</summary>
        public static IReadOnlyList<string> MissingCoreModules(params string[] fileNames) =>
            MissingCoreModules((IEnumerable<string>)fileNames);
    }

    /// <summary>
    /// Maps the hidden-root scheme selection to the su prefix and module install
    /// command (upstream StartHiddenRootButton_Click). The 29000 Alpha line uses
    /// `su -s`; SukiSU LKM/GKI uses ksud; every other Alpha line uses `su -c`.
    /// </summary>
    public static class HiddenRootSchemeCommand
    {
        public const string SuC = "shell su -c";
        public const string SuS = "shell su -s";
        public const string MagiskInstall = "magisk --install-module";
        public const string KsudInstall = "ksud module install";

        public static (string SuCommand, string ModuleInstallCommand) Resolve(IEnumerable<string> schemeIds)
        {
            var keys = (schemeIds ?? Enumerable.Empty<string>())
                .Select(s => s.Replace("-", "").Replace("_", "").ToLowerInvariant())
                .ToHashSet(StringComparer.Ordinal);
            return ResolveCore(keys);
        }

        /// <summary>Convenience overload for callers passing ids directly (avoids array literals).</summary>
        public static (string SuCommand, string ModuleInstallCommand) Resolve(params string[] schemeIds) =>
            Resolve((IEnumerable<string>)schemeIds);

        private static (string SuCommand, string ModuleInstallCommand) ResolveCore(HashSet<string> keys)
        {

            if (keys.Contains("sukisu") || keys.Contains("sukisulkm") || keys.Contains("sukisugki") ||
                keys.Contains("sukilkm") || keys.Contains("sukigki"))
                return (SuC, KsudInstall);

            if (keys.Contains("alpha29") || keys.Contains("29000"))
                return (SuS, MagiskInstall);

            return (SuC, MagiskInstall);
        }
    }

    /// <summary>
    /// Builds the device-side sequence that replaces /data/adb/ksu/.feature_config
    /// from a staged copy when `ksud feature set selinux_hide 1` cannot persist.
    /// The sequence runs inside `su -c` on the device; it is not a raw cmd.exec shell.
    /// </summary>
    public static class SukiSuFeatureConfig
    {
        public const string StagedPath = "/data/local/tmp/.feature_config";
        public const string DeviceConfigDir = "/data/adb/ksu";
        public const string DeviceConfigPath = "/data/adb/ksu/.feature_config";

        /// <summary>Compound su sequence that atomically swaps the staged config into place and verifies it.</summary>
        public static string ReplaceSequence() =>
            "mkdir -p /data/adb/ksu && " +
            "chmod 700 /data/adb/ksu && " +
            "(chattr -i /data/adb/ksu/.feature_config 2>/dev/null || true) && " +
            "rm -f /data/adb/ksu/.feature_config.tmp && " +
            "cp /data/local/tmp/.feature_config /data/adb/ksu/.feature_config.tmp && " +
            "chown 0:0 /data/adb/ksu/.feature_config.tmp && " +
            "chmod 600 /data/adb/ksu/.feature_config.tmp && " +
            "mv -f /data/adb/ksu/.feature_config.tmp /data/adb/ksu/.feature_config && " +
            "test -s /data/adb/ksu/.feature_config && echo feature_config_replace_ok";
    }
}
