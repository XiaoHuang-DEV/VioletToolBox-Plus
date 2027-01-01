using System.Text.Json;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class DedicatedAppCommandGuardTests
{
    private static readonly string[] PmEnableTokens = ["pm", "enable"];
    private static readonly string[] PmOnlyTokens = ["pm"];
    private static readonly string[] DisableUserArgs = ["pm", "disable-user", "com.example"];
    private static readonly string[] ClearDataArgs = ["pm", "clear", "com.example"];
    private static readonly string[] RestoreUpdaterArgs = ["cmd", "package", "install-existing", "com.android.updater"];
    private static readonly string[] ListDisabledArgs = ["pm", "list", "packages", "-d"];

    private static void InvokeAdbShell(string[] shellArgs, object request)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(request));
        WebUIBridge.GuardExecCommand("adb", ["-s", "emulator-5554", "shell", ..shellArgs], document.RootElement);
    }

    [Theory]
    [InlineData("app.freeze", new[] { "pm", "disable-user" })]
    [InlineData("app.unfreeze", new[] { "pm", "enable" })]
    [InlineData("app.clearData", new[] { "pm", "clear" })]
    [InlineData("app.freezeMiuiUpdater", new[] { "pm", "uninstall", "-k", "--user", "0" })]
    [InlineData("app.restoreMiuiUpdater", new[] { "cmd", "package", "install-existing" })]
    public void RegisteredDedicatedPrefixesAreAccepted(string operation, string[] tokens)
    {
        WebUIBridge.GuardDedicatedAppOperation(operation, tokens);
    }

    [Theory]
    [InlineData("app.unknown")]
    [InlineData("pm")]
    public void RejectsUnregisteredOperation(string operation)
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.GuardDedicatedAppOperation(operation, PmEnableTokens));
    }

    [Fact]
    public void RejectsShortTokenListAndMismatchedPrefix()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.GuardDedicatedAppOperation("app.freeze", PmOnlyTokens));
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.GuardDedicatedAppOperation("app.freeze", PmEnableTokens));
    }

    [Theory]
    [InlineData("com.example.app")]
    [InlineData("com_a.example_b")]
    public void ValidPackageNamesAreAccepted(string packageName)
    {
        Assert.Equal(packageName, WebUIBridge.ValidateAndroidPackageName(packageName));
    }

    [Theory]
    [InlineData("")]
    [InlineData("com example")]
    [InlineData("com/../example")]
    [InlineData("com;rm")]
    [InlineData("com`example`")]
    [InlineData(".example")]
    public void InvalidPackageNamesAreRejected(string packageName)
    {
        Assert.Throws<InvalidOperationException>(() => WebUIBridge.ValidateAndroidPackageName(packageName));
    }

    [Fact]
    public void GenericShellStillRejectsDedicatedWrites()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeAdbShell(DisableUserArgs, new { }));
        Assert.Throws<InvalidOperationException>(() =>
            InvokeAdbShell(ClearDataArgs, new { }));
        Assert.Throws<InvalidOperationException>(() =>
            InvokeAdbShell(RestoreUpdaterArgs, new { }));
    }

    [Fact]
    public void GenericShellKeepsReadOnlyPmListOpen()
    {
        // pm list packages -d feeds the frozen-app tab through the existing shell channel.
        InvokeAdbShell(ListDisabledArgs, new { });
    }
}
