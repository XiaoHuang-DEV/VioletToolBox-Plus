using System.Collections.Generic;
using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class MirrorTitleBuilderTests
{
    [Fact]
    public void EmptySelectionFallsBackToDefaultTitle()
    {
        Assert.Equal(MirrorTitleBuilder.DefaultTitle, MirrorTitleBuilder.Build(null));
        Assert.Equal(MirrorTitleBuilder.DefaultTitle, MirrorTitleBuilder.Build(new Dictionary<string, string?>()));
    }

    [Fact]
    public void JoinsSelectedPartsInFixedFieldOrder()
    {
        var parts = new Dictionary<string, string?>
        {
            ["serial"] = "ABC123",
            ["deviceCode"] = "raphael",
        };
        // deviceCode precedes serial in FieldOrder regardless of insertion order.
        Assert.Equal("代号raphael_序列号ABC123", MirrorTitleBuilder.Build(parts));
    }

    [Fact]
    public void FormatsSlotAndAndroidVersionAndDropsEmptyValues()
    {
        var parts = new Dictionary<string, string?>
        {
            ["slot"] = "a",
            ["androidVersion"] = "14",
            ["batteryLevel"] = "",
            ["unlock"] = null,
        };
        Assert.Equal("安卓14_槽位A", MirrorTitleBuilder.Build(parts));
    }

    [Fact]
    public void SanitizesQuotesAndNewlinesAndIgnoresUnknownKeys()
    {
        var parts = new Dictionary<string, string?>
        {
            ["deviceName"] = "Red\"mi\nK70",
            ["unknownField"] = "should be ignored",
        };
        Assert.Equal("Red'mi K70", MirrorTitleBuilder.Build(parts));
    }
}
