using System;
using VioletToolBox.Patch;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class AutoRootKernelParserTests
{
    [Theory]
    [InlineData("5.10.198-android13-...", "boot", false)]
    [InlineData("4.19.313-android12-...", "boot", true)]
    [InlineData("5.4.210-android13-...", "boot", true)]
    [InlineData("5.15.141-android14-...", "init_boot", false)]
    [InlineData("6.1.57-android14-...", "init_boot", false)]
    [InlineData("6.6.30-android15-...", "init_boot", false)]
    public void KernelVersionMapsPartitionAndAlphaFallback(string uname, string partition, bool onlyAlpha)
    {
        var info = AutoRootKernelParser.Parse(uname);
        Assert.Equal(partition, info.PartitionName);
        Assert.Equal(onlyAlpha, info.OnlyAlphaSupported);
    }

    [Fact]
    public void KernelBetween510And515IsRejected()
    {
        Assert.Throws<NotSupportedException>(() => AutoRootKernelParser.Parse("5.12.0-android13"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("unknown-kernel")]
    [InlineData("release")]
    public void UnparseableKernelThrows(string? uname)
    {
        Assert.Throws<InvalidOperationException>(() => AutoRootKernelParser.Parse(uname));
    }

    [Theory]
    [InlineData("6.1.57-android14-foo", "android14-6.1")]
    [InlineData("5.15.141-android14-x", "android14-5.15")]
    [InlineData("5.10.198-android13-y", "android13-5.10")]
    public void KmiIsBuiltFromAndroidTokenAndVersion(string uname, string expected)
    {
        Assert.Equal(expected, AutoRootKernelParser.ParseKmi(uname));
    }

    [Theory]
    [InlineData("android14-6.1", true)]
    [InlineData("android12-5.10", true)]
    [InlineData("android14", false)]
    [InlineData("6.1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("android14-6.1-extra", false)]
    public void KmiShapeValidation(string? kmi, bool expected)
    {
        Assert.Equal(expected, AutoRootKernelParser.IsValidKmi(kmi));
    }

    [Fact]
    public void KmiWithoutAndroidTokenThrows()
    {
        Assert.Throws<InvalidOperationException>(() => AutoRootKernelParser.ParseKmi("6.1.57-generic"));
    }
}
