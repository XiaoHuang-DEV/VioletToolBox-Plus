using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using VioletToolBox.Patch;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class GkiCommandLineTests
{
    private static string Join(IReadOnlyList<string> arguments) => string.Join(" ", arguments);

    // ── Argument tokens ─────────────────────────────────────────────────────

    [Fact]
    public void UnpackArgsCarryBootImage()
    {
        Assert.Equal($"unpack {GkiBuildPlan.BootImageName}", Join(GkiBuildPlan.UnpackArgs(GkiBuildPlan.BootImageName)));
    }

    [Fact]
    public void DtbPatchArgsTargetOneDtbBlob()
    {
        Assert.Equal("dtb dtb patch", Join(GkiBuildPlan.DtbPatchArgs("dtb")));
    }

    [Fact]
    public void DecompressArgsMapVariantToKernel()
    {
        Assert.Equal($"decompress Image.gz {GkiBuildPlan.KernelName}",
            Join(GkiBuildPlan.DecompressArgs("Image.gz", GkiBuildPlan.KernelName)));
    }

    [Fact]
    public void HexpatchArgsFlipInitramfsMarker()
    {
        Assert.Equal(
            $"hexpatch {GkiBuildPlan.KernelName} {GkiBuildPlan.SkipInitramfsHex} {GkiBuildPlan.WantInitramfsHex}",
            Join(GkiBuildPlan.HexpatchArgs(GkiBuildPlan.KernelName)));
    }

    [Fact]
    public void RepackArgsProduceOutputImage()
    {
        Assert.Equal($"repack {GkiBuildPlan.BootImageName} {GkiBuildPlan.OutputImageName}",
            Join(GkiBuildPlan.RepackArgs(GkiBuildPlan.BootImageName, GkiBuildPlan.OutputImageName)));
    }

    [Fact]
    public void KernelVariantsKeepDecompressOrder()
    {
        Assert.Equal("Image.gz Image.lz4 Image.xz zImage", Join(GkiBuildPlan.DecompressibleKernelVariants));
    }

    // ── Windows command-line rendering ──────────────────────────────────────

    [Fact]
    public void WindowsRendererLeavesBareTokenUnquoted()
    {
        var line = GkiBuildPlan.RenderCommandLine(new List<string> { "unpack", "boot.img" }, windows: true);
        Assert.Equal("unpack boot.img", line);
    }

    [Fact]
    public void WindowsRendererQuotesPathWithSpaces()
    {
        var line = GkiBuildPlan.RenderCommandLine(new List<string> { "unpack", @"C:\gki build\boot.img" }, windows: true);
        Assert.Equal("unpack \"C:\\gki build\\boot.img\"", line);
    }

    [Fact]
    public void WindowsRendererQuotesChinesePath()
    {
        var line = GkiBuildPlan.RenderCommandLine(new List<string> { "repack", "/tmp/内核/boot.img", "boot-new.img" }, windows: true);
        Assert.Equal("repack \"/tmp/内核/boot.img\" boot-new.img", line);
    }

    [Fact]
    public void WindowsRendererEscapesEmbeddedQuote()
    {
        var line = GkiBuildPlan.RenderCommandLine(new List<string> { "decompress", "a b\"c" }, windows: true);
        Assert.Equal("decompress \"a b\\\"c\"", line);
    }

    // ── POSIX command-line rendering ──────────────────────────────────────────

    [Fact]
    public void PosixRendererLeavesBareTokenUnquoted()
    {
        var line = GkiBuildPlan.RenderCommandLine(new List<string> { "unpack", "boot.img" }, windows: false);
        Assert.Equal("unpack boot.img", line);
    }

    [Fact]
    public void PosixRendererSingleQuotesPathWithSpaces()
    {
        var line = GkiBuildPlan.RenderCommandLine(new List<string> { "unpack", "/tmp/gki build/boot.img" }, windows: false);
        Assert.Equal("unpack '/tmp/gki build/boot.img'", line);
    }

    [Fact]
    public void PosixRendererSingleQuotesChinesePath()
    {
        var line = GkiBuildPlan.RenderCommandLine(new List<string> { "repack", "/tmp/内核/boot.img", "boot-new.img" }, windows: false);
        Assert.Equal("repack '/tmp/内核/boot.img' boot-new.img", line);
    }

    [Fact]
    public void PosixRendererEscapesEmbeddedApostrophe()
    {
        var line = GkiBuildPlan.RenderCommandLine(new List<string> { "decompress", "user's Image.gz" }, windows: false);
        Assert.Equal("decompress 'user'\\''s Image.gz'", line);
    }

    // ── Runner orchestration ─────────────────────────────────────────────────

    private sealed class FakeRunner
    {
        public List<(string File, IReadOnlyList<string> Args, string Cwd)> Calls { get; } = new();
        public Func<string, IReadOnlyList<string>, string, (int Code, string Out, string Err)>? Behavior { get; set; }

        public Task<(int Code, string Out, string Err)> Run(string file, IReadOnlyList<string> args, string cwd)
        {
            Calls.Add((file, args, cwd));
            var behavior = Behavior ?? ((_, _, _) => (0, "", ""));
            return Task.FromResult(behavior(file, args, cwd));
        }
    }

    private static string NewWorkDir(params string[] files)
    {
        var dir = Path.Combine(Path.GetTempPath(), "vtoolbox-gki-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        foreach (var file in files)
        {
            File.WriteAllText(Path.Combine(dir, file), "stub");
        }
        return dir;
    }

    [Fact]
    public async Task RunnerRunsFullSequenceWithExplicitKernel()
    {
        var workDir = NewWorkDir("boot.img", GkiBuildPlan.KernelName, "dtb", "kernel_dtb");
        var logs = new List<string>();
        var runner = new FakeRunner();
        try
        {
            await GkiBuildRunner.RunAsync("/tmp/magiskboot", workDir, patchDtb: true, wantInitramfs: true,
                runner.Run, line => logs.Add(line));

            Assert.Equal(5, runner.Calls.Count);
            Assert.Equal("unpack boot.img", Join(runner.Calls[0].Args));
            Assert.Equal("dtb dtb patch", Join(runner.Calls[1].Args));
            Assert.Equal("dtb kernel_dtb patch", Join(runner.Calls[2].Args));
            Assert.Equal(
                $"hexpatch kernel {GkiBuildPlan.SkipInitramfsHex} {GkiBuildPlan.WantInitramfsHex}",
                Join(runner.Calls[3].Args));
            Assert.Equal("repack boot.img boot-new.img", Join(runner.Calls[4].Args));
            Assert.All(runner.Calls, call => Assert.Equal(workDir, call.Cwd));
        }
        finally
        {
            Directory.Delete(workDir, true);
        }
    }

    [Fact]
    public async Task RunnerSkipsDtbAndHexpatchWhenFlagsOff()
    {
        var workDir = NewWorkDir("boot.img", GkiBuildPlan.KernelName, "dtb", "kernel_dtb");
        var runner = new FakeRunner();
        try
        {
            await GkiBuildRunner.RunAsync("/tmp/magiskboot", workDir, patchDtb: false, wantInitramfs: false,
                runner.Run, _ => { });

            Assert.Equal(2, runner.Calls.Count);
            Assert.Equal("unpack boot.img", Join(runner.Calls[0].Args));
            Assert.Equal("repack boot.img boot-new.img", Join(runner.Calls[1].Args));
        }
        finally
        {
            Directory.Delete(workDir, true);
        }
    }

    [Fact]
    public async Task RunnerDecompressesFirstAvailableKernelVariant()
    {
        var workDir = NewWorkDir("boot.img", "Image.lz4");
        var runner = new FakeRunner();
        try
        {
            await GkiBuildRunner.RunAsync("/tmp/magiskboot", workDir, patchDtb: false, wantInitramfs: false,
                runner.Run, _ => { });

            Assert.Equal(3, runner.Calls.Count);
            Assert.Equal("decompress Image.lz4 kernel", Join(runner.Calls[1].Args));
            Assert.Equal("repack boot.img boot-new.img", Join(runner.Calls[2].Args));
        }
        finally
        {
            Directory.Delete(workDir, true);
        }
    }

    [Fact]
    public async Task RunnerThrowsWhenNoKernelVariantExists()
    {
        var workDir = NewWorkDir("boot.img");
        var runner = new FakeRunner();
        try
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                GkiBuildRunner.RunAsync("/tmp/magiskboot", workDir, patchDtb: false, wantInitramfs: false,
                    runner.Run, _ => { }));
            Assert.Contains("内核镜像", ex.Message);
        }
        finally
        {
            Directory.Delete(workDir, true);
        }
    }

    [Fact]
    public async Task RunnerAbortsWhenUnpackFails()
    {
        var workDir = NewWorkDir("boot.img", GkiBuildPlan.KernelName);
        var runner = new FakeRunner
        {
            Behavior = (_, _, _) => (1, "", "unpack exploded"),
        };
        try
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                GkiBuildRunner.RunAsync("/tmp/magiskboot", workDir, patchDtb: false, wantInitramfs: false,
                    runner.Run, _ => { }));
            Assert.Contains("退出码: 1", ex.Message);
            Assert.Single(runner.Calls);
        }
        finally
        {
            Directory.Delete(workDir, true);
        }
    }

    [Fact]
    public async Task RunnerContinuesAfterDtbPatchFailure()
    {
        var workDir = NewWorkDir("boot.img", GkiBuildPlan.KernelName, "dtb");
        var logs = new List<string>();
        var runner = new FakeRunner
        {
            Behavior = (file, args, _) => args[0] == "dtb" ? (1, "", "dtb warn") : (0, "", ""),
        };
        try
        {
            await GkiBuildRunner.RunAsync("/tmp/magiskboot", workDir, patchDtb: true, wantInitramfs: false,
                runner.Run, line => logs.Add(line));

            Assert.Equal(3, runner.Calls.Count);
            Assert.Contains(logs, line => line.Contains("dtb 补丁失败"));
        }
        finally
        {
            Directory.Delete(workDir, true);
        }
    }
}
