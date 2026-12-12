using System;
using System.Text;
using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// The DNS repair runs elevated and rewrites every physical adapter, so the script
/// and the elevation flags are the whole contract; a typo there silently breaks the
/// user's DNS instead of failing loudly.
/// </summary>
public sealed class NetworkRepairTests
{
    [Fact]
    public void ScriptOnlyTouchesUpPhysicalAdapters()
    {
        Assert.Contains("Get-NetAdapter", NetworkRepair.Script, StringComparison.Ordinal);
        Assert.Contains("\"Up\"", NetworkRepair.Script.Replace("'", "\"", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("-not $_.Virtual", NetworkRepair.Script, StringComparison.Ordinal);
        Assert.Contains("ipconfig /flushdns", NetworkRepair.Script, StringComparison.Ordinal);
    }

    [Fact]
    public void ScriptWritesEveryAdvertisedResolver()
    {
        foreach (var server in NetworkRepair.Servers)
            Assert.Contains(server, NetworkRepair.Script, StringComparison.Ordinal);
    }

    [Fact]
    public void EncodedCommandRoundTripsToScript()
    {
        var decoded = Encoding.Unicode.GetString(Convert.FromBase64String(NetworkRepair.EncodeScript()));
        Assert.Equal(NetworkRepair.Script, decoded);
    }

    [Fact]
    public void StartInfoRequestsElevationAndHidesTheWindow()
    {
        var info = NetworkRepair.CreateStartInfo();
        Assert.Equal("powershell.exe", info.FileName, ignoreCase: true);
        Assert.True(info.UseShellExecute);
        Assert.Equal("runas", info.Verb, ignoreCase: true);
        Assert.Equal(System.Diagnostics.ProcessWindowStyle.Hidden, info.WindowStyle);
        Assert.Contains("-EncodedCommand " + NetworkRepair.EncodeScript(), info.Arguments, StringComparison.Ordinal);
        Assert.Contains("-ExecutionPolicy Bypass", info.Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void ConfirmWordMatchesBridgeGate()
    {
        Assert.Equal("NETWORK-REPAIR", NetworkRepair.ConfirmWord);
    }
}
