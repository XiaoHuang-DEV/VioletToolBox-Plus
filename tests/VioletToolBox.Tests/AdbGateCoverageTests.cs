using System.Text.Json;
using Xunit;

using VioletToolBox.Bridge;
namespace VioletToolBox.Tests;

/// <summary>
/// Regression coverage for the raw adb command gate used by cmd.exec / MCP exec_command.
/// The gate must cover the whole install/restore family, not only the bare verbs, and
/// must resolve the top-level verb past global options (`-s`, `-H`, `-P`, `--product`,
/// inline `--option=value`) while leaving the `shell` body to the shell whitelist.
/// </summary>
public sealed class AdbGateCoverageTests
{
    [Theory]
    [InlineData("install-multiple")]
    [InlineData("install-multi-package")]
    [InlineData("install-create")]
    [InlineData("install-commit")]
    [InlineData("install-abandon")]
    [InlineData("restore")]
    public void AdbInstallFamilyIsRejected(string verb)
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", [verb, @"C:\Temp\payload.apk"], new { }));
    }

    [Fact]
    public void AdbPlainInstallIsStillRejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["install", @"C:\Temp\app.apk"], new { }));
    }

    [Fact]
    public void AdbTopLevelUninstallIsRejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["-s", "SERIAL", "uninstall", "com.example.app"], new { }));
    }

    [Fact]
    public void AdbShellPackageUninstallPassesToShellWhitelist()
    {
        InvokeGuard("adb.exe", ["-s", "SERIAL", "shell", "pm", "uninstall", "com.example.app"],
            new { confirm = "ADB-UNINSTALL" });
    }

    [Fact]
    public void AdbReadOnlyShellStillPasses()
    {
        InvokeGuard("adb.exe", ["shell", "getprop", "ro.product.model"], new { });
    }

    [Fact]
    public void AdbInstallAfterHostAndPortOptionsIsRejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["-H", "host", "-P", "123", "install", @"C:\Temp\app.apk"], new { }));
    }

    [Fact]
    public void AdbRestoreAfterProductOptionIsRejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["--product", "p", "restore"], new { }));
    }

    [Fact]
    public void AdbRestoreAfterInlineProductOptionIsRejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["--product=p", "restore"], new { }));
    }

    [Fact]
    public void AdbInstallAfterSerialAndInlineOptionsIsRejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["-s", "SERIAL", "--product=p", "install", @"C:\Temp\app.apk"], new { }));
    }

    [Fact]
    public void UnregisteredExecutableIsRejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("regedit.exe", [], new { }));
    }

    private static void InvokeGuard(string executable, string[] arguments, object request)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(request));
        WebUIBridge.GuardExecCommand(executable, arguments, document.RootElement);
    }
}
