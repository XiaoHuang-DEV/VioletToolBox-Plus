using System.Linq;
using VioletToolBox.Patch;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class HiddenRootPlanTests
{
    [Theory]
    [InlineData("zygisk-next-1.0.zip", "zygisk-next")]
    [InlineData("HMA-OSS-v2.zip", "HMA-OSS")]
    [InlineData("omk_3.0.zip", "omk")]
    [InlineData("yuri.zip", "yuri")]
    [InlineData("add-module.zip", "add")]
    public void FindZipMatchesPrefixCaseInsensitive(string fileName, string prefix)
    {
        Assert.Equal(fileName, HiddenRootModuleResolver.FindZip(prefix, fileName, "other.zip"));
    }

    [Fact]
    public void FindZipIgnoresNonZipAndUnrelatedNames()
    {
        Assert.Null(HiddenRootModuleResolver.FindZip("zygisk-next", "zygisk-next.txt", "HMA-OSS.zip"));
        Assert.Null(HiddenRootModuleResolver.FindZip(Enumerable.Empty<string>(), "omk"));
    }

    [Fact]
    public void MissingCoreModulesAreReported()
    {
        var missing = HiddenRootModuleResolver.MissingCoreModules("zygisk-next.zip", "HMA-OSS.zip", "yuri.zip");
        Assert.Contains("omk", missing);
        Assert.Contains("add", missing);
        Assert.DoesNotContain("zygisk-next", missing);
    }

    [Fact]
    public void AllCoreModulesPresentReturnsEmpty()
    {
        var names = new[] { "zygisk-next.zip", "HMA-OSS.zip", "omk.zip", "yuri.zip", "add.zip" };
        Assert.Empty(HiddenRootModuleResolver.MissingCoreModules(names));
    }

    [Fact]
    public void SukiSchemeUsesKsudInstall()
    {
        var (su, install) = HiddenRootSchemeCommand.Resolve("suki-lkm");
        Assert.Equal(HiddenRootSchemeCommand.SuC, su);
        Assert.Equal(HiddenRootSchemeCommand.KsudInstall, install);
    }

    [Fact]
    public void Alpha29SchemeUsesSuS()
    {
        var (su, install) = HiddenRootSchemeCommand.Resolve("alpha29");
        Assert.Equal(HiddenRootSchemeCommand.SuS, su);
        Assert.Equal(HiddenRootSchemeCommand.MagiskInstall, install);
    }

    [Fact]
    public void DefaultAlphaSchemeUsesSuCAndMagisk()
    {
        var (su, install) = HiddenRootSchemeCommand.Resolve("alpha28");
        Assert.Equal(HiddenRootSchemeCommand.SuC, su);
        Assert.Equal(HiddenRootSchemeCommand.MagiskInstall, install);
    }

    [Fact]
    public void FeatureConfigSequenceCarriesSwapAndVerifyMarkers()
    {
        var seq = SukiSuFeatureConfig.ReplaceSequence();
        Assert.Contains("cp /data/local/tmp/.feature_config", seq);
        Assert.Contains("mv -f /data/adb/ksu/.feature_config.tmp", seq);
        Assert.Contains("feature_config_replace_ok", seq);
    }

    private static readonly string[] TwoSchemes = { "alpha28", "suki-lkm" };
    private static readonly string[] UnknownScheme = { "unknown" };
    private static readonly string[] AlphaScheme = { "alpha28" };
    private static readonly string[] GkiScheme = { "suki_gki" };

    [Fact]
    public void SchemePolicyRequiresExactlyOneKnownScheme()
    {
        Assert.NotNull(HiddenRootSchemePolicy.Validate(Array.Empty<string>()));
        Assert.NotNull(HiddenRootSchemePolicy.Validate(TwoSchemes));
        Assert.NotNull(HiddenRootSchemePolicy.Validate(UnknownScheme));
        Assert.Null(HiddenRootSchemePolicy.Validate(AlphaScheme));
        Assert.Null(HiddenRootSchemePolicy.Validate(GkiScheme));
    }

    [Fact]
    public void SchemePolicyFlagsGkiOnly()
    {
        Assert.True(HiddenRootSchemePolicy.IsGkiScheme("suki-gki"));
        Assert.True(HiddenRootSchemePolicy.IsGkiScheme("SUKI_GKI"));
        Assert.False(HiddenRootSchemePolicy.IsGkiScheme("suki-lkm"));
        Assert.Contains("安卓 12", HiddenRootSchemePolicy.GkiWarning);
    }
}
