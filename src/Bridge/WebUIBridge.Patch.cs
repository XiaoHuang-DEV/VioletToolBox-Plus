using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Patch;

namespace WpfApp1
{
    /// <summary>
    /// Offline patch / auto-root / Root-manager bridge (PATCH-04 / PATCH-05 / PATCH-13 /
    /// PATCH-16 / PATCH-17 / PATCH-02 / PATCH-11 / PATCH-12 / PATCH-24).
    ///
    /// The bundled kptools.exe / ksud.exe are Windows PE binaries that cannot execute on
    /// the Linux build host: their invocation is assembled here, validated against the
    /// resource layout and artifact rules, and marked unverified on device until run on a real Windows
    /// machine. Writing a patched image to a device goes through a separate independent
    /// entry that re-checks the FLASH-BOOT confirm word and GuardPartitionWrite; only
    /// boot / init_boot are admitted by that gate.
    /// </summary>
    public partial class WebUIWindow
    {
        private CancellationTokenSource? _patchCts;

        private static readonly char[] NewLineSeparators = { '\r', '\n' };
        private static readonly char[] WhitespaceSeparators = { ' ', '\t' };

        // ── Read-only: scheme catalog ──────────────────────────────────────────
        /// <summary>
        /// Turns a missing-resource exception into a user-facing line. Which folder the
        /// toolchain lives in, and what the file is called, are implementation detail;
        /// the fact that a component is absent is what the user has to act on.
        /// </summary>
        private static string DescribeMissingResource(Exception ex)
        {
            var text = ex is FileNotFoundException ? "缺少所需的修补组件" : ex.Message;
            return BridgeErrorText.Sanitize(text);
        }

        private static object PatchSchemesImpl()        {
            var items = RootManagerCatalog.All()
                .Select(m => new
                {
                    manager = m.DisplayName,
                    fileName = m.FileName,
                    downloadUrl = m.DownloadUrl,
                })
                .ToArray();
            return new { ok = true, schemes = items };
        }

        // ── Read-only: offline patch plan (no execution, no device write) ──────
        private static object PatchPlanOfflineImpl(JsonElement args)
        {
            var sourceImage = Str(args, "sourceImage");
            var scheme = PatchScheme.Normalize(Str(args, "scheme"));
            var kmi = Str(args, "kmi");

            if (string.IsNullOrWhiteSpace(sourceImage) || !File.Exists(sourceImage))
                throw new InvalidOperationException("请先选择有效的 init_boot.img 或 boot.img");
            sourceImage = BridgePathPolicy.EnsureRegularFile(sourceImage, "sourceImage");

            var sourceSize = new FileInfo(sourceImage).Length;
            var partition = OfflinePatchPlan.ResolvePartition(scheme, sourceSize);
            var manager = RootManagerCatalog.Resolve(scheme);

            var missing = new List<string>();
            string resourceRoot;
            try
            {
                if (PatchScheme.IsKernelPatchScheme(scheme))
                {
                    resourceRoot = KernelPatchResource.ResolveRoot(AppContext.BaseDirectory);
                    KernelPatchResource.EnsureBootImage(sourceImage, scheme);
                    try
                    {
                        KernelPatchResource.EnsureResources(scheme, resourceRoot);
                    }
                    catch (FileNotFoundException ex)
                    {
                        missing.Add(DescribeMissingResource(ex));
                    }
                }
                else if (PatchScheme.IsLkmPatchScheme(scheme))
                {
                    resourceRoot = LkmPatchResource.ResolveRoot(AppContext.BaseDirectory);
                    if (!AutoRootKernelParser.IsValidKmi(kmi))
                        missing.Add($"LKM 方案需要合法 KMI（如 android14-6.1），当前为空或非法: {kmi}");
                    else
                    {
                        try
                        {
                            LkmPatchResource.SelectModulePath(scheme, kmi, resourceRoot);
                        }
                        catch (FileNotFoundException ex)
                        {
                            missing.Add(DescribeMissingResource(ex));
                        }
                    }
                }
                else
                {
                    // Alpha family relies on magiskboot.exe, which this build does not bundle
                    // (GKI/Alpha toolchain gap recorded separately); report honestly.
                    resourceRoot = string.Empty;
                    missing.Add("Alpha 脱机修补所需组件未随本次发布提供，可从上游工具链自备后重试");
                }
            }
            catch (DirectoryNotFoundException ex)
            {
                missing.Add(DescribeMissingResource(ex));
                resourceRoot = string.Empty;
            }

