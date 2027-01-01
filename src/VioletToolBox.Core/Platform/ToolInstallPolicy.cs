using System;
using System.Linq;

namespace VioletToolBox.Core.Platform
{
    /// <summary>Why a logical tool can or cannot be downloaded at this moment.</summary>
    public enum ToolInstallVerdict
    {
        /// <summary>The tool is missing and has a download source for the current architecture.</summary>
        Allowed,
        /// <summary>The name is not part of the runtime tool catalog.</summary>
        UnknownTool,
        /// <summary>The platform ships tools with the installer; runtime download is not offered.</summary>
        PlatformNotSupported,
        /// <summary>The tool already resolves; there is nothing to download.</summary>
        AlreadyAvailable,
        /// <summary>No upstream macOS binary exists; the user has to build it from source.</summary>
        NotProvisionable,
    }

    /// <summary>Gate result: the verdict plus the user-facing explanation for rejections.</summary>
    public sealed record ToolInstallDecision(ToolInstallVerdict Verdict, string Message)
    {
        /// <summary>True when the download may start.</summary>
        public bool Allowed => Verdict == ToolInstallVerdict.Allowed;
    }

    /// <summary>
    /// Decides whether a runtime tool may be downloaded. Rejections carry the
    /// actionable reason shown by the bridge and the MCP tool, so this policy is the
    /// single place that knows about platform support, missing upstream binaries and
    /// already-present tools.
    /// </summary>
    public static class ToolInstallPolicy
    {
        /// <summary>
        /// Evaluates one install request against the current tool resolution.
        /// <paramref name="isWindows"/> and <paramref name="localToolsDirectory"/> override
        /// the platform facts for tests.
        /// </summary>
        public static ToolInstallDecision Evaluate(
            string logicalName,
            ToolResolution current,
            bool? isWindows = null,
            string? localToolsDirectory = null)
        {
            ArgumentNullException.ThrowIfNull(logicalName);
            ArgumentNullException.ThrowIfNull(current);

            if (!ToolNames.All.Contains(logicalName, StringComparer.Ordinal))
            {
                return new(ToolInstallVerdict.UnknownTool, $"未登记的工具名 {logicalName}");
            }

            if (isWindows ?? PlatformInfo.IsWindows)
            {
                return new(ToolInstallVerdict.PlatformNotSupported, "Windows 版本的工具随安装包提供，不支持运行时下载");
            }

            if (current.Found)
            {
                return new(ToolInstallVerdict.AlreadyAvailable, $"{logicalName} 已可用，无需下载");
            }

            if (ToolchainCatalog.IsUnsupportedOnCurrentPlatform(logicalName))
            {
                return new(ToolInstallVerdict.NotProvisionable, ToolchainCatalog.UnsupportedReason(logicalName));
            }

            var artifact = ToolchainCatalog.FindByLogicalName(logicalName);
            if (artifact is null || !artifact.HasDownloadSource)
            {
                return new(ToolInstallVerdict.NotProvisionable, ToolchainCatalog.NoDownloadSourceReason(logicalName, localToolsDirectory));
            }

            return new(ToolInstallVerdict.Allowed, string.Empty);
        }
    }
}
