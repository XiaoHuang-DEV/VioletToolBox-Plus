using System;
using WpfApp1.Ouga;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class OugaFlashSlotPolicyTests
{
    [Theory]
    [InlineData("Normal", "a", null, "a")]
    [InlineData("Normal", "b", null, "b")]
    [InlineData("Force", "a", null, "a")]
    [InlineData("Force", "b", null, "a")]
    [InlineData("PureFastbootd", "a", null, "b")]
    [InlineData("PureFastbootd", "b", null, "a")]
    public void ResolveReturnsTheModeSpecificTargetSlot(
        string mode,
        string current,
        string? abTarget,
        string expected)
    {
        Assert.Equal(expected, OugaFlashSlotPolicy.Resolve(mode, current, abTarget));
    }

    [Theory]
    [InlineData("Ab", "a", "b", "b")]
    [InlineData("Ab", "b", "a", "a")]
    [InlineData("ab", "a", " A ", "a")]
    public void ResolveUsesTheExplicitAbTargetSlot(
        string mode,
        string current,
        string? abTarget,
        string expected)
    {
        Assert.Equal(expected, OugaFlashSlotPolicy.Resolve(mode, current, abTarget));
    }

    [Theory]
    [InlineData("")]
    [InlineData("current-slot: a")]
    [InlineData("c")]
    public void ResolveRejectsAnUnknownCurrentSlot(string current)
    {
        Assert.Throws<InvalidOperationException>(() =>
            OugaFlashSlotPolicy.Resolve("Normal", current));
    }

    [Fact]
    public void ResolveRejectsAbWithoutATarget()
    {
        Assert.Throws<InvalidOperationException>(() =>
            OugaFlashSlotPolicy.Resolve("Ab", "a", null));
        Assert.Throws<InvalidOperationException>(() =>
            OugaFlashSlotPolicy.Resolve("Ab", "a", "-"));
    }
}
