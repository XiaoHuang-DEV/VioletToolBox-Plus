using System;
using System.IO;
using System.Text.Json;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Regression tests for the third-round S1 review findings R3-S1-04/05/06/07/11 and the
/// sanitization gate behind R3-S1-02. Only static, shell-independent surfaces are exercised.
/// </summary>
public sealed class R3S1RegressionTests
{
    // ── R3-S1-04/06: local image source must be a regular, non-link file ──

    [Fact]
    public void IsRegularFile_ExistingRegularFile_ReturnsTrue()
    {
        var file = Path.Combine(Path.GetTempPath(), $"r3s1_regular_{Guid.NewGuid():N}.bin");
        File.WriteAllText(file, "x");
        try
        {
            Assert.True(BridgePathPolicy.IsRegularFile(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void IsRegularFile_MissingFile_ReturnsFalse()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"r3s1_missing_{Guid.NewGuid():N}.bin");
        Assert.False(BridgePathPolicy.IsRegularFile(missing));
    }

    [Fact]
    public void IsRegularFile_Directory_ReturnsFalse()
    {
        Assert.False(BridgePathPolicy.IsRegularFile(Path.GetTempPath()));
    }

    [Fact]
    public void EnsureRegularFile_Directory_Throws()
    {
        Assert.Throws<InvalidOperationException>(() =>
            BridgePathPolicy.EnsureRegularFile(Path.GetTempPath()));
    }

    // ── R3-S1-07 / BRIDGE-V-04: push/pull device-side path must pass the device path guard ──

    [Fact]
    public void AdbPull_RejectsTraversalDeviceSource()
    {
        var localDir = Path.Combine(Path.GetTempPath(), $"r3s1_pull_{Guid.NewGuid():N}");
        Directory.CreateDirectory(localDir);
        try
        {
            Assert.Throws<InvalidOperationException>(() =>
                InvokeGuard("adb.exe", ["pull", "/data/local/../tmp/x", localDir], new { }));
        }
        finally
        {
            Directory.Delete(localDir, true);
        }
    }

    [Fact]
    public void AdbPush_RejectsUnsafeDeviceTarget()
    {
        var local = Path.Combine(Path.GetTempPath(), $"r3s1_push_{Guid.NewGuid():N}.bin");
        File.WriteAllText(local, "x");
        try
        {
            Assert.Throws<InvalidOperationException>(() =>
                InvokeGuard("adb.exe", ["push", local, "/sdcard/;reboot"], new { confirm = "ADB-TRANSFER" }));
        }
        finally
        {
            File.Delete(local);
        }
    }

    [Theory]
    [InlineData("sdcard/file.bin")]
    [InlineData("/data/local/../tmp/x")]
    [InlineData("/data/local/tmp/$(id)")]
    [InlineData("-s")]
    public void RequireSafeDevicePath_UnsafePath_Throws(string path)
    {
        Assert.Throws<InvalidOperationException>(() =>
            BridgePathPolicy.RequireSafeDevicePath(path, "remote"));
    }

    // ── R3-S1-11: contact query rows split on the data1= marker, not the first comma ──

    [Fact]
    public void ParseContactsRow_PreservesCommaInDisplayName()
    {
        var line = "Row: 0 display_name=Smith, John, data1=1234567890";

        var (name, phone) = VCardFormatter.ParseContactsRow(line);

        Assert.Equal("Smith, John", name);
        Assert.Equal("1234567890", phone);
    }

    [Fact]
    public void ParseContactsRow_MissingColumns_ReturnsEmpty()
    {
        var (name, phone) = VCardFormatter.ParseContactsRow("Row: 0 display_name=Only Name");

        Assert.Equal(string.Empty, name);
        Assert.Equal(string.Empty, phone);
    }

    [Fact]
    public void ParseContactsRow_NullLine_ReturnsEmpty()
    {
        var (name, phone) = VCardFormatter.ParseContactsRow(null);

        Assert.Equal(string.Empty, name);
        Assert.Equal(string.Empty, phone);
    }

    // ── R3-S1-02: synchronous bridge error messages still go through the sanitizer ──

    [Fact]
    public void Sanitize_RemovesHostAbsolutePathFromErrorMessage()
    {
        var message = "failed to open D:\\VioletToolBox-dev\\src\\Bridge\\Methods.cs line 12";
        var sanitized = BridgeErrorText.Sanitize(message);

        Assert.DoesNotContain("VioletToolBox-dev", sanitized);
        Assert.DoesNotContain("Methods.cs", sanitized);
    }

    // ── R3-S6-01 / REGRESSION B-4: pm uninstall must carry the ADB-UNINSTALL confirm ──

    [Fact]
    public void AdbShellUninstall_RejectsMissingConfirm()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["shell", "pm", "uninstall", "com.example.app"], new { }));
    }

    [Fact]
    public void AdbShellUninstall_RejectsWrongConfirm()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["shell", "pm", "uninstall", "com.example.app"],
                new { confirm = "ADB-SHELL" }));
    }

    [Fact]
    public void AdbShellUninstall_AcceptsMatchingConfirm()
    {
        InvokeGuard("adb.exe", ["shell", "pm", "uninstall", "com.example.app"],
            new { confirm = "ADB-UNINSTALL" });
    }

    [Fact]
    public void AdbShellPmList_PassesWithoutConfirm()
    {
        InvokeGuard("adb.exe", ["shell", "pm", "list", "packages"], new { });
    }

    private static void InvokeGuard(string executable, string[] arguments, object request)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(request));
        WebUIBridge.GuardExecCommand(executable, arguments, document.RootElement);
    }
}
