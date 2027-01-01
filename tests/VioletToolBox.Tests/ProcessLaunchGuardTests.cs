using System.Diagnostics;
using VioletToolBox.Bridge;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Covers the shared process launch wrapper: start failures surface a Chinese structured
/// error without leaking the executable path or the native .NET exception text.
/// </summary>
public sealed class ProcessLaunchGuardTests
{
    [Fact]
    public void MissingExecutableReturnsChineseStructuredError()
    {
        const string fakePath = "/nonexistent/violettoolbox-no-such-tool-xyz";
        var psi = new ProcessStartInfo(fakePath, "--help")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        var ex = Assert.Throws<InvalidOperationException>(() => ProcessLaunchGuard.Start(psi));

        Assert.Equal(ProcessLaunchGuard.LaunchFailureMessage, ex.Message);
        Assert.DoesNotContain(fakePath, ex.Message);
        Assert.NotNull(ex.InnerException);
    }

    [Fact]
    public void NullStartInfoIsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => ProcessLaunchGuard.Start((ProcessStartInfo)null!));
    }
}
