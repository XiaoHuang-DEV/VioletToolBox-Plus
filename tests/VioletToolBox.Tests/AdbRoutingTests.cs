using System.Collections.Generic;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class AdbRoutingTests
{
    [Fact]
    public void WithSerial_PrefixesSelectedDevice()
    {
        Assert.Equal("-s ABC123 shell ls /sdcard", AdbInvocation.WithSerial("ABC123", "shell ls /sdcard"));
    }

    [Fact]
    public void WithSerial_TrimsSerial()
    {
        Assert.Equal("-s ABC123 push a b", AdbInvocation.WithSerial("  ABC123 ", "push a b"));
    }

    [Fact]
    public void WithSerial_EmptySerial_KeepsCommandUntouched()
    {
        Assert.Equal("reboot system", AdbInvocation.WithSerial(null, "reboot system"));
        Assert.Equal("reboot system", AdbInvocation.WithSerial("", "reboot system"));
        Assert.Equal("reboot system", AdbInvocation.WithSerial("   ", "reboot system"));
    }

    [Fact]
    public void Pick_NoDevice_ReturnsNull()
    {
        Assert.Null(AdbInvocation.Pick("ABC123", new List<string>()));
    }

    [Fact]
    public void Pick_SingleDevice_WinsOverSelection()
    {
        Assert.Equal("ONLY", AdbInvocation.Pick("OTHER", new List<string> { "ONLY" }));
    }

    [Fact]
    public void Pick_MultipleDevices_UsesConnectedSelection()
    {
        var connected = new List<string> { "AAA", "BBB", "CCC" };
        Assert.Equal("BBB", AdbInvocation.Pick("BBB", connected));
    }

    [Fact]
    public void Pick_MultipleDevices_StaleSelection_ReturnsNull()
    {
        var connected = new List<string> { "AAA", "BBB" };
        Assert.Null(AdbInvocation.Pick("GONE", connected));
        Assert.Null(AdbInvocation.Pick(null, connected));
    }

    // ── Fastboot device parsing ──

    [Fact]
    public void ParseFastbootSerials_SingleDevice()
    {
        var serials = AdbInvocation.ParseFastbootSerials("ABC123 fastboot");
        Assert.Equal(new List<string> { "ABC123" }, serials);
    }

    [Fact]
    public void ParseFastbootSerials_MultipleDevices()
    {
        var output = "AAA111 fastboot\r\nBBB222 fastboot\nCCC333 fastboot";
        Assert.Equal(new List<string> { "AAA111", "BBB222", "CCC333" }, AdbInvocation.ParseFastbootSerials(output));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \r\n  \t ")]
    public void ParseFastbootSerials_BlankInput_ReturnsEmpty(string? output)
    {
        Assert.Empty(AdbInvocation.ParseFastbootSerials(output));
    }

    [Fact]
    public void ParseFastbootSerials_SkipsHeaderAndMalformedLines()
    {
        var output =
            "List of devices attached\n" +
            "onlyserial\n" +
            "AAA111 offline\n" +
            "\r\n" +
            "BBB222 fastboot\n";
        Assert.Equal(new List<string> { "BBB222" }, AdbInvocation.ParseFastbootSerials(output));
    }

    [Fact]
    public void ParseFastbootSerials_StateIsCaseInsensitive()
    {
        var serials = AdbInvocation.ParseFastbootSerials("ABC123 FASTBOOT");
        Assert.Equal(new List<string> { "ABC123" }, serials);
    }

    // ── Fastboot selection fallback (shared Pick rule) ──

    [Fact]
    public void FastbootPick_SingleDevice_IgnoresSelection()
    {
        Assert.Equal("ONLY", AdbInvocation.Pick("OTHER", new List<string> { "ONLY" }));
    }

    [Fact]
    public void FastbootPick_MultipleDevices_UsesSelectedConnectedSerial()
    {
        var connected = new List<string> { "FB001", "FB002", "FB003" };
        Assert.Equal("FB002", AdbInvocation.Pick("FB002", connected));
    }

    [Fact]
    public void FastbootPick_MultipleDevices_NoSelection_ReturnsNull()
    {
        var connected = new List<string> { "FB001", "FB002" };
        Assert.Null(AdbInvocation.Pick(null, connected));
        Assert.Null(AdbInvocation.Pick("   ", connected));
    }

    [Fact]
    public void FastbootPick_MultipleDevices_StaleSelection_ReturnsNull()
    {
        var connected = new List<string> { "FB001", "FB002" };
        Assert.Null(AdbInvocation.Pick("GONE", connected));
    }
}
