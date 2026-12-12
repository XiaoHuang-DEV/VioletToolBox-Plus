using System;
using System.Collections.Generic;
using WpfApp1.Ouga;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class RomVersionSelectorTests
{
    [Fact]
    public void HighestSemverWinsRegardlessOfListOrder()
    {
        var versions = new List<string> { "14.0.0", "15.0.0", "13.2.1" };
        Assert.Equal("15.0.0", RomVersionSelector.SelectLatest(versions));
    }

    [Fact]
    public void StableTrackOutranksEnterpriseAtSameVersion()
    {
        var versions = new List<string> { "15.0.0 企业版", "15.0.0 稳定版" };
        Assert.Equal("15.0.0 稳定版", RomVersionSelector.SelectLatest(versions));
    }

    [Fact]
    public void UnparseableEntriesFallBackToLastLegacyEntry()
    {
        var versions = new List<string> { "beta-channel", "rc-build" };
        Assert.Equal("rc-build", RomVersionSelector.SelectLatest(versions));
    }

    [Fact]
    public void EmptyListThrows()
    {
        Assert.Throws<InvalidOperationException>(() => RomVersionSelector.SelectLatest(new List<string>()));
    }

    [Fact]
    public void LongerComponentRunIsPreferredOverShortPrefix()
    {
        var versions = new List<string> { "15.0.0.705", "15.0.0" };
        Assert.Equal("15.0.0.705", RomVersionSelector.SelectLatest(versions));
    }
}
