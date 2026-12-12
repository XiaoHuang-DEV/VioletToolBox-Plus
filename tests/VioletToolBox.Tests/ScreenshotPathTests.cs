using System;
using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Capture names cross two filesystems and an adb command line, so the timestamp
/// format and the reserved prefixes are the parts worth pinning down.
/// </summary>
public sealed class ScreenshotPathTests
{
    private static readonly DateTime Moment = new(2026, 12, 13, 9, 5, 7, DateTimeKind.Local);

    [Fact]
    public void RemotePathSitsOnTheSharedStorageRoot()
    {
        Assert.Equal("/sdcard/VioletToolBox-shot-20261213-090507.png", ScreenshotPath.Remote(Moment));
    }

    [Fact]
    public void LocalFileNameCarriesNoDirectory()
    {
        var name = ScreenshotPath.LocalFileName(Moment);
        Assert.Equal("screenshot-20261213-090507.png", name);
        Assert.DoesNotContain("/", name);
        Assert.DoesNotContain("\\", name);
    }

    [Fact]
    public void BothNamesShareTheSameStamp()
    {
        var remote = ScreenshotPath.Remote(Moment);
        var local = ScreenshotPath.LocalFileName(Moment);
        var stamp = "20261213-090507";
        Assert.Contains(ScreenshotPath.RemotePrefix + stamp, remote, StringComparison.Ordinal);
        Assert.Contains(ScreenshotPath.LocalPrefix + stamp, local, StringComparison.Ordinal);
    }

    [Fact]
    public void StampIsInvariantAcrossCultures()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("th-TH");
            Assert.Equal("/sdcard/VioletToolBox-shot-20261213-090507.png", ScreenshotPath.Remote(Moment));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }
}
