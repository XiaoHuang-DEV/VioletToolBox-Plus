using System;
using WpfApp1.Ouga;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class OugaAfterSalesModePolicyTests
{
    [Theory]
    [InlineData("fb", false, false)]
    [InlineData("fbd", true, false)]
    [InlineData("brick", true, true)]
    public void ExplicitModeMatchesFrontendFlags(string mode, bool fbdMode, bool autoBrickRecovery)
    {
        var result = OugaAfterSalesModePolicy.Resolve(
            mode, fbdMode, autoBrickRecovery, autoReboot: false,
            fbdModeSpecified: true, autoBrickRecoverySpecified: true);

        Assert.Equal(fbdMode, result.FbdMode);
        Assert.Equal(autoBrickRecovery, result.AutoBrickRecovery);
        Assert.Equal(autoBrickRecovery, result.AutoReboot);
    }

    [Fact]
    public void ExplicitModeWithoutLegacyFlagsStillDispatches()
    {
        var result = OugaAfterSalesModePolicy.Resolve("brick", false, false, false);

        Assert.True(result.FbdMode);
        Assert.True(result.AutoBrickRecovery);
        Assert.True(result.AutoReboot);
    }

    [Theory]
    [InlineData("fb", true, false, "fbdMode")]
    [InlineData("fbd", false, false, "fbdMode")]
    [InlineData("brick", false, true, "fbdMode")]
    [InlineData("fb", false, true, "autoBrickRecovery")]
    [InlineData("fbd", true, true, "autoBrickRecovery")]
    [InlineData("brick", true, false, "autoBrickRecovery")]
    public void ConflictingLegacyFlagRejects(string mode, bool fbdMode, bool autoBrickRecovery, string field)
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            OugaAfterSalesModePolicy.Resolve(
                mode, fbdMode, autoBrickRecovery, autoReboot: false,
                fbdModeSpecified: true, autoBrickRecoverySpecified: true));

        Assert.Contains(field, ex.Message);
    }

    [Fact]
    public void InvalidExplicitModeRejects()
    {
        Assert.Throws<InvalidOperationException>(() =>
            OugaAfterSalesModePolicy.Resolve("invalid", false, false, false));
    }

    [Fact]
    public void LegacyBooleansApplyWhenExplicitModeAbsent()
    {
        var autoBrick = OugaAfterSalesModePolicy.Resolve("", false, true, false);
        Assert.True(autoBrick.FbdMode);
        Assert.True(autoBrick.AutoBrickRecovery);
        Assert.True(autoBrick.AutoReboot);

        var plain = OugaAfterSalesModePolicy.Resolve("", false, false, false);
        Assert.False(plain.FbdMode);
        Assert.False(plain.AutoBrickRecovery);
        Assert.False(plain.AutoReboot);
    }
}
