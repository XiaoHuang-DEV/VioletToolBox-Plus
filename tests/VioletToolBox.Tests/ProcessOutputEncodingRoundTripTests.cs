using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using OplusEdlTool.Services;
using SmartTool;
using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Per-call-site UTF-8 locking coverage for the three child-process families named in
/// I18N-07/08/09: the downgrade assistant adb subprocesses, the EDL loader / Qualcomm tool
/// subprocesses (ProcessRunner) and the aria2c download subprocess. The factories under test
/// must lock both redirected pipes to UTF-8; a real child round-trip proves Chinese output
/// survives decode without the OEM code page.
/// </summary>
public sealed class ProcessOutputEncodingRoundTripTests
{
    private const string ChineseSample = "已连接设备 型号 序列号 槽位 b 安全补丁";

    private static readonly string[] AdbDevicesArgs = { "devices", "-l" };
    private static readonly string[] LoaderArgs = { "--loader=qcom", "--port=9008" };

    [Fact]
    public void DowngradeAdbCommandLocksBothPipesToUtf8()
    {
        var psi = DowngradeTool.BuildAdbStartInfo("adb.exe", AdbDevicesArgs);

        Assert.Same(ProcessOutputEncoding.Utf8, psi.StandardOutputEncoding);
        Assert.Same(ProcessOutputEncoding.Utf8, psi.StandardErrorEncoding);
        Assert.Equal("utf-8", psi.StandardOutputEncoding!.WebName);
        Assert.Equal("adb.exe", psi.FileName);
        Assert.Equal("devices", psi.ArgumentList[0]);
        Assert.Equal("-l", psi.ArgumentList[1]);
    }

    [Fact]
    public void DowngradeStartServerLocksBothPipesToUtf8()
    {
        var psi = DowngradeTool.BuildStartServerStartInfo("adb.exe");

        Assert.Same(ProcessOutputEncoding.Utf8, psi.StandardOutputEncoding);
        Assert.Same(ProcessOutputEncoding.Utf8, psi.StandardErrorEncoding);
        Assert.Equal("start-server", psi.Arguments);
    }

    [Fact]
    public void Aria2cDownloadProcessLocksBothPipesToUtf8()
    {
        var psi = Aria2DownloadService.BuildStartInfo("aria2c.exe", "--continue=true", "/tmp/dl");

        Assert.Same(ProcessOutputEncoding.Utf8, psi.StandardOutputEncoding);
        Assert.Same(ProcessOutputEncoding.Utf8, psi.StandardErrorEncoding);
        Assert.Equal("aria2c.exe", psi.FileName);
        Assert.Equal("/tmp/dl", psi.WorkingDirectory);
    }

    [Fact]
    public void ProcessRunnerRawArgsLocksBothPipesToUtf8()
    {
        var psi = ProcessRunner.BuildRawStartInfo("fh_loader.exe", "--loader=qcom --port=9008", "/tmp");

        Assert.Same(ProcessOutputEncoding.Utf8, psi.StandardOutputEncoding);
        Assert.Same(ProcessOutputEncoding.Utf8, psi.StandardErrorEncoding);
        Assert.Equal("--loader=qcom --port=9008", psi.Arguments);
    }

    [Fact]
    public void ProcessRunnerArgumentListLocksBothPipesToUtf8()
    {
        var psi = ProcessRunner.BuildStartInfo("fh_loader.exe", "/tmp", LoaderArgs);

        Assert.Same(ProcessOutputEncoding.Utf8, psi.StandardOutputEncoding);
        Assert.Same(ProcessOutputEncoding.Utf8, psi.StandardErrorEncoding);
        Assert.Equal("--loader=qcom", psi.ArgumentList[0]);
    }

    [Fact]
    public async Task ProcessRunnerRealChildRoundTripsChineseOutput()
    {
        // cmd.exe on Windows emits the OEM console codepage, so the byte-level Chinese round
        // trip only proves itself on POSIX shells; keep the Windows branch to the psi lock
        // assertions covered by the facts above.
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;

        var workDir = Path.Combine(Path.GetTempPath(), "vtb_enc_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        try
        {
            var arguments = new List<string> { "-c", "echo " + ChineseSample };
            var (exitCode, output) = await ProcessRunner.RunAsync(
                "/bin/sh", arguments, workDir);

            Assert.Equal(0, exitCode);
            Assert.Contains(ChineseSample, output, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(workDir, true); } catch { }
        }
    }
}
