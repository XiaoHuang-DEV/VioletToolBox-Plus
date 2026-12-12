using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class MirrorKeycodeTests
{
    [Theory]
    [InlineData(MirrorKeycode.Home)]
    [InlineData(MirrorKeycode.Back)]
    [InlineData(MirrorKeycode.Recents)]
    public void AllowsOnlyWhitelistedNavigationKeys(int keycode)
    {
        Assert.True(MirrorKeycode.IsAllowed(keycode));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(26)]
    [InlineData(188)]
    [InlineData(-1)]
    [InlineData(114)]
    public void RejectsAnyOtherKeycode(int keycode)
    {
        Assert.False(MirrorKeycode.IsAllowed(keycode));
    }

    [Fact]
    public void LabelMapsWhitelistedKeys()
    {
        Assert.Equal("主页键", MirrorKeycode.Label(MirrorKeycode.Home));
        Assert.Equal("返回键", MirrorKeycode.Label(MirrorKeycode.Back));
        Assert.Equal("多任务键", MirrorKeycode.Label(MirrorKeycode.Recents));
    }
}
