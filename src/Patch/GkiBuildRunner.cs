using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace VioletToolBox.Patch
{
    /// <summary>Launches one bundled tool with pre-built argument tokens.</summary>
    public delegate Task<(int Code, string Out, string Err)> GkiProcessRunnerAsync(
        string executable, IReadOnlyList<string> arguments, string workingDirectory);

    /// <summary>
    /// Direct magiskboot orchestration for the GKI repack. The legacy GKIPatch.bat
    /// encoded the same sequence in cmd.exe batch syntax; this runner performs each
    /// step through the supplied process launcher so the same flow runs on Windows,
    /// macOS and Linux without cmd.exe or a batch file. DTB and initramfs hexpatch
    /// failures are warnings only, matching the original batch behavior; unpack,
    /// kernel resolution and repack failures abort the build.
    /// </summary>
    public static class GkiBuildRunner
    {
        /// <summary>Runs the full repack sequence inside <paramref name="workDir"/>.</summary>
        public static async Task RunAsync(
            string magiskboot,
            string workDir,
            bool patchDtb,
            bool wantInitramfs,
            GkiProcessRunnerAsync runner,
            Action<string> log)
        {
            if (string.IsNullOrWhiteSpace(magiskboot)) throw new ArgumentException("magiskboot 路径不能为空", nameof(magiskboot));
            if (string.IsNullOrWhiteSpace(workDir)) throw new ArgumentException("工作目录不能为空", nameof(workDir));
            ArgumentNullException.ThrowIfNull(runner);
            ArgumentNullException.ThrowIfNull(log);

            ExecutableBitGuard.EnsureExecutable(magiskboot);

            await RunRequiredStepAsync(
                magiskboot, GkiBuildPlan.UnpackArgs(GkiBuildPlan.BootImageName), workDir, runner, log, "解包");

            if (patchDtb)
            {
                foreach (var dtbFile in new[] { "dtb", "kernel_dtb" })
                {
                    if (!File.Exists(Path.Combine(workDir, dtbFile))) continue;
                    var (code, _, _) = await runner(
                        magiskboot, GkiBuildPlan.DtbPatchArgs(dtbFile), workDir);
                    if (code != 0) log($"[WARN] {dtbFile} 补丁失败");
                }
            }

            await EnsureKernelAsync(magiskboot, workDir, runner, log);

            if (wantInitramfs)
            {
                var (code, _, _) = await runner(
                    magiskboot, GkiBuildPlan.HexpatchArgs(GkiBuildPlan.KernelName), workDir);
                if (code != 0) log("[WARN] 内核 initramfs 标记补丁失败");
            }

            await RunRequiredStepAsync(
                magiskboot,
                GkiBuildPlan.RepackArgs(GkiBuildPlan.BootImageName, GkiBuildPlan.OutputImageName),
                workDir, runner, log, "重新打包");
        }

        private static async Task EnsureKernelAsync(
            string magiskboot, string workDir, GkiProcessRunnerAsync runner, Action<string> log)
        {
            var kernelPath = Path.Combine(workDir, GkiBuildPlan.KernelName);
            if (File.Exists(kernelPath)) return;

            foreach (var variant in GkiBuildPlan.DecompressibleKernelVariants)
            {
                var variantPath = Path.Combine(workDir, variant);
                if (!File.Exists(variantPath)) continue;
                await RunRequiredStepAsync(
                    magiskboot, GkiBuildPlan.DecompressArgs(variant, GkiBuildPlan.KernelName),
                    workDir, runner, log, $"解压 {variant}");
                return;
            }

            throw new InvalidOperationException(
                "未找到可用内核镜像（Image / Image.gz / Image.lz4 / Image.xz / zImage）");
        }

        private static async Task RunRequiredStepAsync(
            string magiskboot,
            IReadOnlyList<string> arguments,
            string workDir,
            GkiProcessRunnerAsync runner,
            Action<string> log,
            string stepLabel)
        {
            var (code, out_, err) = await runner(magiskboot, arguments, workDir);
            if (code != 0)
            {
                var detail = (out_ + Environment.NewLine + err).Trim();
                throw new InvalidOperationException(
                    detail.Length > 0 ? $"GKIPatch 打包失败，退出码: {code}" + Environment.NewLine + detail
                    : $"GKIPatch 打包失败，退出码: {code}");
            }

            var stdout = (out_ ?? string.Empty).Trim();
            if (stdout.Length > 0)
            {
                foreach (var line in stdout.Split(NewLineSeparators, StringSplitOptions.RemoveEmptyEntries))
                {
                    var trimmed = line.Trim();
                    if (trimmed.Length > 0) log($"[GKIPatch] {trimmed}");
                }
            }
        }

        private static readonly char[] NewLineSeparators = { '\r', '\n' };
    }
}