            return new
            {
                ok = true,
                scheme,
                partition,
                sourceImage,
                sourceSize,
                manager = new { manager.DisplayName, manager.FileName, manager.DownloadUrl },
                resourceOk = missing.Count == 0,
                missing,
                outputName = OfflinePatchPlan.OutputImageName(partition),
            };
        }

        // ── Read-only: detect the installed Root manager (PATCH-02) ─────────────
        private async Task<object> RootDetectManagerImpl(JsonElement args)
        {
            var serial = await RequireSingleAdbSerialAsync();
            var ksud = await SuProbeAsync(serial, "ls /data/adb/ksud 2>/dev/null");
            var apd = await SuProbeAsync(serial, "ls /data/adb/apd 2>/dev/null");
            var magiskDb = await SuProbeAsync(serial, "ls /data/adb/magisk.db 2>/dev/null");

            var detected = RootManagerDetector.Detect(ksud, apd, magiskDb);
            var choices = detected.Select(d => new
            {
                kind = d.Kind.ToString(),
                label = d.Label,
                installCommand = d.InstallCommand,
            }).ToArray();

            return new
            {
                ok = true,
                count = detected.Count,
                multiple = detected.Count > 1,
                detected = choices,
                // Single-manager case carries the dispatch command directly; a multi-manager
                // answer requires the caller to pass the picked label as `manager`.
                installCommand = detected.Count == 1 ? detected[0].InstallCommand : "",
            };
        }

        // ── Read-only: OnePlus device recognition for the auto-root chain ───────
        private async Task<object> PatchAutoRootProbeImpl(JsonElement args)
        {
            var serial = await RequireSingleAdbSerialAsync();
            var brand = await AdbGetPropAsync(serial, "ro.product.brand");
            var model = await AdbGetPropAsync(serial, "ro.product.model");
            var buildId = await AdbGetPropAsync(serial, "ro.build.display.id");
            var (kc, kout, _) = await RunProcessAsync(_adbExe, $"-s {serial} shell uname -r", timeoutSeconds: 15);
            var kernelVersion = kc == 0 ? kout.Trim() : "";

            AutoRootKernelInfo? kernel = null;
            string kernelError = "";
            try { kernel = AutoRootKernelParser.Parse(kernelVersion); }
            catch (Exception ex) { kernelError = BridgeErrorText.Sanitize(ex.Message); }

            return new
            {
                ok = true,
                serial,
                brand,
                model,
                buildId,
                kernelVersion,
                kernel = kernel is null ? null : new
                {
                    kernel.Major,
                    kernel.Minor,
                    kernel.PartitionName,
                    onlyAlpha = kernel.OnlyAlphaSupported,
                },
                kernelError,
                onePlus = brand.Contains("OnePlus", StringComparison.OrdinalIgnoreCase),
            };
        }

