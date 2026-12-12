using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class RebootExtraCommandsTests
{
    [Fact]
    public void SideloadIsAdbTransportWithoutConfirmWord()
    {
        Assert.True(RebootExtraCommands.TryGet("sideload", out var cmd));
        Assert.Equal(RebootExtraTransport.Adb, cmd.Transport);
        Assert.Equal("reboot sideload", cmd.Arguments);
        Assert.Null(cmd.ConfirmWord);
    }

    [Fact]
    public void OemEdlIsFastbootTransportWithOemEdlConfirm()
    {
        Assert.True(RebootExtraCommands.TryGet("oem-edl", out var cmd));
        Assert.Equal(RebootExtraTransport.Fastboot, cmd.Transport);
        Assert.Equal("oem edl", cmd.Arguments);
        Assert.Equal("OEM-EDL", cmd.ConfirmWord);
    }

    [Fact]
    public void PoweroffIsAdbTransportWithPoweroffConfirm()
    {
        Assert.True(RebootExtraCommands.TryGet("poweroff", out var cmd));
        Assert.Equal(RebootExtraTransport.Adb, cmd.Transport);
        Assert.Equal("shell reboot -p", cmd.Arguments);
        Assert.Equal("POWEROFF", cmd.ConfirmWord);
    }

    [Theory]
    [InlineData("reboot")]
    [InlineData("shell")]
    [InlineData("")]
    [InlineData(null)]
    public void UnknownKeyIsRejected(string? key)
    {
        Assert.False(RebootExtraCommands.TryGet(key, out _));
    }
}

public sealed class WirelessDebugEndpointTests
{
    [Fact]
    public void ParsesColonSeparatedIpv4AndPort()
    {
        Assert.True(WirelessDebugEndpoint.TryParse("192.168.1.10:5555", out var ip, out var port, out _));
        Assert.Equal("192.168.1.10", ip);
        Assert.Equal(5555, port);
    }

    [Fact]
    public void ParsesSpaceSeparatedForm()
    {
        Assert.True(WirelessDebugEndpoint.TryParse("10.0.0.2 5555", out var ip, out var port, out _));
        Assert.Equal("10.0.0.2", ip);
        Assert.Equal(5555, port);
    }

    [Theory]
    [InlineData("")]
    [InlineData("192.168.1.10")]
    [InlineData("256.0.0.1:5555")]
    [InlineData("192.168.1.10:0")]
    [InlineData("192.168.1.10:99999")]
    [InlineData("not-an-ip:5555")]
    public void RejectsMalformedInput(string input)
    {
        Assert.False(WirelessDebugEndpoint.TryParse(input, out _, out _, out var reason));
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }
}

public sealed class FastbootSlotTests
{
    [Theory]
    [InlineData("a", "b")]
    [InlineData("b", "a")]
    [InlineData("A", "b")]
    [InlineData("B", "a")]
    public void OppositeFlipsValidSlot(string current, string expected)
    {
        Assert.Equal(expected, FastbootSlot.Opposite(current));
    }

    [Theory]
    [InlineData("c")]
    [InlineData("")]
    [InlineData(null)]
    public void OppositeThrowsForInvalidSlot(string? current)
    {
        Assert.Throws<System.InvalidOperationException>(() => FastbootSlot.Opposite(current));
    }

    [Theory]
    [InlineData("a", true)]
    [InlineData("b", true)]
    [InlineData("c", false)]
    [InlineData("", false)]
    public void ValidatesOnlyAb(string slot, bool expected)
    {
        Assert.Equal(expected, FastbootSlot.IsValid(slot));
    }
}
