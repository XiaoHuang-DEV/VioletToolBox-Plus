using System;
using System.IO;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class BridgeResidualTests
{
    // ── BridgePathPolicy.EnsureRegularFile ──

    [Fact]
    public void EnsureRegularFile_MissingFile_Throws()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"vtb_missing_{Guid.NewGuid():N}.bin");
        Assert.Throws<InvalidOperationException>(() => BridgePathPolicy.EnsureRegularFile(missing));
    }

    [Fact]
    public void EnsureRegularFile_Directory_Throws()
    {
        Assert.Throws<InvalidOperationException>(() =>
            BridgePathPolicy.EnsureRegularFile(Path.GetTempPath()));
    }

    [Fact]
    public void EnsureRegularFile_ExistingRegularFile_ReturnsFullPath()
    {
        var file = Path.Combine(Path.GetTempPath(), $"vtb_regular_{Guid.NewGuid():N}.bin");
        File.WriteAllText(file, "x");
        try
        {
            var full = BridgePathPolicy.EnsureRegularFile(file);
            Assert.Equal(Path.GetFullPath(file), full);
        }
        finally
        {
            File.Delete(file);
        }
    }

    // ── BridgePathPolicy.IsSafeDevicePath ──

    [Theory]
    [InlineData("/sdcard/Download/contact.vcf")]
    [InlineData("/data/local/tmp/mod.zip")]
    public void IsSafeDevicePath_AbsoluteCleanPath_Accepts(string path)
    {
        Assert.True(BridgePathPolicy.IsSafeDevicePath(path));
    }

    [Theory]
    [InlineData("sdcard/file.bin")]
    [InlineData("/data/local/../tmp/x")]
    [InlineData("/data/local/tmp/;reboot")]
    [InlineData("/data/local/tmp/$(id)")]
    [InlineData("/data/local/tmp/a\nb")]
    [InlineData("-s")]
    [InlineData("")]
    public void IsSafeDevicePath_UnsafePath_Rejects(string path)
    {
        Assert.False(BridgePathPolicy.IsSafeDevicePath(path));
    }

    // ── BridgeErrorText.Sanitize ──

    [Fact]
    public void Sanitize_RemovesDriveAbsolutePaths()
    {
        var message = "failed to open D:\\VioletToolBox-dev\\src\\Bridge\\Methods.cs line 12";
        var sanitized = BridgeErrorText.Sanitize(message);

        Assert.DoesNotContain("VioletToolBox-dev", sanitized);
        Assert.DoesNotContain("Methods.cs", sanitized);
    }

    [Fact]
    public void Sanitize_RemovesStackTraceFrames()
    {
        var message = "operation failed\r\n   at WebUIBridge.FlashRom(...) in Methods.cs:line 1399\r\n   at System.Threading.Tasks.Task..." ;
        var sanitized = BridgeErrorText.Sanitize(message);

        Assert.DoesNotContain("at ", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("Methods.cs", sanitized);
    }

    [Fact]
    public void Sanitize_ReplacesExecutableNames()
    {
        var message = "process start failed: Tools\\fh_loader.exe missing, fallback aria2c.EXE";
        var sanitized = BridgeErrorText.Sanitize(message);

        Assert.DoesNotContain("fh_loader", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("aria2c", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<tool>", sanitized);
    }

    [Fact]
    public void Sanitize_EmptyInput_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, BridgeErrorText.Sanitize(null));
        Assert.Equal(string.Empty, BridgeErrorText.Sanitize("   "));
    }

    // ── V-07: standalone fallback command timeout ──

    [Fact]
    public void StandaloneFallbackCommandTimeout_IsThirtySeconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), OperationCtsSlot.StandaloneCommandTimeout);
    }
}
