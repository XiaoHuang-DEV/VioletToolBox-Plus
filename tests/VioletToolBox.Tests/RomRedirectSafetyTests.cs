using System;
using Payload_Dumper_C_.Core;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Locks the admission rules applied to Meizu resolver answers: vendor-domain
/// redirects pass, everything else is rejected before the downloader sees it.
/// </summary>
public sealed class RomRedirectSafetyTests
{
    private static readonly Uri Entry = new("https://www.flyme.com/zh/download?key=abc");

    [Theory]
    [InlineData("https://firmware-res.flyme.com/16th/update.zip")]
    [InlineData("https://download.meizu.com/ota/flyme.zip")]
    [InlineData("http://flyme.com/update.zip")]
    public void MeizuRedirectAcceptsVendorHosts(string target)
    {
        var resolved = RomRedirectSafety.ValidateMeizuRedirect(Entry, new Uri(target));

        Assert.Equal(target, resolved.ToString());
    }

    [Theory]
    [InlineData("https://evil.example.com/update.zip")]
    [InlineData("https://flyme.com.evil.example/update.zip")]
    [InlineData("ftp://firmware-res.flyme.com/update.zip")]
    public void MeizuRedirectRejectsForeignTargets(string target)
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => RomRedirectSafety.ValidateMeizuRedirect(Entry, new Uri(target)));

        Assert.Contains("已拒绝", ex.Message);
    }

    [Fact]
    public void ResolvedDownloadRejectsInternalAddress()
    {
        Assert.Throws<InvalidOperationException>(
            () => RomRedirectSafety.ValidateResolvedDownload(new Uri("http://127.0.0.1/update.zip")));
        Assert.Throws<InvalidOperationException>(
            () => RomRedirectSafety.ValidateResolvedDownload(new Uri("http://192.168.1.10/update.zip")));
    }

    [Fact]
    public void ResolvedDownloadAcceptsPublicMirror()
    {
        var resolved = RomRedirectSafety.ValidateResolvedDownload(new Uri("https://cdn.example.com/update.zip"));

        Assert.Equal("cdn.example.com", resolved.Host);
    }
}
