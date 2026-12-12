using System;
using System.Collections.Generic;

namespace VioletToolBox.Patch
{
    /// <summary>Detected Root manager family on the device.</summary>
    public enum RootManagerKind
    {
        /// <summary>KernelSU / SukiSU Ultra family (ksud present).</summary>
        KernelSu,
        /// <summary>APatch (apd present).</summary>
        APatch,
        /// <summary>Magisk (magisk.db present).</summary>
        Magisk,
    }

    /// <summary>One detected manager with the label shown when several are present.</summary>
    public sealed record DetectedRootManager(RootManagerKind Kind, string Label, string InstallCommand);

    /// <summary>
    /// Detects the installed Root manager from `ls` probes of /data/adb/ksud,
    /// /data/adb/apd and /data/adb/magisk.db (upstream StartModuleInstallButton_Click).
    /// When several managers are present the caller asks the user to pick; the picked
    /// label resolves back to a dispatch command.
    /// </summary>
    public static class RootManagerDetector
    {
        public const string KsudPath = "/data/adb/ksud";
        public const string ApdPath = "/data/adb/apd";
        public const string MagiskDbPath = "/data/adb/magisk.db";

        public const string KernelSuLabel = "KernelSU/SukiSU Ultra";
        public const string APatchLabel = "APatch";
        public const string MagiskLabel = "Magisk";

        /// <summary>
        /// Runs the three probes' text through detection. Empty output means absent.
        /// Returns zero entries when no manager is installed.
        /// </summary>
        public static IReadOnlyList<DetectedRootManager> Detect(string? ksudOutput, string? apdOutput, string? magiskDbOutput)
        {
            var result = new List<DetectedRootManager>();
            if (ContainsPath(ksudOutput, KsudPath))
                result.Add(new DetectedRootManager(RootManagerKind.KernelSu, KernelSuLabel, "ksud module install"));
            if (ContainsPath(apdOutput, ApdPath))
                result.Add(new DetectedRootManager(RootManagerKind.APatch, APatchLabel, "apd module install"));
            if (ContainsPath(magiskDbOutput, MagiskDbPath))
                result.Add(new DetectedRootManager(RootManagerKind.Magisk, MagiskLabel, "magisk --install-module"));
            return result;
        }

        /// <summary>Resolves a user-picked label back to its module install command.</summary>
        public static string ResolveInstallCommand(string? label)
        {
            if (string.IsNullOrWhiteSpace(label))
                throw new InvalidOperationException("未选择 ROOT 管理器。");
            if (label.Contains("KernelSU", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("SukiSU", StringComparison.OrdinalIgnoreCase))
                return "ksud module install";
            if (label.Contains("APatch", StringComparison.OrdinalIgnoreCase))
                return "apd module install";
            if (label.Contains("Magisk", StringComparison.OrdinalIgnoreCase))
                return "magisk --install-module";
            throw new InvalidOperationException($"无法识别的 ROOT 管理器: {label}");
        }

        private static bool ContainsPath(string? output, string path) =>
            !string.IsNullOrWhiteSpace(output) &&
            output.Contains(path, StringComparison.Ordinal);
    }
}
