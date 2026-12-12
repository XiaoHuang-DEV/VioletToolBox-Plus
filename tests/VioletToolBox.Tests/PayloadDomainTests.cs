using Payload_Dumper_C_.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class DeviceCodeModelMapTests
{
    [Theory]
    [InlineData("PJZ110", "一加13")]
    [InlineData("pjz110", "一加13")]
    [InlineData("RMX3800", "真我GT6")]
    [InlineData("lemonade", "一加 9")]
    public void KnownCodeResolvesToUpstreamDisplayName(string code, string expected)
    {
        Assert.True(DeviceCodeModelMap.TryGetModel(code, out var model));
        Assert.Equal(expected, model);
    }

    [Theory]
    [InlineData("UNKNOWN-XYZ")]
    [InlineData("")]
    [InlineData(null)]
    public void UnknownCodeReturnsFalse(string? code)
    {
        Assert.False(DeviceCodeModelMap.TryGetModel(code, out _));
    }
}

public sealed class MeizuPayloadSourceTests
{
    [Fact]
    public void CleanLinkStripsQuotesBackticksAndSpaces()
    {
        Assert.Equal("https://example.com/firmware.zip",
            MeizuPayloadSource.CleanLink(" `\"https://example.com/firmware.zip\"' "));
    }

    [Theory]
    [InlineData("https://www.flyme.com/zh/download?key=abc123", true)]
    [InlineData("https://firmware-res.flyme.com/a.zip", false)]
    [InlineData("https://example.com/a.zip", false)]
    public void DetectsDownloadEntryLink(string url, bool expected)
    {
        Assert.Equal(expected, MeizuPayloadSource.IsMeizuDownloadEntryLink(url));
    }

    [Fact]
    public void DetectsFirmwareResourceLink()
    {
        Assert.True(MeizuPayloadSource.IsMeizuFirmwareResourceLink("https://firmware-res.flyme.com/ota.zip"));
        Assert.False(MeizuPayloadSource.IsMeizuFirmwareResourceLink("https://www.flyme.com/zh/download?key=x"));
    }

    [Fact]
    public void BuildHeadersCarryRefererAndSmartToolUserAgent()
    {
        var headers = MeizuPayloadSource.BuildMeizuRequestHeaders("https://www.flyme.com/firmware.html");
        Assert.Equal("https://www.flyme.com/firmware.html", headers["Referer"]);
        Assert.Contains("SmartTool", headers["User-Agent"]);
    }

    [Fact]
    public void NormalizeUrlKeepsAbsoluteHttpUrlAndBlankInput()
    {
        var normalized = MeizuPayloadSource.NormalizeUrlForRequest("https://example.com/a.zip");
        Assert.Equal("https://example.com/a.zip", normalized);
        Assert.Empty(MeizuPayloadSource.NormalizeUrlForRequest(""));
    }

    [Fact]
    public void PrepareRemoteSourceAttachesHeadersOnlyForMeizuLinks()
    {
        var entry = MeizuPayloadSource.PrepareRemoteSource("https://www.flyme.com/zh/download?key=k");
        Assert.True(entry.NeedsRedirectResolve);
        Assert.NotEmpty(entry.Headers);

        var resource = MeizuPayloadSource.PrepareRemoteSource("https://firmware-res.flyme.com/a.zip");
        Assert.False(resource.NeedsRedirectResolve);
        Assert.NotEmpty(resource.Headers);

        var plain = MeizuPayloadSource.PrepareRemoteSource("https://example.com/a.zip");
        Assert.False(plain.NeedsRedirectResolve);
        Assert.Empty(plain.Headers);
    }
}

public sealed class ZipEntryPathGuardTests
{
    [Theory]
    [InlineData("system/vendor/app.apk")]
    [InlineData("META-INF/com/android/metadata")]
    public void AcceptsNormalRelativeEntries(string name)
    {
        Assert.True(ZipEntryPathGuard.TryValidate(name, out var safe, out _));
        Assert.DoesNotContain("..", safe);
    }

    [Theory]
    [InlineData("../../evil.sh")]
    [InlineData("a/../../evil.sh")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/evil.sh")]
    [InlineData("\\\\server\\share\\evil.sh")]
    [InlineData("directory/")]
    [InlineData("a<b>.apk")]
    [InlineData("a/./b.apk")]
    [InlineData("")]
    public void RejectsTraversalAbsoluteAndInvalidEntries(string name)
    {
        Assert.False(ZipEntryPathGuard.TryValidate(name, out _, out var reason));
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }
}