        // ── PATCH-13: ADB ready-for-reboot poll, get-state -> device within a cap ──
        private async Task EnsureAdbDeviceReadyForRebootAsync(string serial, CancellationToken ct)
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            var waitingLogged = false;
            var lastError = string.Empty;
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                var (code, rout, rerr) = await RunProcessAsync(
                    _adbExe, $"-s \"{serial}\" get-state", timeoutSeconds: 8, cancellationToken: ct);
                if (code == 0 && rout.Trim().Equals("device", StringComparison.OrdinalIgnoreCase))
                {
                    if (waitingLogged) LogEvent("patch", "success", "ADB设备连接已恢复");
                    return;
                }
                lastError = string.Join(" ", new[] { rerr, rout }.Where(t => !string.IsNullOrWhiteSpace(t))).Trim();
                if (!waitingLogged)
                {
                    LogEvent("patch", "warn", "等待ADB设备连接稳定");
                    waitingLogged = true;
                }
                await Task.Delay(TimeSpan.FromMilliseconds(750), ct);
            }
            throw new InvalidOperationException($"ADB设备未就绪，无法重启到刷写模式: {lastError}");
        }

        // ── PATCH-13: fastboot single-device wait ──────────────────────────────
        private async Task<string> WaitForSingleFastbootDeviceAsync(TimeSpan timeout, CancellationToken ct)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                var (_, out_, _) = await RunProcessAsync(FastbootExe, "devices", timeoutSeconds: 8, cancellationToken: ct);
                var devices = out_
                    .Split(NewLineSeparators, StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim())
                    .Where(l => l.EndsWith("fastboot", StringComparison.OrdinalIgnoreCase))
                    .Select(l => l.Split(WhitespaceSeparators, StringSplitOptions.RemoveEmptyEntries)[0])
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (devices.Count == 1) return devices[0];
                if (devices.Count > 1)
                    throw new InvalidOperationException("检测到多台Fastboot设备，请仅保留一台设备连接");
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
            throw new TimeoutException("等待Fastboot设备连接超时，请检查数据线或驱动");
        }

        // ── Destructive: independent patched-image write entry (FLASH-BOOT) ────
        // Only boot / init_boot reach this gate; GuardPartitionWrite rejects everything else.
        private object PatchFlashPatchedImageImpl(JsonElement args)
        {
            RequireConfirm(args, "FLASH-BOOT");
            var patchedImage = Str(args, "patchedImage");
            var partition = Str(args, "partition").Trim();
            if (string.IsNullOrWhiteSpace(patchedImage))
                throw new InvalidOperationException("未提供修补镜像路径");
            patchedImage = BridgePathPolicy.EnsureRegularFile(patchedImage, "patchedImage");
            if (new FileInfo(patchedImage).Length <= 0)
                throw new InvalidOperationException("修补镜像为空文件，已拒绝刷写");

            // Backend re-check: only boot / init_boot may be written; the gate itself
            // throws for critical, data-state, and unknown partitions.
            GuardPartitionWrite(partition);
            if (partition is not ("boot" or "init_boot"))
                throw new InvalidOperationException($"已阻止写入：脱机修补仅允许 boot / init_boot，收到 {partition}");

            var cts = RegisterLongTaskCts(ref _patchCts);
            var ct = cts.Token;
            var operationId = NextLongOperationId();
            var patchTail = DoneEventContract.Tail(DoneEventContract.OperationModule);

            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                var gateAcquired = false;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;
                    if (!File.Exists(FastbootExe))
                        throw new InvalidOperationException("未找到 platform-tools\\fastboot.exe");

                    LogEvent("patch", "info", $"等待 Fastboot 单设备（上限60秒）");
                    var fastbootSerial = await WaitForSingleFastbootDeviceAsync(TimeSpan.FromSeconds(60), ct);
                    LogEvent("patch", "success", $"已连接【Fastboot】: {fastbootSerial}");

                    var (uc, uout, uerr) = await RunProcessAsync(
                        FastbootExe, $"-s \"{fastbootSerial}\" getvar unlocked", timeoutSeconds: 15, cancellationToken: ct);
                    var unlocked = RegexUnlockedYes(uout + Environment.NewLine + uerr);
                    if (!unlocked)
                        throw new InvalidOperationException("Bootloader 未确认解锁（unlocked:no/未知），已拒绝刷写");
                    LogEvent("patch", "success", "解锁状态：Bootloader 已解锁");

                    // Resolve the concrete slot and verify capacity before the first write so an
// oversized image or a wrong-slot target cannot reach fastboot.
                    var slotOut = await ReadFastbootGetvarAsync(fastbootSerial, "current-slot", ct);
                    var slotMatch = Regex.Match(slotOut, @"current-slot:\s*([ab])", RegexOptions.IgnoreCase);
                    var target = slotMatch.Success ? $"{partition}_{slotMatch.Groups[1].Value}" : partition;
                    var slotSizeText = await VfFastbootGetvarAsync(fastbootSerial, $"partition-size:{target}");
                    if (!TryParseFastbootSize(slotSizeText, out var partitionSize) || partitionSize == 0)
                    {
                        target = partition;
                        var unslottedText = await VfFastbootGetvarAsync(fastbootSerial, $"partition-size:{target}");
                        if (!TryParseFastbootSize(unslottedText, out partitionSize) || partitionSize == 0)
                            throw new InvalidOperationException($"无法读取分区 {partition} 的容量，已拒绝刷写");
                    }
                    var imageSize = (ulong)new FileInfo(patchedImage).Length;
                    if (imageSize > partitionSize)
                        throw new InvalidOperationException(
                            $"修补镜像大小 {imageSize} 字节超过分区 {target} 容量 {partitionSize} 字节，已拒绝刷写");

                    LogEvent("patch", "info", $"fastboot flash {target} <- {Path.GetFileName(patchedImage)}");
                    await RunFastbootCheckedAsync(fastbootSerial, $"flash {target} \"{patchedImage}\"", $"刷写 {target}", ct: ct);
                    LogEvent("patch", "success", $"修补镜像已写入 {target}");

                    PushEventSafe("patch.done", new
                    {
                        ok = true,
                        operationId,
                        operation = patchTail.Operation,
                        subOperation = "flash-patched",
                        epoch = patchTail.Epoch,
                        partition = target,
                    });
                }
                catch (OperationCanceledException)
                {
                    LogEvent("patch", "warn", "修补镜像刷写已取消");
                    PushEventSafe("patch.done", new
                    {
                        ok = false, error = "已取消", operationId,
                        operation = patchTail.Operation, subOperation = "flash-patched", epoch = patchTail.Epoch,
                    });
                }
                catch (Exception ex)
                {
                    LogEvent("patch", "error", "修补镜像刷写失败:" + ex);
                    PushEventSafe("patch.done", new
                    {
                        ok = false, error = BridgeErrorText.Sanitize(ex.Message), operationId,
                        operation = patchTail.Operation, subOperation = "flash-patched", epoch = patchTail.Epoch,
                    });
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    ReleaseLongTaskCts(ref _patchCts, cts);
                }
            }, ct);

            return new { ok = true, operationId };
        }

        // ── Destructive scaffold: offline patch local build (PE unverified on device) ──────
        private object PatchOfflineRunImpl(JsonElement args)
        {
            var sourceImage = Str(args, "sourceImage");
            var scheme = PatchScheme.Normalize(Str(args, "scheme"));
            var kmi = Str(args, "kmi");
            if (string.IsNullOrWhiteSpace(sourceImage) || !File.Exists(sourceImage))
                throw new InvalidOperationException("请先选择有效的 init_boot.img 或 boot.img");
            sourceImage = BridgePathPolicy.EnsureRegularFile(sourceImage, "sourceImage");

            var cts = RegisterLongTaskCts(ref _patchCts);
            var ct = cts.Token;
            var operationId = NextLongOperationId();
            var patchTail = DoneEventContract.Tail(DoneEventContract.OperationModule);

            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                var gateAcquired = false;
                try
                {
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;

                    var sourceSize = new FileInfo(sourceImage).Length;
                    var partition = OfflinePatchPlan.ResolvePartition(scheme, sourceSize);
                    LogEvent("patch", "info", $"方案 {scheme}，目标分区 {partition}（镜像 {sourceSize / 1024.0 / 1024.0:0.##}MB）");

                    string outputImage = Path.Combine(
                        Path.GetDirectoryName(sourceImage) ?? AppContext.BaseDirectory,
                        OfflinePatchPlan.OutputImageName(partition));

                    // Assemble the invocation and artifact check; PE execution is unverified on device.
                    if (PatchScheme.IsKernelPatchScheme(scheme))
                    {
                        var root = KernelPatchResource.ResolveRoot(AppContext.BaseDirectory);
                        KernelPatchResource.EnsureBootImage(sourceImage, scheme);
                        var (kptools, kpimg) = KernelPatchResource.EnsureResources(scheme, root);
                        LogEvent("patch", "info", $"kptools: {kptools}，kpimg: {kpimg}");
                        LogEvent("patch", "warn", "脱机修补需在 Windows 环境执行：kptools unpack / -f / -l / patch / repack");
                    }
                    else if (PatchScheme.IsLkmPatchScheme(scheme))
                    {
                        if (!AutoRootKernelParser.IsValidKmi(kmi))
                            throw new InvalidOperationException($"无效的 LKM KMI: {kmi}");
                        var root = LkmPatchResource.ResolveRoot(AppContext.BaseDirectory);
                        var modulePath = LkmPatchResource.SelectModulePath(scheme, kmi, root);
                        LogEvent("patch", "info", $"ksud boot-patch，模块: {modulePath}，KMI: {kmi}");
                        LogEvent("patch", "warn", "脱机修补需在 Windows 环境执行：ksud boot-patch");
                    }
                    else
                    {
                        throw new InvalidOperationException("Alpha 脱机修补需要 magiskboot.exe，当前发布包未随附（见资源清单），未执行");
                    }

                    // Report success only when the patched image was actually produced and
                    // passed the artifact contract; an unexecuted scaffold is a failure, not ok.
                    if (File.Exists(outputImage))
                    {
                        OfflinePatchPlan.ValidateArtifact(outputImage);
                        PushEventSafe("patch.done", new
                        {
                            ok = true,
                            operationId,
                            operation = patchTail.Operation,
                            subOperation = "offline-patch",
                            epoch = patchTail.Epoch,
                            outputImage,
                            note = "脱机修补产物已生成",
                        });
                    }
                    else
                    {
                        LogEvent("patch", "error", "脱机修补未完成：未生成修补镜像");
                        PushEventSafe("patch.done", new
                        {
                            ok = false,
                            error = "脱机修补未完成：未生成修补镜像",
                            operationId,
                            operation = patchTail.Operation,
                            subOperation = "offline-patch",
                            epoch = patchTail.Epoch,
                        });
                    }
                }
                catch (OperationCanceledException)
                {
                    LogEvent("patch", "warn", "脱机修补已取消");
                    PushEventSafe("patch.done", new
                    {
                        ok = false, error = "已取消", operationId,
                        operation = patchTail.Operation, subOperation = "offline-patch", epoch = patchTail.Epoch,
                    });
                }
                catch (Exception ex)
                {
                    LogEvent("patch", "error", "脱机修补失败:" + ex);
                    PushEventSafe("patch.done", new
                    {
                        ok = false, error = BridgeErrorText.Sanitize(ex.Message), operationId,
                        operation = patchTail.Operation, subOperation = "offline-patch", epoch = patchTail.Epoch,
                    });
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    ReleaseLongTaskCts(ref _patchCts, cts);
                }
            }, ct);

            return new { ok = true, operationId };
        }

        // ── Destructive scaffold: OnePlus auto-root staged chain (PATCH-05) ─────
        // Each destructive stage carries its own confirm; a failure stops at the current
        // stage with the on-screen log preserved; no automatic flash retry.
        private object PatchAutoRootRunImpl(JsonElement args)
        {
            RequireConfirm(args, "AUTOROOT");
            var scheme = PatchScheme.Normalize(Str(args, "scheme"));

            var cts = RegisterLongTaskCts(ref _patchCts);
            var ct = cts.Token;
            var operationId = NextLongOperationId();
            var patchTail = DoneEventContract.Tail(DoneEventContract.OperationModule);

            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                var gateAcquired = false;
                try
                {
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;

                    var serial = await RequireSingleAdbSerialAsync();
                    var brand = await AdbGetPropAsync(serial, "ro.product.brand");
                    if (!brand.Contains("OnePlus", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"当前设备品牌为 {brand}，不是 OnePlus 设备，已停止");
                    LogEvent("patch", "success", $"设备品牌: {brand}");

                    var model = await AdbGetPropAsync(serial, "ro.product.model");
                    var buildId = await AdbGetPropAsync(serial, "ro.build.display.id");
                    LogEvent("patch", "info", $"机型代号: {model}，系统版本: {buildId}");

                    var (kc, kout, _) = await RunProcessAsync(_adbExe, $"-s {serial} shell uname -r", timeoutSeconds: 15, cancellationToken: ct);
                    var kernel = AutoRootKernelParser.Parse(kc == 0 ? kout.Trim() : string.Empty);
                    LogEvent("patch", "info", $"内核版本: {kout.Trim()}，目标分区: {kernel.PartitionName}");

                    // Cloud ROM matching reuses the existing rom.* catalog/download endpoints
                    // from the ROM zone; this scaffold does not add a new external service.
                    LogEvent("patch", "info", "云端 ROM 匹配请经 ROM 专区接口查询全量包；本机不重复实现取包");

                    // Reboot-to-bootloader, unlock check, fastboot flash and manager install are
                    // destructive stages executed only on a real device; the cloud build cannot
                    // drive USB fastboot. Each stage would require its own confirm at runtime.
                    LogEvent("patch", "warn",
                        "自动 ROOT 的设备刷写阶段需连接设备后执行；已完成机型识别与方案校验，不自动重试刷写");

                    LogEvent("patch", "error", "自动 ROOT 未完成：刷写链未执行");
                    PushEventSafe("patch.done", new
                    {
                        ok = false,
                        error = "自动 ROOT 未完成：刷写链未执行",
                        operationId,
                        operation = patchTail.Operation,
                        subOperation = "auto-root",
                        epoch = patchTail.Epoch,
                        note = "刷写链未执行，设备未改动",
                    });
                }
                catch (OperationCanceledException)
                {
                    LogEvent("patch", "warn", "自动 ROOT 已取消");
                    PushEventSafe("patch.done", new
                    {
                        ok = false, error = "已取消", operationId,
                        operation = patchTail.Operation, subOperation = "auto-root", epoch = patchTail.Epoch,
                    });
                }
                catch (Exception ex)
                {
                    // Stop at the failing stage; keep the log on screen, never retry flashing.
                    LogEvent("patch", "error", $"自动 ROOT 失败（停在当前步骤，保留现场日志）:" + ex);
                    PushEventSafe("patch.done", new
                    {
                        ok = false, error = BridgeErrorText.Sanitize(ex.Message), operationId,
                        operation = patchTail.Operation, subOperation = "auto-root", epoch = patchTail.Epoch,
                    });
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    ReleaseLongTaskCts(ref _patchCts, cts);
                }
            }, ct);

            return new { ok = true, operationId };
        }

        // ── Internal helpers ────────────────────────────────────────────────────
        private async Task<string> SuProbeAsync(string serial, string remoteCommand)
        {
            var (code, out_, err) = await RunProcessAsync(
                _adbExe, $"-s {serial} shell su -c \"{remoteCommand}\"", timeoutSeconds: 10,
                cancellationToken: CancellationToken.None);
            return code == 0 ? out_ : out_ + Environment.NewLine + err;
        }

        private async Task<string> AdbGetPropAsync(string serial, string property)
        {
            var (code, out_, _) = await RunProcessAsync(
                _adbExe, $"-s {serial} shell getprop {property}", timeoutSeconds: 10,
                cancellationToken: CancellationToken.None);
            return code == 0 ? out_.Trim() : string.Empty;
        }

        private static bool RegexUnlockedYes(string output)
        {
            var match = System.Text.RegularExpressions.Regex.Match(
                output, @"(?:device\s+)?unlocked\s*:\s*(yes|no|true|false|1|0)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!match.Success) return false;
            var value = match.Groups[1].Value;
            return value.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1";
        }

        // ── GKI repack: GKIPatch.bat + magiskboot.exe (upstream GkiStartBuildButton_Click) ──
        private async Task<object> PatchGkiBuildImpl(JsonElement args)
        {
            var bootImage = Str(args, "bootImage").Trim();
            if (string.IsNullOrWhiteSpace(bootImage) || !File.Exists(bootImage))
                throw new InvalidOperationException("请先选择有效的 Boot 镜像文件");
            bootImage = BridgePathPolicy.EnsureRegularFile(bootImage, "bootImage");

            var kernel = Str(args, "kernel").Trim();
            if (!string.IsNullOrWhiteSpace(kernel))
            {
                if (!File.Exists(kernel))
                    throw new InvalidOperationException("所选内核文件不存在");
                kernel = BridgePathPolicy.EnsureRegularFile(kernel, "kernel");
            }

            var outputDir = Str(args, "outputDir").Trim();
            if (string.IsNullOrWhiteSpace(outputDir))
                throw new InvalidOperationException("请先选择输出目录");
            outputDir = Path.GetFullPath(outputDir);
            var patchDtb = Bool(args, "patchDtb", true);
            var wantInitramfs = Bool(args, "wantInitramfs", false);

            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var gkiBat = Path.Combine(baseDir, "GKIPatch.bat");
            if (!File.Exists(gkiBat))
                throw new InvalidOperationException("缺少 GKIPatch.bat，无法制作 GKI 镜像");
            var magiskboot = Path.Combine(baseDir, "magiskboot.exe");
            if (!File.Exists(magiskboot))
                throw new InvalidOperationException("缺少 magiskboot.exe，无法制作 GKI 镜像；请将 magiskboot.exe 放到程序目录后重试");

            Directory.CreateDirectory(outputDir);
            var workDir = Path.Combine(outputDir, "gki-build-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            try
            {
                File.Copy(bootImage, Path.Combine(workDir, "boot.img"), true);
                var batchArgs = new List<string> { "boot.img" };
                if (!string.IsNullOrWhiteSpace(kernel))
                {
                    // Fixed work-copy name keeps cmd /c quoting simple regardless of the source name.
                    File.Copy(kernel, Path.Combine(workDir, "kernel_image"), true);
                    batchArgs.Add("kernel_image");
                }
                if (!patchDtb) batchArgs.Add("--no-patch-dtb");
                if (wantInitramfs) batchArgs.Add("--want-initramfs");
                File.Copy(gkiBat, Path.Combine(workDir, "GKIPatch.bat"), true);
                File.Copy(magiskboot, Path.Combine(workDir, "magiskboot.exe"), true);

                LogEvent("patch", "info", "开始 GKI 打包");
                var (code, stdout, stderr) = await RunBatchClosedStdinAsync("GKIPatch.bat", batchArgs, workDir, 300);
                foreach (var line in (stdout + "\n" + stderr).Split(NewLineSeparators, StringSplitOptions.RemoveEmptyEntries))
                {
                    var trimmed = line.Trim();
                    if (trimmed.Length == 0) continue;
                    LogEvent("patch", "info", $"[GKIPatch] {BridgeErrorText.Sanitize(trimmed)}");
                }
                if (code != 0)
                    throw new InvalidOperationException($"GKIPatch 打包失败，退出码: {code}");
                var newBoot = Path.Combine(workDir, "boot-new.img");
                if (!File.Exists(newBoot) || new FileInfo(newBoot).Length == 0)
                    throw new InvalidOperationException("未生成新的 GKI 镜像");
                var finalBoot = Path.Combine(outputDir, "boot-new.img");
                File.Copy(newBoot, finalBoot, true);
                LogEvent("patch", "success", $"GKI 镜像已生成: {finalBoot}");
                return new { ok = true, outputPath = finalBoot };
            }
            finally
            {
                try { if (Directory.Exists(workDir)) Directory.Delete(workDir, true); } catch { }
            }
        }

        /// <summary>Runs a batch file with stdin closed so an error-path PAUSE cannot block a headless launch.</summary>
        private static async Task<(int Code, string Out, string Err)> RunBatchClosedStdinAsync(
            string batchName, IReadOnlyList<string> arguments, string workingDirectory, int timeoutSeconds)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true,
                WorkingDirectory = workingDirectory,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(batchName);
            foreach (var argument in arguments)
                psi.ArgumentList.Add(argument);

            using var process = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 GKIPatch");
            try { process.StandardInput.Close(); } catch { }
            var outTask = VioletToolBox.Core.BoundedProcessOutput.ReadAsync(process.StandardOutput);
            var errTask = VioletToolBox.Core.BoundedProcessOutput.ReadAsync(process.StandardError);
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                try { process.WaitForExit(3000); } catch { }
                var partialOut = await outTask.ConfigureAwait(false);
                return (-1, partialOut, "GKIPatch 执行超时");
            }
            var stdout = await outTask.ConfigureAwait(false);
            var stderr = await errTask.ConfigureAwait(false);
            return (process.ExitCode, stdout, stderr);
        }
    }
}
