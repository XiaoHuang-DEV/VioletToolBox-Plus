using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Pure-function coverage for the reboot mode normalization used by device.reboot.
/// </summary>
public sealed class RebootModesTests
{
    [Theory]
    [InlineData("system", "system")]
    [InlineData("bootloader", "bootloader")]
    [InlineData("recovery", "recovery")]
    [InlineData("edl", "edl")]
    [InlineData("fastboot", "bootloader")]
    [InlineData("fastbootd", "fastboot")]
    [InlineData("reboot bootloader", "bootloader")]
    [InlineData("reboot", "system")]
    [InlineData("  EDL  ", "edl")]
    [InlineData("REBOOT RECOVERY", "recovery")]
    [InlineData("  reboot fastbootd ", "fastboot")]
    [InlineData("REBOOT FASTBOOT", "bootloader")]
    [InlineData("FastbootD", "fastboot")]
    [InlineData("  BOOTLOADER  ", "bootloader")]
    public void NormalizeKnownModes(string input, string expected)
    {
        Assert.Equal(expected, RebootModes.Normalize(input));
    }

    [Theory]
    [InlineData("sideload")]
    [InlineData("fastbootd2")]
    [InlineData("recoveryx")]
    public void UnknownModeThrows(string input)
    {
        Assert.Throws<InvalidOperationException>(() => RebootModes.Normalize(input));
    }
}
