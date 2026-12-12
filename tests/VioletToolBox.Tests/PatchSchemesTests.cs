using VioletToolBox.Patch;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class PatchSchemesTests
{
    [Theory]
    [InlineData("APatch", true)]
    [InlineData("FolkPatch", true)]
    [InlineData("KernelSU LKM", false)]
    [InlineData("SukiSU LKM", false)]
    [InlineData("Alpha", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void KernelPatchSchemeClassification(string? scheme, bool expected)
    {
        Assert.Equal(expected, PatchScheme.IsKernelPatchScheme(scheme));
    }

    [Theory]
    [InlineData("KernelSU LKM", true)]
    [InlineData("SukiSU LKM", true)]
    [InlineData("ReSukiSU LKM", true)]
    [InlineData("APatch", false)]
    [InlineData("Alpha", false)]
    public void LkmSchemeClassification(string? scheme, bool expected)
    {
        Assert.Equal(expected, PatchScheme.IsLkmPatchScheme(scheme));
    }

    [Fact]
    public void EmptySchemeNormalizesToAlpha()
    {
        Assert.Equal(PatchScheme.Alpha, PatchScheme.Normalize(""));
        Assert.Equal(PatchScheme.Alpha, PatchScheme.Normalize(null));
        Assert.True(PatchScheme.IsAlphaScheme(null));
    }

    [Theory]
    [InlineData("KernelSU LKM", "KernelSU_v3.3.0.apk", "KernelSU Manager 3.3.0")]
    [InlineData("SukiSU LKM", "SukiSU_v4.2.0.apk", "SukiSU Ultra 4.2.0")]
    [InlineData("ReSukiSU LKM", "ReSukiSU.apk", "ReSukiSU Manager 4.1.0 (35045)")]
    [InlineData("APatch", "APatch.apk", "APatch 11219")]
    [InlineData("FolkPatch", "FolkPatch.apk", "FolkPatch 5.0")]
    [InlineData("Alpha", "Alpha28103.apk", "Magisk Alpha 28103")]
    [InlineData("", "Alpha28103.apk", "Magisk Alpha 28103")]
    public void ManagerCatalogResolvesScheme(string scheme, string fileName, string displayName)
    {
        var info = RootManagerCatalog.Resolve(scheme);
        Assert.Equal(fileName, info.FileName);
        Assert.Equal(displayName, info.DisplayName);
        Assert.False(string.IsNullOrWhiteSpace(info.DownloadUrl));
    }

    [Fact]
    public void ManagerUrlsAreUpstreamConstantsNotInvented()
    {
        Assert.Equal("https://violettool.top/autoroot/KernelSU_v3.3.0.apk", RootManagerInfo.KernelSuManagerDownloadUrl);
        Assert.Equal("https://violettool.top/autoroot/SukiSU_v4.2.0.apk", RootManagerInfo.SukiSuManagerDownloadUrl);
        Assert.Equal("https://violettool.top/autoroot/Alpha28103.apk", RootManagerInfo.AlphaManagerDownloadUrl);
        Assert.Equal(6, RootManagerCatalog.All().Count);
    }
}
