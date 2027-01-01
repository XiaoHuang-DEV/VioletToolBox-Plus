using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace VioletToolBox.Core.Platform
{
    /// <summary>Logical names of the bundled tools the bridge resolves by name instead of by file path.</summary>
    public static class ToolNames
    {
        public const string Adb = "adb";
        public const string Fastboot = "fastboot";
        public const string Scrcpy = "scrcpy";
        public const string Kptools = "kptools";
        public const string Ksud = "ksud";
        public const string Magiskboot = "magiskboot";

        /// <summary>Catalog order for the bridge status view and the provisioner catalog.</summary>
        public static readonly IReadOnlyList<string> All = new[]
        {
            Adb, Fastboot, Scrcpy, Kptools, Ksud, Magiskboot,
        };
    }

    /// <summary>
    /// Outcome of a bundled tool lookup. <see cref="Found"/> is false when no candidate
    /// exists; <see cref="MissingReason"/> then carries a Chinese description instead of a
    /// raw file-not-found exception, so callers can surface it as an UI message.
    /// </summary>
    public sealed record ToolResolution(
        string LogicalName,
        bool Found,
        string? FullPath,
        string? Source,
        string? MissingReason)
    {
        /// <summary>Returns the resolved path, or throws with the missing-reason when absent.</summary>
        public string RequireResolvedPath() =>
            Found ? FullPath! : throw new System.InvalidOperationException(MissingReason);
    }

    /// <summary>
    /// Resolves a bundled tool by logical name. Candidate folders are probed in a fixed
    /// order; the executable file name carries the platform suffix from <see cref="PlatformInfo"/>.
    /// Windows keeps its historical file names and layouts; other platforms look up the
    /// same folders without the ".exe" suffix.
    ///
    /// Lookup order: application folder candidates, the per-user drop-in folder
    /// (<see cref="ToolchainPaths.LocalToolsDirectory"/>, for self-built binaries that
    /// cannot live inside a signed bundle), then the provisioner cache, then the
    /// structured missing reason. The drop-in folder only holds bare executables, so a
    /// user-built kptools or magiskboot shadows the download logic without touching the
    /// installed application.
    /// </summary>
    public static class ToolResolver
    {
        private static readonly ToolchainProvisioner SharedProvisioner = new();

        private static readonly Dictionary<string, string[]> CandidateFolders =
            new Dictionary<string, string[]>(System.StringComparer.OrdinalIgnoreCase)
            {
                [ToolNames.Adb] = new[] { "platform-tools" },
                [ToolNames.Fastboot] = new[] { "platform-tools" },
                [ToolNames.Scrcpy] = new[] { "platform-tools", "scrcpy", string.Empty, Path.Combine("exe", "scrcpy") },
                [ToolNames.Kptools] = new[] { "KernelPatch", Path.Combine("vendor", "KernelPatch") },
                [ToolNames.Ksud] = new[] { "LKM_Patch", Path.Combine("vendor", "LKM_Patch") },
                [ToolNames.Magiskboot] = new[] { string.Empty },
            };

        /// <summary>Source label reported when a tool resolves from the user drop-in folder.</summary>
        public const string UserToolSource = "用户工具目录";

        /// <summary>Resolves the named tool against the application root (or <paramref name="baseDirectory"/>).</summary>
        public static ToolResolution Resolve(
            string logicalName,
            string? baseDirectory = null,
            string? localToolsDirectory = null,
            string? cacheRoot = null)
        {
            if (!CandidateFolders.TryGetValue(logicalName, out var folders))
            {
                return new ToolResolution(
                    logicalName, false, null, null, $"未登记的工具名 {logicalName}");
            }

            var root = string.IsNullOrWhiteSpace(baseDirectory)
                ? PlatformInfo.ApplicationRootDirectory
                : Path.GetFullPath(baseDirectory!);
            var localRoot = string.IsNullOrWhiteSpace(localToolsDirectory)
                ? ToolchainPaths.LocalToolsDirectory
                : Path.GetFullPath(localToolsDirectory!);
            var fileName = PlatformInfo.ToolFileName(logicalName);

            foreach (var folder in folders)
            {
                var candidate = folder.Length == 0
                    ? Path.Combine(root, fileName)
                    : Path.Combine(root, folder, fileName);
                if (File.Exists(candidate))
                {
                    return new ToolResolution(
                        logicalName, true, Path.GetFullPath(candidate),
                        folder.Length == 0 ? "应用根目录" : folder, null);
                }
            }

            var localCandidate = Path.Combine(localRoot, fileName);
            if (File.Exists(localCandidate))
            {
                return new ToolResolution(
                    logicalName, true, Path.GetFullPath(localCandidate), UserToolSource, null);
            }

            var provisioner = string.IsNullOrWhiteSpace(cacheRoot)
                ? SharedProvisioner
                : new ToolchainProvisioner(cacheRoot);
            var cached = provisioner.TryResolveCached(logicalName);
            if (cached is not null)
            {
                return new ToolResolution(logicalName, true, cached, "运行时缓存", null);
            }

            if (ToolchainCatalog.IsUnsupportedOnCurrentPlatform(logicalName))
            {
                return new ToolResolution(logicalName, false, null, null, ToolchainCatalog.UnsupportedReason(logicalName));
            }

            var searched = folders
                .Select(folder => folder.Length == 0 ? fileName : Path.Combine(folder, fileName))
                .ToArray();
            var reason = $"未找到 {fileName}（已在 {string.Join("、", searched)} 与{UserToolSource} {localRoot} 查找）";
            return new ToolResolution(logicalName, false, null, null, reason);
        }

        /// <summary>
        /// The expected absolute path of the first candidate, independent of whether the
        /// file exists. Kept for call sites that report the expected path up front and only
        /// probe existence lazily.
        /// </summary>
        public static string ExpectedPath(string logicalName, string? baseDirectory = null)
        {
            var root = string.IsNullOrWhiteSpace(baseDirectory)
                ? PlatformInfo.ApplicationRootDirectory
                : Path.GetFullPath(baseDirectory!);
            var folders = CandidateFolders.TryGetValue(logicalName, out var ordered)
                ? ordered
                : new[] { string.Empty };
            var folder = folders[0];
            var fileName = PlatformInfo.ToolFileName(logicalName);
            return folder.Length == 0
                ? Path.Combine(root, fileName)
                : Path.Combine(root, folder, fileName);
        }
    }
}
