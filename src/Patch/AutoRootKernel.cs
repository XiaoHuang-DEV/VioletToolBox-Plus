using System;
using System.Text.RegularExpressions;

namespace VioletToolBox.Patch
{
    /// <summary>
    /// Parsed kernel version used by the auto-root chain: major/minor drive the
    /// partition choice (boot vs init_boot) and the Alpha-only fallback for old
    /// 5.4-and-below kernels.
    /// </summary>
    public sealed record AutoRootKernelInfo(int Major, int Minor, string PartitionName, bool OnlyAlphaSupported)
    {
        /// <summary>5.4 and below cannot carry the LKM/KernelPatch chain and fall back to Alpha.</summary>
        public bool IsAtMostFiveFour => Major < 5 || (Major == 5 && Minor <= 4);
    }

    /// <summary>Pure kernel-version parsing for the auto-root chain (upstream RunOnePlusAutoRootAsync).</summary>
    public static class AutoRootKernelParser
    {
        private static readonly Regex VersionRegex = new(@"(?<major>\d+)\.(?<minor>\d+)", RegexOptions.Compiled);
        private static readonly Regex AndroidRegex = new(@"android(?<version>\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex KmiRegex = new(@"^android\d+-\d+\.\d+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Parses `uname -r` output into major/minor and the partition to patch.
        /// Kernels between 5.10 and 5.15 are deliberately rejected: the upstream
        /// tool cannot safely decide boot vs init_boot for them.
        /// </summary>
        public static AutoRootKernelInfo Parse(string? kernelVersion)
        {
            var match = VersionRegex.Match(kernelVersion ?? string.Empty);
            if (!match.Success ||
                !int.TryParse(match.Groups["major"].Value, out var major) ||
                !int.TryParse(match.Groups["minor"].Value, out var minor))
            {
                throw new InvalidOperationException($"无法解析内核版本: {kernelVersion}。");
            }

            string partition;
            if (major < 5 || (major == 5 && minor <= 10))
                partition = "boot";
            else if (major > 5 || (major == 5 && minor >= 15))
                partition = "init_boot";
            else
                throw new NotSupportedException(
                    $"内核 {major}.{minor} 介于 5.10 与 5.15 之间，无法安全判断应修补的分区。");

            var onlyAlpha = major < 5 || (major == 5 && minor <= 4);
            return new AutoRootKernelInfo(major, minor, partition, onlyAlpha);
        }

        /// <summary>
        /// Builds the LKM KMI tag `android{N}-{major}.{minor}` from `uname -r`
        /// (e.g. `android14-6.1`). Requires both an android token and a version pair.
        /// </summary>
        public static string ParseKmi(string? kernelVersion)
        {
            var version = VersionRegex.Match(kernelVersion ?? string.Empty);
            var android = AndroidRegex.Match(kernelVersion ?? string.Empty);
            if (!version.Success || !android.Success)
                throw new InvalidOperationException($"无法从内核版本识别 LKM KMI: {kernelVersion}。");
            return $"android{android.Groups["version"].Value}-{version.Groups["major"].Value}.{version.Groups["minor"].Value}";
        }

        /// <summary>True when a KMI tag matches the canonical `android{N}-{maj}.{min}` shape.</summary>
        public static bool IsValidKmi(string? kmi) =>
            !string.IsNullOrWhiteSpace(kmi) && KmiRegex.IsMatch(kmi.Trim());
    }
}
