using System;
using System.IO;
using VioletToolBox.Core.Platform;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Covers the platform facts the rest of the bridge reads from <see cref="PlatformInfo"/>.
/// These tests run on the host build; the Windows-only branches are pinned by the
/// platform-specific builds in the release gates.
/// </summary>
public sealed class PlatformInfoTests
{
    [Fact]
    public void HostDetectsRunningOs()
    {
        Assert.Equal(OperatingSystem.IsWindows(), PlatformInfo.IsWindows);
        Assert.Equal(OperatingSystem.IsMacOS(), PlatformInfo.IsMacOS);
        Assert.Equal(OperatingSystem.IsLinux(), PlatformInfo.IsLinux);
    }

    [Fact]
    public void ExecutableSuffixIsEmptyOnNonWindows()
    {
        if (PlatformInfo.IsWindows) return;

        Assert.Equal(string.Empty, PlatformInfo.ExecutableSuffix);
        Assert.Equal("adb", PlatformInfo.ToolFileName("adb"));
    }

    [Fact]
    public void ApplicationRootDirectoryIsFullPathWithoutTrailingSeparator()
    {
        var root = PlatformInfo.ApplicationRootDirectory;

        Assert.False(string.IsNullOrWhiteSpace(root));
        Assert.Equal(Path.GetFullPath(root), root);
        Assert.False(root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void LocalDataDirectoryIsResolvedOnLinux()
    {
        var dataRoot = PlatformInfo.LocalDataDirectory;

        Assert.False(string.IsNullOrWhiteSpace(dataRoot));
        if (PlatformInfo.IsLinux)
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (!string.IsNullOrWhiteSpace(xdg))
            {
                Assert.Equal(xdg, dataRoot);
            }
            else
            {
                Assert.EndsWith(Path.Combine(".local", "share"), dataRoot, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void CombineRootAppendsSegmentsToApplicationRoot()
    {
        var combined = PlatformInfo.CombineRoot("platform-tools", "adb");

        Assert.Equal(Path.Combine(PlatformInfo.ApplicationRootDirectory, "platform-tools", "adb"), combined);
    }
}
