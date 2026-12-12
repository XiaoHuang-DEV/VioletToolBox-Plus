using System.Collections.Generic;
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
}
