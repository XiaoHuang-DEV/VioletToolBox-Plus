using System;
using System.Collections.Generic;

namespace VioletToolBox.Patch
{
    /// <summary>
    /// Root patch scheme identifiers carried by the offline patch / auto-root flows.
    /// Names mirror the upstream selection radio values so the plan table and the
    /// bridge can share one vocabulary.
    /// </summary>
    public static class PatchScheme
    {
        public const string Alpha = "Alpha";
        public const string KernelSuLkm = "KernelSU LKM";
        public const string SukiSuLkm = "SukiSU LKM";
        public const string ReSukiSuLkm = "ReSukiSU LKM";
        public const string APatch = "APatch";
        public const string FolkPatch = "FolkPatch";

        /// <summary>KernelPatch family: boots are patched in place with kptools + akpimg/fkpimg.</summary>
        public static bool IsKernelPatchScheme(string? scheme) =>
            string.Equals(scheme, APatch, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(scheme, FolkPatch, StringComparison.OrdinalIgnoreCase);

        /// <summary>LKM family: boot image is patched with ksud plus a per-KMI kernel object.</summary>
        public static bool IsLkmPatchScheme(string? scheme) =>
            string.Equals(scheme, KernelSuLkm, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(scheme, SukiSuLkm, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(scheme, ReSukiSuLkm, StringComparison.OrdinalIgnoreCase);

        /// <summary>Magisk Alpha family: patched through magiskboot (external, not bundled here).</summary>
        public static bool IsAlphaScheme(string? scheme) =>
            string.IsNullOrWhiteSpace(scheme) ||
            string.Equals(scheme, Alpha, StringComparison.OrdinalIgnoreCase);

        /// <summary>Normalizes an unknown/empty scheme to <see cref="Alpha"/> (upstream default radio).</summary>
        public static string Normalize(string? scheme) =>
            string.IsNullOrWhiteSpace(scheme) ? Alpha : scheme.Trim();
    }

    /// <summary>Static manager APK catalog. URLs are carried verbatim from the upstream
    /// repository constants; no download source is invented here.</summary>
    public sealed record RootManagerInfo(string DisplayName, string FileName, string DownloadUrl)
    {
        public const string AlphaManagerDownloadUrl = "https://violettool.top/autoroot/Alpha28103.apk";
        public const string KernelSuManagerDownloadUrl = "https://violettool.top/autoroot/KernelSU_v3.3.0.apk";
        public const string SukiSuManagerDownloadUrl = "https://violettool.top/autoroot/SukiSU_v4.2.0.apk";
        public const string ReSukiSuManagerDownloadUrl = "https://violettool.top/autoroot/ReSukiSU.apk";
        public const string APatchManagerDownloadUrl = "https://violettool.top/autoroot/APatch.apk";
        public const string FolkPatchManagerDownloadUrl = "https://violettool.top/autoroot/FolkPatch.apk";
    }

    /// <summary>Resolves a patch scheme to its companion manager APK (name, file name, URL).</summary>
    public static class RootManagerCatalog
    {
        public static RootManagerInfo Resolve(string? scheme)
        {
            var normalized = PatchScheme.Normalize(scheme);
            if (string.Equals(normalized, PatchScheme.KernelSuLkm, StringComparison.OrdinalIgnoreCase))
                return new RootManagerInfo(
                    "KernelSU Manager 3.3.0", "KernelSU_v3.3.0.apk",
                    RootManagerInfo.KernelSuManagerDownloadUrl);
            if (string.Equals(normalized, PatchScheme.SukiSuLkm, StringComparison.OrdinalIgnoreCase))
                return new RootManagerInfo(
                    "SukiSU Ultra 4.2.0", "SukiSU_v4.2.0.apk",
                    RootManagerInfo.SukiSuManagerDownloadUrl);
            if (string.Equals(normalized, PatchScheme.ReSukiSuLkm, StringComparison.OrdinalIgnoreCase))
                return new RootManagerInfo(
                    "ReSukiSU Manager 4.1.0 (35045)", "ReSukiSU.apk",
                    RootManagerInfo.ReSukiSuManagerDownloadUrl);
            if (string.Equals(normalized, PatchScheme.APatch, StringComparison.OrdinalIgnoreCase))
                return new RootManagerInfo(
                    "APatch 11219", "APatch.apk",
                    RootManagerInfo.APatchManagerDownloadUrl);
            if (string.Equals(normalized, PatchScheme.FolkPatch, StringComparison.OrdinalIgnoreCase))
                return new RootManagerInfo(
                    "FolkPatch 5.0", "FolkPatch.apk",
                    RootManagerInfo.FolkPatchManagerDownloadUrl);
            return new RootManagerInfo(
                "Magisk Alpha 28103", "Alpha28103.apk",
                RootManagerInfo.AlphaManagerDownloadUrl);
        }

        /// <summary>All schemes the catalog can resolve, for enumeration in the plan UI.</summary>
        public static IReadOnlyList<RootManagerInfo> All() => new[]
        {
            Resolve(PatchScheme.Alpha),
            Resolve(PatchScheme.KernelSuLkm),
            Resolve(PatchScheme.SukiSuLkm),
            Resolve(PatchScheme.ReSukiSuLkm),
            Resolve(PatchScheme.APatch),
            Resolve(PatchScheme.FolkPatch),
        };
    }
}
