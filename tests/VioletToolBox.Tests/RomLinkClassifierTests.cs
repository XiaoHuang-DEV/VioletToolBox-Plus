using WpfApp1.Rom;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Pure classification coverage for Meizu firmware links (ROM-03): entry-page
/// detection, unsigned firmware-res rejection and direct-link preference.
/// </summary>
public sealed class RomLinkClassifierTests
{
    [Theory]
    [InlineData("https://www.flyme.com/zh/download?key=abc123", true)]
    [InlineData("https://flyme.com/zh/download?key=", true)]
    [InlineData("https://example.com/firmware.zip", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsMeizuDownloadEntryLink_MatchesOnlyEntryPages(string? url, bool expected)
    {
        Assert.Equal(expected, RomLinkClassifier.IsMeizuDownloadEntryLink(url));
    }

    [Theory]
    [InlineData("https://firmware-res.flyme.com/ota/firmware.zip", true)]
    [InlineData("https://firmware-res.flyme.com/ota/firmware.zip?auth_key=xyz", false)]
    [InlineData("https://cdn.example.com/firmware.zip", false)]
    [InlineData("", false)]
    public void IsMeizuUnsignedFirmwareLink_DetectsUnSignedOnly(string? url, bool expected)
    {
        Assert.Equal(expected, RomLinkClassifier.IsMeizuUnsignedFirmwareLink(url));
    }

    [Fact]
    public void PreferMeizuDirectLink_SkipsEntryAndUnsigned_ChoosesDirect()
    {
        var direct = "https://fs.meizu.com/firmware/full.zip";
        var picked = RomLinkClassifier.PreferMeizuDirectLink(new[]
        {
            "https://www.flyme.com/zh/download?key=entry",
            "https://firmware-res.flyme.com/ota/unsigned.zip",
            direct
        });

        Assert.Equal(direct, picked);
    }

    [Fact]
    public void PreferMeizuDirectLink_FallsBackToFirst_WhenAllFiltered()
    {
        var entry = "https://www.flyme.com/zh/download?key=entry";
        var picked = RomLinkClassifier.PreferMeizuDirectLink(new[]
        {
            entry,
            "https://firmware-res.flyme.com/ota/unsigned.zip"
        });

        Assert.Equal(entry, picked);
    }

    [Fact]
    public void PreferMeizuDirectLink_IgnoresEmptyAndWhitespaceInput()
    {
        Assert.Null(RomLinkClassifier.PreferMeizuDirectLink(new string?[] { "", "  ", null }));
    }
}
