using System.Linq;
using VioletToolBox.Patch;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class RootManagerDetectorTests
{
    [Fact]
    public void DetectsKsudOnly()
    {
        var found = RootManagerDetector.Detect("ls: /data/adb/ksud", "", "");
        Assert.Single(found);
        Assert.Equal(RootManagerKind.KernelSu, found[0].Kind);
        Assert.Equal("ksud module install", found[0].InstallCommand);
    }

    [Fact]
    public void DetectsApdOnly()
    {
        var found = RootManagerDetector.Detect("", "/data/adb/apd", "");
        Assert.Single(found);
        Assert.Equal(RootManagerKind.APatch, found[0].Kind);
        Assert.Equal("apd module install", found[0].InstallCommand);
    }

    [Fact]
    public void DetectsMagiskOnly()
    {
        var found = RootManagerDetector.Detect("", "", "/data/adb/magisk.db");
        Assert.Single(found);
        Assert.Equal(RootManagerKind.Magisk, found[0].Kind);
        Assert.Equal("magisk --install-module", found[0].InstallCommand);
    }

    [Fact]
    public void MultipleManagersAreListedForUserChoice()
    {
        var found = RootManagerDetector.Detect("/data/adb/ksud", "/data/adb/apd", "/data/adb/magisk.db");
        Assert.Equal(3, found.Count);
        Assert.Contains(found, m => m.Label == RootManagerDetector.KernelSuLabel);
        Assert.Contains(found, m => m.Label == RootManagerDetector.APatchLabel);
        Assert.Contains(found, m => m.Label == RootManagerDetector.MagiskLabel);
    }

    [Fact]
    public void NoManagerReturnsEmpty()
    {
        Assert.Empty(RootManagerDetector.Detect("", "", ""));
        Assert.Empty(RootManagerDetector.Detect("permission denied", "not found", ""));
    }

    [Theory]
    [InlineData("KernelSU/SukiSU Ultra", "ksud module install")]
    [InlineData("APatch", "apd module install")]
    [InlineData("Magisk", "magisk --install-module")]
    public void LabelResolvesToDispatchCommand(string label, string command)
    {
        Assert.Equal(command, RootManagerDetector.ResolveInstallCommand(label));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("SuperSU")]
    public void UnrecognizedLabelThrows(string? label)
    {
        Assert.Throws<InvalidOperationException>(() => RootManagerDetector.ResolveInstallCommand(label));
    }
}
