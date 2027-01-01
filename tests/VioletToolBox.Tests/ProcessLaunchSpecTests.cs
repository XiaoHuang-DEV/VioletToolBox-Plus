using VioletToolBox.Core.Platform;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Covers the platform-neutral process launch carrier and its mapping to start info.
/// </summary>
public sealed class ProcessLaunchSpecTests
{
    [Fact]
    public void ToStartInfoCarriesFileNameArgumentsAndWorkingDirectory()
    {
        var spec = new ProcessLaunchSpec
        {
            FileName = "adb",
            Arguments = "devices",
            WorkingDirectory = "/work"
        };

        var psi = spec.ToStartInfo();

        Assert.Equal("adb", psi.FileName);
        Assert.Equal("devices", psi.Arguments);
        Assert.Equal("/work", psi.WorkingDirectory);
        Assert.False(psi.UseShellExecute);
    }

    [Fact]
    public void CreateNoWindowIsOnlyAppliedOnWindows()
    {
        var spec = new ProcessLaunchSpec { FileName = "adb", CreateNoWindow = true };

        var psi = spec.ToStartInfo();

        Assert.Equal(PlatformInfo.IsWindows, psi.CreateNoWindow);
    }

    [Fact]
    public void UseShellExecuteIsPreserved()
    {
        var spec = new ProcessLaunchSpec { FileName = "cmd", UseShellExecute = true };

        Assert.True(spec.ToStartInfo().UseShellExecute);
    }
}
