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
    /// Validates the hidden-root scheme selection. Exactly one known scheme is
    /// required; the GKI scheme carries the upstream Android 12+ warning.
    /// </summary>
    public static class HiddenRootSchemePolicy
    {
        public static readonly string[] KnownSchemes = { "alpha28", "alpha29", "suki-lkm", "suki-gki" };

        public const string GkiWarning =
            "警告：仅支持安卓 12 及以上设备；建议线刷后使用，避免产生过多 ROOT 痕迹；GKI 模式完成后需自行伪装内核版本，并提前备份原厂内核信息；本功能仅供学习交流，请勿用于非法用途";

        /// <summary>Returns a blocking error message, or null when the selection is valid.</summary>
        public static string? Validate(IEnumerable<string>? schemeIds)
        {
            var ids = (schemeIds ?? Enumerable.Empty<string>())
                .Select(Normalize)
                .Where(id => id.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (ids.Count == 0)
                return "请选择一个隐藏方案（只能选择一个）";
            if (ids.Count > 1)
                return "只能选择一个隐藏方案";
            if (!KnownSchemes.Contains(ids[0], StringComparer.Ordinal))
                return $"未知的隐藏方案: {ids[0]}";
            return null;
        }

        public static string Normalize(string? schemeId) =>
            (schemeId ?? string.Empty).Trim().ToLowerInvariant().Replace("_", "-");

        public static bool IsGkiScheme(string? schemeId) => Normalize(schemeId) == "suki-gki";
    }

    /// <summary>
    /// Builds the device-side sequence that replaces /data/adb/ksu/.feature_config
    /// from a staged copy when `ksud feature set selinux_hide 1` cannot persist.
    /// The sequence runs inside `su -c` on the device; it is not a raw cmd.exec shell.
    /// </summary>
    public static class SukiSuFeatureConfig
    {
        public const string StagedPath = "/data/local/tmp/.feature_config";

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
