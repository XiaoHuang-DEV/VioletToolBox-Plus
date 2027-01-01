using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class BridgeErrorTextSanitizeTests
{
    [Fact]
    public void SanitizeNullOrWhitespaceReturnsEmpty()
    {
        Assert.Equal(string.Empty, BridgeErrorText.Sanitize(null));
        Assert.Equal(string.Empty, BridgeErrorText.Sanitize("   \r\n\t"));
    }

    [Fact]
    public void SanitizeUserProfilePathCollapsesToPlaceholder()
    {
        var text = BridgeErrorText.Sanitize(@"open C:\Users\alice\AppData\crash.log failed");
        Assert.Contains("<user>", text);
        Assert.DoesNotContain("alice", text);
    }

    [Fact]
    public void SanitizeDrivePathCollapsesToPlaceholder()
    {
        var text = BridgeErrorText.Sanitize(@"cannot read D:\roms\payload.bin");
        Assert.Contains("<path>", text);
        Assert.DoesNotContain(@"D:\", text);
    }

    [Fact]
    public void SanitizeUncPathCollapsesToPlaceholder()
    {
        var text = BridgeErrorText.Sanitize(@"copy \\nas\share\boot.img denied");
        Assert.Contains("<unc-path>", text);
        Assert.DoesNotContain("nas", text);
    }

    [Fact]
    public void SanitizeExecutableNameCollapsesToPlaceholder()
    {
        var text = BridgeErrorText.Sanitize("fh_loader.exe exited with code 1");
        Assert.Contains("<tool>", text);
        Assert.DoesNotContain("fh_loader", text);
    }

    [Fact]
    public void SanitizeStackFramesAreDropped()
    {
        var text = BridgeErrorText.Sanitize("boom\r\n   at Foo.Bar() in X.cs:line 12\r\n   at Baz.Qux()");
        Assert.Equal("boom", text);
    }

    [Fact]
    public void SanitizeMultipleLinesJoinWithSemicolon()
    {
        var text = BridgeErrorText.Sanitize("first line\nsecond line");
        Assert.Equal("first line; second line", text);
    }

    [Fact]
    public void SanitizePlainMessageIsUnchanged()
    {
        Assert.Equal("device offline", BridgeErrorText.Sanitize("device offline"));
    }
}
