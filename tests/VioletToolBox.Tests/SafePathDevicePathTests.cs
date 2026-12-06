using System.IO;
using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class SafePathDevicePathTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "violet-safe-device-tests");

    [Theory]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData(@"\\.\C:\Windows\Temp\x")]
    [InlineData(@"\\./PhysicalDrive0")]
    public void ValidateOutputDirectory_RejectsDeviceNamespacePaths(string path)
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => SafePath.ValidateUserOutputDirectory(path));
        Assert.Contains("Device namespace", ex.Message);
    }

    [Theory]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData(@"\\.\C:\Windows\Temp\x")]
    public void ValidateOutputFile_RejectsDeviceNamespacePaths(string path)
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => SafePath.ValidateUserOutputFile(path));
        Assert.Contains("Device namespace", ex.Message);
    }

    [Fact]
    public void ValidateOutputDirectory_AcceptsExtendedLengthPrefix()
    {
        if (!OperatingSystem.IsWindows())
        {
            // Extended-length Windows paths cannot be validated on a non-Windows host; covered by the Windows run.
            return;
        }

        // \\?\ keeps the existing extended-length semantics and must not be rejected as a device path.
        var result = SafePath.ValidateUserOutputDirectory(@"\\?\C:\Temp\safe-device-check");
        Assert.Equal(@"C:\Temp\safe-device-check", result, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void CombineUnderRoot_AcceptsNormalRelativePath()
    {
        var result = SafePath.CombineUnderRoot(Root, "super.img");
        Assert.StartsWith(Path.GetFullPath(Root), result, StringComparison.OrdinalIgnoreCase);
    }
}
