namespace VioletToolBox.Core.Platform
{
    /// <summary>
    /// Static catalog of tools the runtime provisioner can supply on MacOS. Every
    /// entry records its license and provenance so redistribution obligations stay
    /// auditable; entries without a registered download address must not be fetched.
    /// </summary>
    public static class ToolchainCatalog
    {
        /// <summary>
        /// Android SDK platform-tools (adb, fastboot). The SDK license forbids
        /// redistribution, so the package is only fetched at runtime over HTTPS.
        /// The darwin archive is architecture-agnostic; no pinned digest is used
        /// because the "latest" rolling package changes with every SDK release.
        /// </summary>
        public static readonly ToolchainArtifact PlatformTools = new(
            Id: "platform-tools",
            DisplayName: "Android SDK Platform-Tools（adb、fastboot）",
            Arm64: new ToolchainArtifactSource(
                new Uri("https://dl.google.com/android/repository/platform-tools-latest-darwin.zip"),
                null,
                "官方 latest 滚动包未发布固定 SHA-256，完整性由 HTTPS 传输与归档结构校验保证"),
            X64: new ToolchainArtifactSource(
                new Uri("https://dl.google.com/android/repository/platform-tools-latest-darwin.zip"),
                null,
                "官方 latest 滚动包未发布固定 SHA-256，完整性由 HTTPS 传输与归档结构校验保证"),
            Format: ToolchainArchiveFormat.Zip,
            LogicalNames: new[] { ToolNames.Adb, ToolNames.Fastboot },
            EntryByLogicalName: new Dictionary<string, string>
            {
                [ToolNames.Adb] = "adb",
                [ToolNames.Fastboot] = "fastboot",
            },
            License: "Android SDK License Agreement（禁止再分发与衍生）",
            LicenseNote: "运行时下载，不随安装包分发；不得在公开发行版本中打包该归档",
            SourceRepository: "https://developer.android.com/tools/releases/platform-tools");

        /// <summary>scrcpy v5.2 screen mirroring binary for MacOS, with official digests.</summary>
        public static readonly ToolchainArtifact Scrcpy = new(
            Id: "scrcpy",
            DisplayName: "scrcpy",
            Arm64: new ToolchainArtifactSource(
                new Uri("https://github.com/Genymobile/scrcpy/releases/download/v5.2/scrcpy-macos-aarch64-v5.2.tar.gz"),
                "d17e8898825532316eb8b15fb1cd2a2c23059d621b1d5ff5918469c7b2ecf454",
                "官方 SHA256SUMS.txt（v5.2）"),
            X64: new ToolchainArtifactSource(
                new Uri("https://github.com/Genymobile/scrcpy/releases/download/v5.2/scrcpy-macos-x86_64-v5.2.tar.gz"),
                "52abe47b42f851d0514c123fee6973e7973603a4f9fa61edadc77aac710daecc",
                "官方 SHA256SUMS.txt（v5.2）"),
            Format: ToolchainArchiveFormat.TarGz,
            LogicalNames: new[] { ToolNames.Scrcpy },
            EntryByLogicalName: new Dictionary<string, string>
            {
                [ToolNames.Scrcpy] = "scrcpy",
            },
            License: "Apache-2.0",
            LicenseNote: "宽松许可，可随包；需保留 LICENSE 文本与源码获取途径",
            SourceRepository: "https://github.com/Genymobile/scrcpy");

        /// <summary>
        /// kptools KernelPatch user-space tool. The upstream release publishes only
        /// Android kernel modules and kpm samples; no MacOS host binary is provided,
        /// so the provisioner must not fetch anything on its behalf.
        /// </summary>
        public static readonly ToolchainArtifact Kptools = new(
            Id: "kptools",
            DisplayName: "kptools",
            Arm64: null,
            X64: null,
            Format: ToolchainArchiveFormat.Zip,
            LogicalNames: new[] { ToolNames.Kptools },
            EntryByLogicalName: new Dictionary<string, string>
            {
                [ToolNames.Kptools] = "kptools",
            },
            License: "GPL-2.0-only",
            LicenseNote: "GPL 许可，随包或下载安装均须附许可证文本与源码获取途径，禁止纳入不公开源码的商用分发",
            SourceRepository: "https://github.com/bmax121/KernelPatch");

