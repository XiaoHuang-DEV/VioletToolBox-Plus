using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WpfApp1
{
    /// <summary>
    /// TWRP and EDL storage operations exposed to the WebUI: LUN formatting and
    /// partition read, write, and erase.
    /// </summary>
    public partial class WebUIWindow
    {
        // TWRP root directory candidates (su environment)
        private const string TwrpByNameDirs = "/dev/block/by-name /dev/block/bootdevice/by-name";

        // ═══════════ 1. edl.formatLun: format the specified LUN ═══════════
        private async Task<object> EdlFormatLun(JsonElement args)
        {
            var port = await ResolveEdlPortAsync(Str(args, "port"));
            var storage = StorageArg(args);
            var lunStr = Str(args, "lun");
            if (!int.TryParse(lunStr, out var lun) || lun < 0) throw new InvalidOperationException("缺少有效的 LUN 编号");
            var maxLun = MaxLunForStorage(storage);
            if (lun > maxLun)
                throw new InvalidOperationException($"LUN {lun} 超出 {storage} 允许范围 0..{maxLun}");
            // Safety gate: formatting a LUN is an irreversible destructive operation; the backend must validate the confirm word (the frontend requires manual entry of FORMAT-LUN{n})
            RequireConfirm(args, "FORMAT-LUN" + lun);
            var operationId = EdlLongTaskAsync(port, async (svc, rwmode, ct) =>
            {
                var table = await svc.ReadPartitionTableAsync(port, rwmode, ct) ?? throw new InvalidOperationException("读取分区表失败");
                var lunParts = table.Where(p => p.Lun == lun).ToList();
                // Fail-closed hard gate: LUN0 and any LUN carrying GPT/boot-chain/critical
                // entries are rejected before any format command reaches the service layer.
                GuardFormatLun(lun, lunParts);
                LogEvent("edl", "info", $"LUN{lun} 含 {lunParts.Count} 个分区：{string.Join(", ", lunParts.Select(p => p.Name).Take(12))}{(lunParts.Count > 12 ? " ..." : "")}");
                LogEvent("edl", "warn", $"正在格式化 LUN{lun}（清零分区头部 + 擦除主备 GPT，高危！）...");
                ctCheck();
                var ok = await svc.FormatLunAsync(port, rwmode, lun, ct);
                if (!ok)
                    throw new InvalidOperationException($"LUN{lun} 格式化失败。");
                LogEvent("edl", "success", $"LUN{lun} 格式化完成");
            }, storage);
            return new { ok = true, operationId };
        }

        // ═══════════ 2. twrp.readTable: read the partition table in TWRP mode ═══════════
        private async Task<object> TwrpReadTable()
        {
            if (!await TryAcquireDeviceOperationGateAsync())
                return new { ok = false, reason = "busy", message = "有其它设备操作在进行，请等待当前操作完成后再试。" };
            try
            {
                var serial = await RequireSingleAdbSerialAsync();
                var prefix = await AdbRootPrefixAsync(serial);
                var cmd = $"for f in {TwrpByNameDirs}; do ls -1 $f 2>/dev/null; done | sort -u";
                var (code, out_, err) = await RunProcessAsync(_adbExe, $"-s {serial} {prefix} \"{cmd}\"", timeoutSeconds: 15);
                if (code != 0) throw new InvalidOperationException("读取分区表失败: " + (out_ + err).Trim());
                var names = out_.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim())
                    .Where(l => !string.IsNullOrWhiteSpace(l))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                LogEvent("twrp", "success", $"读取到 {names.Count} 个分区: {string.Join(", ", names.Take(24))}{(names.Count > 24 ? " ..." : "")}");
                return new { ok = true, partitions = names.Select(n => new { name = n }).ToArray() };
            }
            finally
            {
                DeviceOperationGate.Release();
            }
        }

        // TWRP common: locate the partition block device
        private async Task<string> ResolveTwrpBlockDeviceAsync(string serial, string prefix, string partition)
        {
            partition = NormalizePartition(partition);
            var (_, lout, _) = await RunProcessAsync(_adbExe, $"-s {serial} {prefix} \"ls -l /dev/block/by-name/{partition} 2>/dev/null || ls -l /dev/block/bootdevice/by-name/{partition} 2>/dev/null\"", timeoutSeconds: 15);
            var dev = Regex.Match(lout, @"(/dev/block/\S+)\s*$", RegexOptions.Multiline).Groups[1].Value.Trim();
            if (string.IsNullOrEmpty(dev)) throw new InvalidOperationException($"未找到分区 {partition} 的块设备");
            if (!BridgePathPolicy.IsSafeDevicePath(dev))
                throw new InvalidOperationException($"块设备路径非法，已拒绝: {dev}");
            return dev;
        }

        // ═══════════ 3. twrp.backupPartition: read back a partition in TWRP ═══════════
        private object TwrpBackupPartition(JsonElement args)
        {
            var partition = Str(args, "partition");
            var destDir = Str(args, "destDir");
            if (string.IsNullOrWhiteSpace(partition)) throw new InvalidOperationException("缺少 partition");
            if (string.IsNullOrWhiteSpace(destDir)) throw new InvalidOperationException("缺少 destDir");
            partition = NormalizePartition(partition);
            destDir = VioletToolBox.Core.SafePath.ValidateUserOutputDirectory(destDir, "destDir");
            var outputPath = VioletToolBox.Core.SafePath.ValidateNewOutputFile(
                Path.Combine(destDir, partition + ".img"), "destDir");
            var cts = new CancellationTokenSource();
            _basicCts.Replace(cts);
            if (!_basicCts.TryGetToken(out var ct))
                throw new InvalidOperationException("任务槽已关闭，请重试");
            var operationId = NextLongOperationId();
            const string operation = TwrpCompletion.OperationBackup;
            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                var gateAcquired = false;
                string serial = "";
                try
                {
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;
                    Directory.CreateDirectory(destDir);
                    serial = await RequireSingleAdbSerialAsync();
                    var prefix = await AdbRootPrefixAsync(serial);
                    var safeName = Regex.Replace(partition, @"[^A-Za-z0-9_\-]", "_");
                    var remote = $"/sdcard/violet_twrp_{safeName}.img";
                    try
                    {
                        var dev = await ResolveTwrpBlockDeviceAsync(serial, prefix, partition);
                        LogEvent("twrp", "info", $"回读 {partition}（{dev}）-> 设备临时文件...");
                        var (dc, dout, de) = await RunProcessAsync(_adbExe, $"-s {serial} {prefix} \"dd if={dev} of={remote} bs=4M\"", cancellationToken: ct, timeoutSeconds: 0);
                        if (dc != 0) throw new InvalidOperationException("dd 回读失败: " + (dout + de).Trim());
                        LogEvent("twrp", "info", $"拉取到本地 {destDir} ...");
                        var (pc, pout, pe) = await RunProcessAsync(_adbExe, $"-s {serial} pull \"{remote}\" \"{outputPath}\"", cancellationToken: ct, timeoutSeconds: 0);
                        if (pc != 0) throw new InvalidOperationException("pull 失败: " + (pout + pe).Trim());
                        LogEvent("twrp", "success", $"分区 {partition} 已回读 -> {outputPath}");
                    }
                    finally
                    {
                        try
                        {
                            await RunProcessAsync(_adbExe, $"-s {serial} shell rm -f {remote}", cancellationToken: ct, timeoutSeconds: 15);
                        }
                        catch (Exception cleanupEx)
                        {
                            LogEvent("twrp", "warn", $"设备临时镜像清理失败: {cleanupEx.Message}");
                        }
                    }
                    PushEventSafe(TwrpCompletion.Channel, TwrpCompletion.Succeeded(operationId, operation));
                }
                catch (OperationCanceledException)
                {
                    LogEvent("twrp", "warn", "回读已取消");
                    PushEventSafe(TwrpCompletion.Channel, TwrpCompletion.Cancelled(operationId, operation));
                }
                catch (Exception ex)
                {
                    LogEvent("twrp", "error", "回读失败: " + ex);
                    PushEventSafe(TwrpCompletion.Channel, TwrpCompletion.Failed(operationId, operation, BridgeErrorText.Sanitize(ex.Message)));
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    _basicCts.Clear(cts);
                }
            }, ct);
            return new { ok = true, operationId };
        }

        // ═══════════ 4. twrp.writePartition: write a partition in TWRP ═══════════
        private object TwrpWritePartition(JsonElement args)
        {
            var partition = Str(args, "partition");
            var file = Str(args, "file");
            if (string.IsNullOrWhiteSpace(partition)) throw new InvalidOperationException("缺少 partition");
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) throw new InvalidOperationException("缺少有效的镜像文件");
            file = VioletToolBox.Core.SafePath.ValidateUserOutputFile(file, "file");
            file = BridgePathPolicy.EnsureRegularFile(file, "file");
            // Safety gate: critical partitions reject writes; boot/recovery and irreplaceable
            // state partitions require the shared FLASH-BOOT word, not the partition name.
            GuardPartitionWrite(partition);
            RequireConfirm(args, "FLASH-BOOT");
            var cts = new CancellationTokenSource();
            _basicCts.Replace(cts);
            if (!_basicCts.TryGetToken(out var ct))
                throw new InvalidOperationException("任务槽已关闭，请重试");
            var operationId = NextLongOperationId();
            const string operation = TwrpCompletion.OperationWrite;
            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                var gateAcquired = false;
                string serial = "";
                string prefix = "";
                string remote = "";
                string dev = "";
                try
                {
                    var cancelledAfterLanding = await AtomicStageRunner.RunAsync(
                        preflight: async token =>
                        {
                            await DeviceOperationGate.WaitAsync(token);
                            gateAcquired = true;
                            serial = await RequireSingleAdbSerialAsync();
                            prefix = await AdbRootPrefixAsync(serial);
                            var safeName = Regex.Replace(partition, @"[^A-Za-z0-9_\-]", "_");
                            remote = $"/sdcard/violet_twrp_{safeName}.img";
                            dev = await ResolveTwrpBlockDeviceAsync(serial, prefix, partition);
                            var localSize = (ulong)new FileInfo(file).Length;
                            if (localSize == 0)
                                throw new InvalidOperationException("镜像文件为空，拒绝写入分区。");
                            var (sc, sout, serr) = await RunProcessAsync(_adbExe, $"-s {serial} {prefix} \"blockdev --getsize64 {dev}\"", cancellationToken: token, timeoutSeconds: 15);
                            if (sc != 0 || !ulong.TryParse(sout.Trim(), out var deviceSize) || deviceSize == 0)
                                throw new InvalidOperationException(
                                    $"无法读取目标分区容量，拒绝写入（{partition}: {(sout + serr).Trim()}）。");
                            if (localSize > deviceSize)
                                throw new InvalidOperationException(
                                    $"镜像大小 {localSize} 字节超过分区 {partition} 容量 {deviceSize} 字节，拒绝写入。");
                            LogEvent("twrp", "info", $"推送镜像到设备临时文件（{localSize} / {deviceSize} 字节）...");
                            var (pc, pout, pe) = await RunProcessAsync(_adbExe, $"-s {serial} push \"{file}\" \"{remote}\"", cancellationToken: token, timeoutSeconds: 0);
                            if (pc != 0) throw new InvalidOperationException("push 失败: " + (pout + pe).Trim());
                            var (rc, rout, rerr) = await RunProcessAsync(_adbExe, $"-s {serial} shell \"stat -c %s {remote}\"", cancellationToken: token, timeoutSeconds: 15);
                            if (rc != 0 || !ulong.TryParse(rout.Trim(), out var remoteSize) || remoteSize != localSize)
                                throw new InvalidOperationException(
                                    $"推送后文件大小校验失败（本地 {localSize}，远程 {(rout + rerr).Trim()}）。");
                        },
                        atomic: async () =>
                        {
                            LogEvent("twrp", "warn", $"写入 {partition}（{dev}）...");
                            // Cancellation is suppressed for dd: an interrupted write leaves a
                            // half-flashed partition. The cancel request is recorded, not acted on, here.
                            var (dc, dout, de) = await RunProcessAsync(_adbExe, $"-s {serial} {prefix} \"dd if={remote} of={dev} bs=4M\"", cancellationToken: CancellationToken.None, timeoutSeconds: 0);
                            if (dc != 0) throw new InvalidOperationException("dd 写入失败: " + (dout + de).Trim());
                        },
                        flush: async () =>
                        {
                            // Flush the device write cache before the cancel can take effect.
                            var (fc, fout, ferr) = await RunProcessAsync(_adbExe, $"-s {serial} {prefix} \"sync\"", cancellationToken: CancellationToken.None, timeoutSeconds: 30);
                            if (fc != 0) throw new InvalidOperationException("sync 落盘失败: " + (fout + ferr).Trim());
                        }, ct);

                    if (cancelledAfterLanding)
                    {
                        // The write landed intact; the recorded cancel only marks the task cancelled now.
                        LogEvent("twrp", "warn", "取消请求已记录：写入已完整落盘，任务按取消结束。");
                        throw new OperationCanceledException();
                    }
                    LogEvent("twrp", "success", $"分区 {partition} 写入完成");
                    PushEventSafe(TwrpCompletion.Channel, TwrpCompletion.Succeeded(operationId, operation));
                }
                catch (OperationCanceledException)
                {
                    LogEvent("twrp", "warn", "写入已取消");
                    PushEventSafe(TwrpCompletion.Channel, TwrpCompletion.Cancelled(operationId, operation));
                }
                catch (Exception ex)
                {
                    LogEvent("twrp", "error", "写入失败: " + ex);
                    PushEventSafe(TwrpCompletion.Channel, TwrpCompletion.Failed(operationId, operation, BridgeErrorText.Sanitize(ex.Message)));
                }
                finally
                {
                    if (!string.IsNullOrEmpty(remote))
                    {
                        try
                        {
                            await RunProcessAsync(_adbExe, $"-s {serial} shell rm -f {remote}", cancellationToken: ct, timeoutSeconds: 15);
                        }
                        catch (Exception cleanupEx)
                        {
                            LogEvent("twrp", "warn", $"设备临时镜像清理失败: {cleanupEx.Message}");
                        }
                    }
                    if (gateAcquired) DeviceOperationGate.Release();
                    _basicCts.Clear(cts);
                }
            }, ct);
            return new { ok = true, operationId };
        }

        // ═══════════ 5. twrp.erasePartition: erase a whole partition in TWRP ═══════════
        private object TwrpErasePartition(JsonElement args)
        {
            var partition = Str(args, "partition");
            if (string.IsNullOrWhiteSpace(partition)) throw new InvalidOperationException("缺少 partition");
            // Safety gate: critical/boot partitions reject erase; erasable partitions require manual partition-name confirmation (backend strong validation)
            GuardPartitionErase(partition);
            RequireConfirm(args, partition);
            var cts = new CancellationTokenSource();
            _basicCts.Replace(cts);
            if (!_basicCts.TryGetToken(out var ct))
                throw new InvalidOperationException("任务槽已关闭，请重试");
            var operationId = NextLongOperationId();
            const string operation = TwrpCompletion.OperationErase;
            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                var gateAcquired = false;
                string serial = "";
                string prefix = "";
                string dev = "";
                long sizeBytes = 0;
                try
                {
                    var cancelledAfterLanding = await AtomicStageRunner.RunAsync(
                        preflight: async token =>
                        {
                            await DeviceOperationGate.WaitAsync(token);
                            gateAcquired = true;
                            serial = await RequireSingleAdbSerialAsync();
                            prefix = await AdbRootPrefixAsync(serial);
                            dev = await ResolveTwrpBlockDeviceAsync(serial, prefix, partition);
                            var (sc, sout, serr) = await RunProcessAsync(_adbExe,
                                $"-s {serial} {prefix} \"blockdev --getsize64 {dev} 2>/dev/null || stat -c %s {dev} 2>/dev/null\"",
                                cancellationToken: token, timeoutSeconds: 15);
                            if (sc != 0 || !long.TryParse(sout.Trim(), out sizeBytes) || sizeBytes <= 0)
                                throw new InvalidOperationException(
                                    $"无法确定分区 {partition} 的容量，拒绝执行无上限擦除（{(sout + serr).Trim()}）。");
                            if (sizeBytes % 4096 != 0)
                                throw new InvalidOperationException(
                                    $"分区 {partition} 容量 {sizeBytes} 不是 4096 字节对齐，拒绝执行擦除。");
                        },
                        atomic: async () =>
                        {
                            var blockCount = sizeBytes / 4096;
                            LogEvent("twrp", "warn", $"正在擦除 {partition}（{dev}，{sizeBytes} 字节，整分区清零，不可恢复！）...");
                            // Cancellation is suppressed for dd: an interrupted erase leaves a
                            // half-cleared partition. The cancel request is recorded, not acted on, here.
                            var (dc, dout, de) = await RunProcessAsync(_adbExe,
                                $"-s {serial} {prefix} \"dd if=/dev/zero of={dev} bs=4096 count={blockCount}\"",
                                cancellationToken: CancellationToken.None, timeoutSeconds: 0);
                            if (dc != 0 || Regex.IsMatch(dout + de, @"(?i)\b(error|failed|no space)\b"))
                                throw new InvalidOperationException("擦除失败: " + (dout + de).Trim());
                        },
                        flush: async () =>
                        {
                            // Flush the device write cache before the cancel can take effect.
                            var (fc, fout, ferr) = await RunProcessAsync(_adbExe, $"-s {serial} {prefix} \"sync\"", cancellationToken: CancellationToken.None, timeoutSeconds: 30);
                            if (fc != 0) throw new InvalidOperationException("sync 落盘失败: " + (fout + ferr).Trim());
                        }, ct);

                    if (cancelledAfterLanding)
                    {
                        // The erase landed intact; the recorded cancel only marks the task cancelled now.
                        LogEvent("twrp", "warn", "取消请求已记录：擦除已完整落盘，任务按取消结束。");
                        throw new OperationCanceledException();
                    }
                    var erasedBlocks = sizeBytes / 4096;
                    LogEvent("twrp", "success", $"分区 {partition} 已擦除（{erasedBlocks} 个 4096 字节块）");
                    PushEventSafe(TwrpCompletion.Channel, TwrpCompletion.Succeeded(operationId, operation));
                }
                catch (OperationCanceledException)
                {
                    LogEvent("twrp", "warn", "擦除已取消");
                    PushEventSafe(TwrpCompletion.Channel, TwrpCompletion.Cancelled(operationId, operation));
                }
                catch (Exception ex)
                {
                    LogEvent("twrp", "error", "擦除失败: " + ex);
                    PushEventSafe(TwrpCompletion.Channel, TwrpCompletion.Failed(operationId, operation, BridgeErrorText.Sanitize(ex.Message)));
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    _basicCts.Clear(cts);
                }
            }, ct);
            return new { ok = true, operationId };
        }
    }
}
