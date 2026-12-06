using System;
using System.IO;
using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class SafePathTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "violet-safe-path-tests");

    [Theory]
    [InlineData("../evil.img")]
    [InlineData("..\\..\\evil.img")]
    [InlineData("/etc/passwd")]
    [InlineData(@"C:\Windows\evil.exe")]
    [InlineData(@"\\server\share\evil.img")]
    [InlineData("sub/../../evil.img")]
    [InlineData("file.img:stream")]
    [InlineData("CON")]
    [InlineData("CON.txt")]
    [InlineData("nul.img")]
    [InlineData("COM1")]
    [InlineData("trailing.")]
    [InlineData("trailing ")]
    public void CombineUnderRootRejectsUnsafeNames(string relativeName)
    {
        if (!OperatingSystem.IsWindows() && relativeName.Contains('\\'))
        {
            // Backslash is a literal character outside Windows; this case is covered by the Windows run.
            return;
        }

        Assert.Throws<InvalidOperationException>(() => SafePath.CombineUnderRoot(Root, relativeName));
    }

    [Theory]
    [InlineData("super.img")]
    [InlineData("sub/boot.img")]
    [InlineData("nested/folder/file.bin")]
    public void CombineUnderRootAcceptsSafeRelativePaths(string relativeName)
    {
        var result = SafePath.CombineUnderRoot(Root, relativeName);
        Assert.StartsWith(Path.GetFullPath(Root), result, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a..b")]
    [InlineData("boot;reboot")]
    [InlineData("partition name")]
    [InlineData("CON")]
    [InlineData("system$")]
    public void ValidatePartitionNameRejectsUnsafeValues(string partitionName)
    {
        Assert.Throws<InvalidOperationException>(() => SafePath.ValidatePartitionName(partitionName));
    }

    [Theory]
    [InlineData("super")]
    [InlineData("boot_a")]
    [InlineData("system_ext")]
    [InlineData("vbmeta_system")]
    public void ValidatePartitionNameAcceptsCommonPartitions(string partitionName)
    {
        Assert.Equal(partitionName, SafePath.ValidatePartitionName(partitionName));
    }
}
