using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class MirrorAutoMirrorPolicyTests
{
    [Fact]
    public void AutoMirrorWaitsForConnectedDeviceAndIdleScrcpy()
    {
        Assert.Equal(MirrorAutoMirrorPolicy.None,
            MirrorAutoMirrorPolicy.Decide(true, false, false, false, false));
        Assert.Equal(MirrorAutoMirrorPolicy.None,
            MirrorAutoMirrorPolicy.Decide(true, false, true, false, true));
        Assert.Equal(MirrorAutoMirrorPolicy.None,
            MirrorAutoMirrorPolicy.Decide(true, false, false, true, true));
        Assert.Equal(MirrorAutoMirrorPolicy.AutoMirror,
            MirrorAutoMirrorPolicy.Decide(true, false, false, false, true));
    }

    [Fact]
    public void AutoMirrorTakesPrecedenceOverAutoReconnect()
    {
        // No device yet: auto-reconnect must not relaunch while auto-mirror is waiting.
        Assert.Equal(MirrorAutoMirrorPolicy.None,
            MirrorAutoMirrorPolicy.Decide(true, true, false, false, false));
        Assert.Equal(MirrorAutoMirrorPolicy.AutoMirror,
            MirrorAutoMirrorPolicy.Decide(true, true, false, false, true));
    }

    [Fact]
    public void AutoReconnectRelaunchesOnlyWhenTrackedProcessExited()
    {
        Assert.Equal(MirrorAutoMirrorPolicy.None,
            MirrorAutoMirrorPolicy.Decide(false, true, true, false, false));
        Assert.Equal(MirrorAutoMirrorPolicy.AutoReconnect,
            MirrorAutoMirrorPolicy.Decide(false, true, false, false, false));
        Assert.Equal(MirrorAutoMirrorPolicy.None,
            MirrorAutoMirrorPolicy.Decide(false, false, false, false, true));
    }
}