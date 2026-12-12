using System;
using System.Text;
using OplusEdlTool.Services;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Pure OCDT image structure guards: 8MB MTK and 128KB Qualcomm layouts, header bytes,
/// config round-trip through geyixue, and OSIG placement. No file or device access.
/// </summary>
public sealed class OcdtGeneratorTests
{
    [Fact]
    public void Build128KbHasExactLengthHeaderAndTwoOsigCopies()
    {
        var img = OcdtGenerator.Build128Kb(20828, "standard", osigData: null);

        Assert.Equal(128 * 1024, img.Length);
        Assert.Equal("TDCO", Encoding.ASCII.GetString(img, 0, 4));
        Assert.Equal(0x10u, BitConverter.ToUInt32(img, 8));
        Assert.Equal(0x34u, BitConverter.ToUInt32(img, 12));

        var config = OcdtAnalyzer.GeyixueDecrypt(img.AsSpan(0x10, 52).ToArray());
        Assert.Equal(20828, config[0] | (config[1] << 8));

        Assert.Equal("OSIG", Encoding.ASCII.GetString(img, 0x1000, 4));
        Assert.Equal("OSIG", Encoding.ASCII.GetString(img, 0x2000, 4));
    }

    [Fact]
    public void Build8MbHasExactLengthHeaderAndNoOsigForNonLegacyMtk()
    {
        var img = OcdtGenerator.Build8Mb(20828, "standard", strId: "LE2100", osigBackup: null);

        Assert.Equal(8 * 1024 * 1024, img.Length);
        Assert.Equal("TDCO", Encoding.ASCII.GetString(img, 0, 4));
        Assert.Equal(0x10u, BitConverter.ToUInt32(img, 8));
        Assert.Equal(0x34u, BitConverter.ToUInt32(img, 12));
        Assert.NotEqual("OSIG", Encoding.ASCII.GetString(img, 0x1000, 4));
    }

    [Fact]
    public void Build8MbLegacyMtkPlacesOsigBlock()
    {
        var img = OcdtGenerator.Build8Mb(20001, "standard", strId: "PDYM20", osigBackup: null);
        Assert.Equal("OSIG", Encoding.ASCII.GetString(img, 0x1000, 4));
    }

    [Fact]
    public void Fill02ConfigRoundTripsMarkers()
    {
        var config = OcdtGenerator.BuildConfig(20828, null, "fill02");
        var plain = OcdtAnalyzer.GeyixueDecrypt(config);
        Assert.Equal(0x02, plain[2]);
        Assert.Equal(0x02, plain[6]);
        Assert.Equal(0x02, plain[10]);
    }

    [Fact]
    public void StandardConfigProjectIdRoundTrips()
    {
        var config = OcdtGenerator.BuildConfig(20828, null, "standard");
        var plain = OcdtAnalyzer.GeyixueDecrypt(config);
        Assert.Equal(20828, plain[0] | (plain[1] << 8));
        Assert.Equal(20828, plain[4] | (plain[5] << 8));
        Assert.Equal(20828, plain[8] | (plain[9] << 8));
    }

    [Fact]
    public void Generated128KbAnalyzesBack()
    {
        var img = OcdtGenerator.Build128Kb(20828, "standard", osigData: null);
        var r = OcdtAnalyzer.Analyze(img, img.LongLength);
        Assert.True(r.ProjectIdsMatch);
        Assert.Equal(20828, r.ProjectId1);
        Assert.Equal("standard", r.Variant);
    }
}