        /// <summary>
        /// ksud KernelSU user-space tool. Upstream ships raw darwin executables with
        /// no checksum file; the pinned digests below were computed by this project
        /// from the v3.3.2 release binaries, see the digest source note on each entry.
        /// </summary>
        public static readonly ToolchainArtifact Ksud = new(
            Id: "ksud",
            DisplayName: "ksud",
            Arm64: new ToolchainArtifactSource(
                new Uri("https://github.com/tiann/KernelSU/releases/download/v3.3.2/ksud-aarch64-apple-darwin"),
                "0e0db9abcaf4951723f12df9b43665a00aa0508bb9b50242532df2c30e4e4dcc",
                "上游未发布校验和，摘要由本项目基于 v3.3.2 release 二进制自行计算"),
            X64: new ToolchainArtifactSource(
                new Uri("https://github.com/tiann/KernelSU/releases/download/v3.3.2/ksud-x86_64-apple-darwin"),
                "8c9bb918ed4ec86b8ecd8b28adb42f22c57d31d487d50b42842f7f9c1bdf9535",
                "上游未发布校验和，摘要由本项目基于 v3.3.2 release 二进制自行计算"),
            Format: ToolchainArchiveFormat.Raw,
            LogicalNames: new[] { ToolNames.Ksud },
            EntryByLogicalName: new Dictionary<string, string>
            {
                [ToolNames.Ksud] = "ksud",
            },
            License: "GPL-3.0-only",
            LicenseNote: "GPL 许可，随包或下载安装均须附许可证文本与源码获取途径，禁止纳入不公开源码的商用分发",
            SourceRepository: "https://github.com/tiann/KernelSU");

        /// <summary>All provisionable artifacts, in catalog order.</summary>
        public static IReadOnlyList<ToolchainArtifact> All { get; } = new[] { PlatformTools, Scrcpy, Kptools, Ksud };

        /// <summary>Finds the artifact registered for the logical tool name, or null.</summary>
        public static ToolchainArtifact? FindByLogicalName(string logicalName) =>
            All.FirstOrDefault(a => a.LogicalNames.Contains(logicalName));

        /// <summary>
        /// Tools with no upstream MacOS product at all. Unlike a missing download
        /// source, these must never be substituted from another platform's package.
        /// </summary>
        public static bool IsUnsupportedOnCurrentPlatform(string logicalName) =>
            logicalName == ToolNames.Magiskboot;

        /// <summary>Read-only reason shown when an unsupported tool is probed on MacOS.</summary>
        public static string UnsupportedReason(string logicalName) => logicalName switch
        {
            ToolNames.Magiskboot => "上游未发布 MacOS 产物，当前版本不提供 magiskboot 自动安装；如需使用请从上游源码自建或等待官方发布",
            _ => "该工具当前平台不可用",
        };

        /// <summary>
        /// Rejection reason for a catalog entry that has no download source on this
        /// architecture. Points at the per-user drop-in folder where a self-built binary
        /// is picked up.
        /// </summary>
        public static string NoDownloadSourceReason(string logicalName, string? localToolsDirectory = null)
        {
            var local = string.IsNullOrWhiteSpace(localToolsDirectory)
                ? ToolchainPaths.LocalToolsDirectory
                : localToolsDirectory!;
            var display = FindByLogicalName(logicalName)?.DisplayName ?? logicalName;
            return $"上游未提供 {display} 的 MacOS 主机二进制，不支持自动下载；可运行 scripts/macos/build-roottools.sh 从源码自建，产物会安装到用户工具目录 {local}";
        }

        /// <summary>Repair guidance attached to a missing tool in the bridge status view.</summary>
        public static string MissingToolHint(string logicalName, string? localToolsDirectory = null)
        {
            var local = string.IsNullOrWhiteSpace(localToolsDirectory)
                ? ToolchainPaths.LocalToolsDirectory
                : localToolsDirectory!;

            if (IsUnsupportedOnCurrentPlatform(logicalName))
            {
                return $"上游未发布 MacOS 产物；可运行 scripts/macos/build-roottools.sh 从源码自建，产物会安装到用户工具目录 {local}";
            }

            var artifact = FindByLogicalName(logicalName);
            if (artifact is null)
            {
                return $"请将对应二进制放到应用目录，或放到用户工具目录 {local} 后重试";
            }

            return artifact.HasDownloadSource
                ? $"保持网络连接后可在界面点击下载并安装，也可手动将二进制放到应用目录或用户工具目录 {local}"
                : NoDownloadSourceReason(logicalName, local);
        }
    }
}
