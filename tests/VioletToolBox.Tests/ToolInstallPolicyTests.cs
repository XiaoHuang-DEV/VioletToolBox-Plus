using System;
using System.IO;
using VioletToolBox.Core.Platform;
using Xunit;

namespace VioletToolBox.Tests
{
    /// <summary>
    /// Rejection branches of the runtime install gate: unknown names, Windows,
    /// already-present tools and entries without an upstream MacOS binary never
    /// reach the downloader, while a missing downloadable tool is allowed.
    /// </summary>
    public sealed class ToolInstallPolicyTests
    {
        private static ToolResolution Missing(string name) => new(name, false, null, null, "missing");
        private static ToolResolution Found(string name) => new(name, true, "/tmp/" + name, "platform-tools", null);

        [Fact]
        public void MissingDownloadableToolIsAllowed()
        {
            var decision = ToolInstallPolicy.Evaluate(ToolNames.Scrcpy, Missing(ToolNames.Scrcpy), isWindows: false);

            Assert.True(decision.Allowed);
            Assert.Equal(ToolInstallVerdict.Allowed, decision.Verdict);
            Assert.Equal(string.Empty, decision.Message);
        }

        [Fact]
        public void UnknownNameIsRejected()
        {
            var decision = ToolInstallPolicy.Evaluate("ntool", Missing("ntool"), isWindows: false);

            Assert.False(decision.Allowed);
            Assert.Equal(ToolInstallVerdict.UnknownTool, decision.Verdict);
            Assert.Contains("ntool", decision.Message);
        }

        [Fact]
        public void WindowsIsRejectedWithExplanation()
        {
            var decision = ToolInstallPolicy.Evaluate(ToolNames.Adb, Missing(ToolNames.Adb), isWindows: true);

            Assert.False(decision.Allowed);
            Assert.Equal(ToolInstallVerdict.PlatformNotSupported, decision.Verdict);
            Assert.Contains("Windows", decision.Message);
        }

        [Fact]
        public void AlreadyAvailableToolIsRejected()
        {
            var decision = ToolInstallPolicy.Evaluate(ToolNames.Adb, Found(ToolNames.Adb), isWindows: false);

            Assert.False(decision.Allowed);
            Assert.Equal(ToolInstallVerdict.AlreadyAvailable, decision.Verdict);
            Assert.Contains("已可用", decision.Message);
        }

        [Fact]
        public void ToolWithoutUpstreamBinaryIsRejectedWithReason()
        {
            var decision = ToolInstallPolicy.Evaluate(ToolNames.Magiskboot, Missing(ToolNames.Magiskboot), isWindows: false);

            Assert.False(decision.Allowed);
            Assert.Equal(ToolInstallVerdict.NotProvisionable, decision.Verdict);
            Assert.Contains("MacOS 产物", decision.Message);
        }

        [Fact]
        public void ToolWithoutMacOsBinaryPointsAtUserLocalDirectory()
        {
            var local = Path.Combine(Path.GetTempPath(), "vtb-policy-" + Guid.NewGuid().ToString("N"));

            var decision = ToolInstallPolicy.Evaluate(
                ToolNames.Kptools, Missing(ToolNames.Kptools), isWindows: false, localToolsDirectory: local);

            Assert.False(decision.Allowed);
            Assert.Equal(ToolInstallVerdict.NotProvisionable, decision.Verdict);
            Assert.Contains(local, decision.Message);
            Assert.Contains("不支持自动下载", decision.Message);
        }
    }
}
