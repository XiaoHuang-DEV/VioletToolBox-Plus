using System;
using System.IO;
using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Coverage for the fixed local shell entry points. The bridge never accepts a
/// caller-supplied path, command, or argument; only the bundled CMD console and
/// the system Device Manager may be launched.
/// </summary>
public sealed class ShellLaunchTests
{
    [Fact]
    public void ResolveCmdConsolePathMissingAssetReturnsEmpty()
    {
        var root = Path.Combine(Path.GetTempPath(), "vtb_shell_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            Assert.Equal(string.Empty, ShellLaunch.ResolveCmdConsolePath(root));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void ResolveCmdConsolePathBundledBatReturnsFullPathInsidePlatformTools()
    {
        var root = Path.Combine(Path.GetTempPath(), "vtb_shell_" + Guid.NewGuid().ToString("N"));
        var platformTools = Path.Combine(root, "platform-tools");
        Directory.CreateDirectory(platformTools);
        File.WriteAllText(Path.Combine(platformTools, ShellLaunch.CmdConsoleBatName), "@echo off");

        try
        {
            var bat = ShellLaunch.ResolveCmdConsolePath(root);

            Assert.False(string.IsNullOrEmpty(bat));
            Assert.EndsWith(ShellLaunch.CmdConsoleBatName, bat, StringComparison.Ordinal);
            Assert.Equal(platformTools, Path.GetDirectoryName(bat));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveCmdConsolePathBlankBaseDirectoryReturnsEmpty(string? baseDirectory)
    {
        Assert.Equal(string.Empty, ShellLaunch.ResolveCmdConsolePath(baseDirectory!));
    }

    [Fact]
    public void CreateCmdConsoleStartInfoBlankPathThrows()
    {
        Assert.Throws<InvalidOperationException>(
            () => ShellLaunch.CreateCmdConsoleStartInfo(""));
    }

    [Fact]
    public void CreateCmdConsoleStartInfoUsesShellExecuteAndBundledWorkingDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "vtb_shell_" + Guid.NewGuid().ToString("N"));
        var platformTools = Path.Combine(root, "platform-tools");
        Directory.CreateDirectory(platformTools);
        var bat = Path.Combine(platformTools, ShellLaunch.CmdConsoleBatName);
        File.WriteAllText(bat, "@echo off");

        try
        {
            var psi = ShellLaunch.CreateCmdConsoleStartInfo(bat);

            Assert.Equal(bat, psi.FileName);
            Assert.True(psi.UseShellExecute);
            Assert.Equal(platformTools, psi.WorkingDirectory);
            Assert.Equal(string.Empty, psi.Arguments);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void CreateDeviceManagerStartInfoFixedTargetElevatedVerbRunAs()
    {
        var psi = ShellLaunch.CreateDeviceManagerStartInfo(elevated: true);

        Assert.Equal(ShellLaunch.DeviceManagerFileName, psi.FileName);
        Assert.Equal(ShellLaunch.DeviceManagerArguments, psi.Arguments);
        Assert.True(psi.UseShellExecute);
        Assert.Equal("runas", psi.Verb);
    }

    [Fact]
    public void CreateDeviceManagerStartInfoFixedTargetPlainFallbackHasNoVerb()
    {
        var psi = ShellLaunch.CreateDeviceManagerStartInfo(elevated: false);

        Assert.Equal(ShellLaunch.DeviceManagerFileName, psi.FileName);
        Assert.Equal(ShellLaunch.DeviceManagerArguments, psi.Arguments);
        Assert.True(psi.UseShellExecute);
        Assert.Equal(string.Empty, psi.Verb);
    }
}
