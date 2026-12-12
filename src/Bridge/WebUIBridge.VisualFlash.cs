using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using OplusEdlTool.Services;
using VioletToolBox.Core;

namespace WpfApp1
{
    /// <summary>
    /// Visual partition workspace: the WebUI counterpart of the original
    /// ADB/Fastboot partition table. It deliberately reads the live GPT instead
    /// of trusting the row values sent by the frontend, and every write or erase
    /// passes through the shared partition gates before any device command.
    /// </summary>
    public partial class WebUIWindow
    {
        private static readonly char[] VfLineSeparators = { '\r', '\n' };
        private static readonly char[] VfTokenSeparators = { ' ', '\t' };

        private readonly OperationCtsSlot _vfCts = new();

        private sealed class VisualGptPartition
        {
            public string Name { get; init; } = string.Empty;
            public int Lun { get; init; }
            public int SectorSize { get; init; }
            public ulong FirstLba { get; init; }
            public ulong LastLba { get; init; }
            public ulong SectorCount => LastLba - FirstLba + 1;
            public ulong SizeBytes => checked(SectorCount * (ulong)SectorSize);
        }

        private sealed class VisualGptDisk
        {
            public string BlockName { get; init; } = string.Empty;
            public int Lun { get; init; }
            public int SectorSize { get; init; }
            public ulong MainSectorCount { get; init; }
            public ulong BackupStartLba { get; init; }
            public ulong BackupSectorCount { get; init; }
            public byte[] MainBytes { get; init; } = Array.Empty<byte>();
            public byte[] BackupBytes { get; init; } = Array.Empty<byte>();
            public List<VisualGptPartition> Partitions { get; init; } = new();
        }

        private sealed class VisualPartitionRequest
        {
            public string Name { get; init; } = string.Empty;
            public int Lun { get; init; }
            public ulong FirstLba { get; init; }
            public ulong LastLba { get; init; }
            public ulong SizeBytes { get; init; }
            public int SectorSize { get; init; }
            public string File { get; set; } = string.Empty;
        }

        private sealed class VisualPartitionRow
        {
            [JsonPropertyName("name")] public string Name { get; init; } = string.Empty;
            [JsonPropertyName("lun")] public int Lun { get; init; }
            [JsonPropertyName("firstLba")] public ulong FirstLba { get; init; }
            [JsonPropertyName("lastLba")] public ulong LastLba { get; init; }
            [JsonPropertyName("sizeBytes")] public ulong SizeBytes { get; init; }
            [JsonPropertyName("sectorSize")] public int SectorSize { get; init; }
            [JsonPropertyName("size")] public string Size { get; init; } = string.Empty;
            [JsonPropertyName("start")] public string Start { get; init; } = string.Empty;
            [JsonPropertyName("end")] public string End { get; init; } = string.Empty;
            [JsonPropertyName("writable")] public bool Writable { get; init; }
            [JsonPropertyName("erasable")] public bool Erasable { get; init; }
            [JsonPropertyName("blockName")] public string BlockName { get; init; } = string.Empty;
            [JsonPropertyName("file")] public string File { get; init; } = string.Empty;
        }

        private static readonly Regex VisualPartitionNamePattern =
            new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant);

        // ════════════════════════ public bridge methods ════════════════════════

        private async Task<object> VfDetectAsync()
        {
            var adb = await VfDetectAdbAsync();
            if (adb != null) return adb;

            var fastboot = await VfDetectFastbootAsync();
            if (fastboot != null) return fastboot;

            return new
            {
                ok = true,
                mode = "none",
                serial = "",
                product = "",
                slot = "",
                unlocked = "",
                message = "未检测到 ADB 或 Fastboot 设备",
            };
        }

        private async Task<string> VfDetectModeAsync()
        {
            if (await VfDetectAdbAsync() != null) return "adb";
            if (await VfDetectFastbootAsync() != null) return "fastboot";
            return "none";
        }

        private async Task<object?> VfDetectAdbAsync()
        {
            if (!File.Exists(_adbExe)) return null;
            var (_, output, _) = await RunProcessAsync(_adbExe, "devices", timeoutSeconds: 15);
            var serials = ParseAdbSerials(output);
            if (serials.Count != 1) return null;

            var serial = ValidateAdbSerial(serials[0]);
            var (_, props, _) = await RunProcessAsync(_adbExe, $"-s {serial} shell getprop", timeoutSeconds: 20);
            var values = ParseGetPropOutput(props);
            values.TryGetValue("ro.product.device", out var device);
            values.TryGetValue("ro.product.model", out var model);
            values.TryGetValue("ro.boot.slot_suffix", out var slot);
            values.TryGetValue("ro.boot.flash.locked", out var locked);

            return new
            {
                ok = true,
                mode = "adb",
                serial,
                product = string.IsNullOrWhiteSpace(device) ? model : device,
                model,
                slot,
                unlocked = string.IsNullOrWhiteSpace(locked) ? "" : locked == "1" ? "locked" : "unlocked",
                message = "ADB 已连接；读取物理 GPT 需要 root",
            };
        }

        private async Task<object?> VfDetectFastbootAsync()
        {
            if (!File.Exists(FastbootExe)) return null;
            var (_, output, _) = await RunProcessAsync(FastbootExe, "devices", timeoutSeconds: 15);
            var serials = ParseFastbootSerials(output);
            if (serials.Count != 1) return null;

            var serial = ValidateAdbSerial(serials[0]);
            var product = await VfFastbootGetvarAsync(serial, "product");
            var slot = await VfFastbootGetvarAsync(serial, "current-slot");
            var unlocked = await VfFastbootGetvarAsync(serial, "unlocked");

            return new
            {
                ok = true,
                mode = "fastboot",
                serial,
                product,
                model = "",
                slot,
                unlocked,
                message = "Fastboot 已连接；分区表来自 getvar all",
            };
        }

        private async Task<object> VfReadTableAsync(JsonElement args)
        {
            var mode = NormalizeVfMode(Str(args, "mode", "auto"));
            if (mode == "auto")
            {
                mode = await VfDetectModeAsync();
                if (mode == "none") throw new InvalidOperationException("未检测到 ADB 或 Fastboot 设备");
            }

            if (mode == "adb")
            {
                var serial = await RequireSingleAdbSerialAsync();
                serial = ValidateAdbSerial(serial);
                var prefix = await AdbRootPrefixAsync(serial);
                var disks = await VfReadDeviceGptDisksAsync(serial, prefix, CancellationToken.None);
                var rows = disks
                    .SelectMany(disk => disk.Partitions.Select(part => VfPartitionRow(part, disk)))
                    .OrderBy(row => row.Lun)
                    .ThenBy(row => row.FirstLba)
                    .ToArray();
                return new { ok = true, mode, serial, product = await VfAdbGetPropAsync(serial, "ro.product.device"), partitions = rows };
            }

            if (mode == "fastboot")
            {
                var serial = await RequireSingleFastbootSerialAsync();
                serial = ValidateAdbSerial(serial);
                var rows = await VfReadFastbootPartitionsAsync(serial);
                return new
                {
                    ok = true,
                    mode,
                    serial,
                    product = await VfFastbootGetvarAsync(serial, "product"),
                    partitions = rows,
                };
            }

            throw new InvalidOperationException($"不支持的可视刷写模式: {mode}");
        }

        private static VisualPartitionRow VfPartitionRow(VisualGptPartition part, VisualGptDisk disk) => new()
        {
            Name = part.Name,
            Lun = part.Lun,
            FirstLba = part.FirstLba,
            LastLba = part.LastLba,
            SizeBytes = part.SizeBytes,
            SectorSize = part.SectorSize,
            Size = FormatBytes(part.SizeBytes),
            Start = part.FirstLba.ToString(CultureInfo.InvariantCulture),
            End = part.LastLba.ToString(CultureInfo.InvariantCulture),
            Writable = !IsVfWriteBlocked(part.Name),
            Erasable = !IsVfEraseBlocked(part.Name),
            BlockName = disk.BlockName,
            File = "",
        };

        private async Task<object> VfReadPartitionsAsync(JsonElement args)
        {
            var destDir = SafePath.ValidateUserOutputDirectory(Str(args, "destDir"), "destDir");
            Directory.CreateDirectory(destDir);
            var extension = Str(args, "extension", "img").Trim().TrimStart('.').ToLowerInvariant();
            if (extension is not ("img" or "bin"))
                throw new InvalidOperationException("回读格式只允许 img 或 bin");
            var exportXml = Bool(args, "exportXml");
            var expectedSerial = ParseExpectedVisualSerial(args);
            var requests = ParseVisualRequests(args, requireFile: false);

            if (requests.Count == 0)
                throw new InvalidOperationException("请先选择要回读的分区");
            EnsureUniqueVisualRequests(requests);
            foreach (var request in requests)
                ValidateVisualPartitionName(request.Name);

            var operationId = NextLongOperationId();
            var cts = new CancellationTokenSource();
            _vfCts.Replace(cts);
            if (!_vfCts.TryGetToken(out var ct))
                throw new InvalidOperationException("任务槽已关闭，请重试");

            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async token =>
            {
                var gateAcquired = false;
                try
                {
                    await DeviceOperationGate.WaitAsync(token);
                    gateAcquired = true;
                    var serial = ValidateAdbSerial(await RequireSingleAdbSerialAsync());
                    EnsureVisualSerial(serial, expectedSerial);
                    var prefix = await AdbRootPrefixAsync(serial);
                    var disks = await VfReadDeviceGptDisksAsync(serial, prefix, token);
                    var selected = ValidateRequestsAgainstGpt(requests, disks);
                    var (files, xmlFiles) = await VfRunPartitionReadbackAsync(
                        serial, prefix, disks, selected, destDir, extension, exportXml, operationId, token);

                    LogEvent("vf", "success", $"回读完成：{files.Count} 个分区，{xmlFiles.Count} 个 XML");
                    PushEventSafe(VisualFlashCompletion.Channel,
                        VisualFlashCompletion.Succeeded(operationId, VisualFlashCompletion.OperationRead, destDir, files, xmlFiles));
                }
                catch (OperationCanceledException)
                {
                    LogEvent("vf", "warn", "回读已取消");
                    PushEventSafe(VisualFlashCompletion.Channel, VisualFlashCompletion.Cancelled(operationId, VisualFlashCompletion.OperationRead));
                }
                catch (Exception ex)
                {
                    LogEvent("vf", "error", "回读失败: " + BridgeErrorText.Sanitize(ex.Message));
                    PushEventSafe(VisualFlashCompletion.Channel,
                        VisualFlashCompletion.Failed(operationId, VisualFlashCompletion.OperationRead, BridgeErrorText.Sanitize(ex.Message)));
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    _vfCts.Clear(cts);
                }
            }, ct);

            return new { ok = true, operationId };
        }

        private async Task<object> VfBackupGptAsync(JsonElement args)
        {
            var destRoot = SafePath.ValidateUserOutputDirectory(Str(args, "destDir"), "destDir");
            var exportXml = Bool(args, "exportXml");
            var expectedSerial = ParseExpectedVisualSerial(args);
            var operationId = NextLongOperationId();
            var cts = new CancellationTokenSource();
            _vfCts.Replace(cts);
            if (!_vfCts.TryGetToken(out var ct))
                throw new InvalidOperationException("任务槽已关闭，请重试");

            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async token =>
            {
                var gateAcquired = false;
                try
                {
                    await DeviceOperationGate.WaitAsync(token);
                    gateAcquired = true;
                    var serial = ValidateAdbSerial(await RequireSingleAdbSerialAsync());
                    EnsureVisualSerial(serial, expectedSerial);
                    var prefix = await AdbRootPrefixAsync(serial);
                    var disks = await VfReadDeviceGptDisksAsync(serial, prefix, token);
                    var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
                    var destDir = Path.Combine(destRoot, $"GPT_Backup_{stamp}");
                    Directory.CreateDirectory(destDir);
                    var files = new List<string>();
                    foreach (var disk in disks)
                    {
                        token.ThrowIfCancellationRequested();
                        var main = SafePath.ValidateNewOutputFile(Path.Combine(destDir, $"gpt_main{disk.Lun}.bin"), "gpt_main");
                        var backup = SafePath.ValidateNewOutputFile(Path.Combine(destDir, $"gpt_backup{disk.Lun}.bin"), "gpt_backup");
                        await File.WriteAllBytesAsync(main, disk.MainBytes, token);
                        await File.WriteAllBytesAsync(backup, disk.BackupBytes, token);
                        files.Add(main);
                        files.Add(backup);
                    }
                    var xmlFiles = exportXml
                        ? await VfWriteGptBinsAndXmlAsync(destDir, disks, new List<VisualSelection>(), token, writeGptBins: false)
                        : new List<string>();
                    LogEvent("vf", "success", $"GPT 备份完成：{files.Count} 个文件，{xmlFiles.Count} 个 XML");
                    PushEventSafe(VisualFlashCompletion.Channel,
                        VisualFlashCompletion.Succeeded(operationId, VisualFlashCompletion.OperationBackupGpt, destDir, files, xmlFiles));
                }
                catch (OperationCanceledException)
                {
                    LogEvent("vf", "warn", "GPT 备份已取消");
                    PushEventSafe(VisualFlashCompletion.Channel, VisualFlashCompletion.Cancelled(operationId, VisualFlashCompletion.OperationBackupGpt));
                }
                catch (Exception ex)
                {
                    LogEvent("vf", "error", "GPT 备份失败: " + BridgeErrorText.Sanitize(ex.Message));
                    PushEventSafe(VisualFlashCompletion.Channel,
                        VisualFlashCompletion.Failed(operationId, VisualFlashCompletion.OperationBackupGpt, BridgeErrorText.Sanitize(ex.Message)));
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    _vfCts.Clear(cts);
                }
            }, ct);

            return new { ok = true, operationId };
        }

        private object VfWriteSelected(JsonElement args)
        {
            var mode = NormalizeVfMode(Str(args, "mode"));
            if (mode is not ("adb" or "fastboot"))
                throw new InvalidOperationException("请指定写入模式 adb 或 fastboot");
            RequireConfirm(args, "FLASH-BOOT");
            var expectedSerial = ParseExpectedVisualSerial(args);
            var requests = ParseVisualRequests(args, requireFile: true);
            if (requests.Count == 0) throw new InvalidOperationException("请先选择要写入的分区");
            EnsureUniqueVisualRequests(requests);
            foreach (var request in requests)
            {
                ValidateVisualPartitionName(request.Name);
                GuardPartitionWrite(request.Name);
                request.File = BridgePathPolicy.EnsureRegularFile(request.File, "file");
            }

            var reboot = Bool(args, "reboot");
            var operationId = NextLongOperationId();
            var cts = new CancellationTokenSource();
            _vfCts.Replace(cts);
            if (!_vfCts.TryGetToken(out var ct))
                throw new InvalidOperationException("任务槽已关闭，请重试");

            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async token =>
            {
                var gateAcquired = false;
                var serial = "";
                var prefix = "";
                try
                {
                    await DeviceOperationGate.WaitAsync(token);
                    gateAcquired = true;
                    if (mode == "adb")
                    {
                        serial = ValidateAdbSerial(await RequireSingleAdbSerialAsync());
                        EnsureVisualSerial(serial, expectedSerial);
                        prefix = await AdbRootPrefixAsync(serial);
                        var disks = await VfReadDeviceGptDisksAsync(serial, prefix, token);
                        ValidateRequestsAgainstGpt(requests, disks);
                        await VfWriteAdbAsync(serial, prefix, requests, operationId, token);
                        if (reboot && !token.IsCancellationRequested)
                        {
                            LogEvent("vf", "info", "写入完成，正在重启设备...");
                            await RunProcessAsync(_adbExe, $"-s {serial} reboot", cancellationToken: CancellationToken.None, timeoutSeconds: 30);
                        }
                    }
                    else
                    {
                        serial = ValidateAdbSerial(await RequireSingleFastbootSerialAsync());
                        EnsureVisualSerial(serial, expectedSerial);
                        await VfWriteFastbootAsync(serial, requests, operationId, token);
                        if (reboot && !token.IsCancellationRequested)
                        {
                            LogEvent("vf", "info", "写入完成，正在重启到系统...");
                            await RunProcessAsync(FastbootExe, $"-s {serial} reboot", cancellationToken: CancellationToken.None, timeoutSeconds: 30);
                        }
                    }

                    LogEvent("vf", "success", $"选定分区写入完成（{requests.Count} 个）");
                    PushEventSafe(VisualFlashCompletion.Channel,
                        VisualFlashCompletion.Succeeded(operationId, VisualFlashCompletion.OperationWrite));
                }
                catch (OperationCanceledException)
                {
                    LogEvent("vf", "warn", "写入已取消；已开始的设备写入会完整落盘后再停止");
                    PushEventSafe(VisualFlashCompletion.Channel, VisualFlashCompletion.Cancelled(operationId, VisualFlashCompletion.OperationWrite));
                }
                catch (Exception ex)
                {
                    LogEvent("vf", "error", "写入失败: " + BridgeErrorText.Sanitize(ex.Message));
                    PushEventSafe(VisualFlashCompletion.Channel,
                        VisualFlashCompletion.Failed(operationId, VisualFlashCompletion.OperationWrite, BridgeErrorText.Sanitize(ex.Message)));
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    _vfCts.Clear(cts);
                }
            }, ct);

            return new { ok = true, operationId };
        }

        private object VfEraseSelected(JsonElement args)
        {
            var mode = NormalizeVfMode(Str(args, "mode"));
            if (mode is not ("adb" or "fastboot"))
                throw new InvalidOperationException("请指定擦除模式 adb 或 fastboot");
            RequireConfirm(args, "ERASE");
            var expectedSerial = ParseExpectedVisualSerial(args);
            var requests = ParseVisualRequests(args, requireFile: false);
            if (requests.Count == 0) throw new InvalidOperationException("请先选择要擦除的分区");
            EnsureUniqueVisualRequests(requests);
            foreach (var request in requests)
            {
                ValidateVisualPartitionName(request.Name);
                GuardPartitionErase(request.Name);
            }

            var operationId = NextLongOperationId();
            var cts = new CancellationTokenSource();
            _vfCts.Replace(cts);
            if (!_vfCts.TryGetToken(out var ct))
                throw new InvalidOperationException("任务槽已关闭，请重试");

            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async token =>
            {
                var gateAcquired = false;
                try
                {
                    await DeviceOperationGate.WaitAsync(token);
                    gateAcquired = true;
                    if (mode == "adb")
                    {
                        var serial = ValidateAdbSerial(await RequireSingleAdbSerialAsync());
                        EnsureVisualSerial(serial, expectedSerial);
                        var prefix = await AdbRootPrefixAsync(serial);
                        var disks = await VfReadDeviceGptDisksAsync(serial, prefix, token);
                        ValidateRequestsAgainstGpt(requests, disks);
                        await VfEraseAdbAsync(serial, prefix, requests, operationId, token);
                    }
                    else
                    {
                        var serial = ValidateAdbSerial(await RequireSingleFastbootSerialAsync());
                        EnsureVisualSerial(serial, expectedSerial);
                        await VfEraseFastbootAsync(serial, requests, operationId, token);
                    }

                    LogEvent("vf", "success", $"选定分区擦除完成（{requests.Count} 个）");
                    PushEventSafe(VisualFlashCompletion.Channel,
                        VisualFlashCompletion.Succeeded(operationId, VisualFlashCompletion.OperationErase));
                }
                catch (OperationCanceledException)
                {
                    LogEvent("vf", "warn", "擦除已取消；已开始的设备擦除会完整落盘后再停止");
                    PushEventSafe(VisualFlashCompletion.Channel, VisualFlashCompletion.Cancelled(operationId, VisualFlashCompletion.OperationErase));
                }
                catch (Exception ex)
                {
                    LogEvent("vf", "error", "擦除失败: " + BridgeErrorText.Sanitize(ex.Message));
                    PushEventSafe(VisualFlashCompletion.Channel,
                        VisualFlashCompletion.Failed(operationId, VisualFlashCompletion.OperationErase, BridgeErrorText.Sanitize(ex.Message)));
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    _vfCts.Clear(cts);
                }
            }, ct);

            return new { ok = true, operationId };
        }

        private object VfStop()
        {
            var outcome = LongTaskCancelHelper.Cancel(_vfCts.Current);
            return new { ok = outcome.Ok, cancelled = outcome.Cancelled };
        }

        // ════════════════════════ device execution ════════════════════════

        private async Task VfWriteAdbAsync(string serial, string prefix, IReadOnlyList<VisualPartitionRequest> requests, long operationId, CancellationToken token)
        {
            for (var index = 0; index < requests.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var request = requests[index];
                var safeName = SafePartitionFileToken(request.Name);
                var remote = $"/sdcard/violet_vf_{safeName}_{Guid.NewGuid():N}.img";
                var dev = await ResolveVfBlockDeviceAsync(serial, prefix, request.Name, token);
                try
                {
                    var localSize = (ulong)new FileInfo(request.File).Length;
                    if (localSize == 0) throw new InvalidOperationException($"{request.Name} 的镜像为空");
                    if (localSize > request.SizeBytes)
                        throw new InvalidOperationException(
                            $"镜像大小 {FormatBytes(localSize)} 超过分区 {request.Name} 容量 {FormatBytes(request.SizeBytes)}");
                    var deviceSize = await VfBlockDeviceSizeAsync(serial, prefix, dev, token);
                    if (deviceSize != request.SizeBytes)
                        throw new InvalidOperationException($"分区 {request.Name} 的块设备容量与 GPT 不一致");

                    LogEvent("vf", "info", $"推送 {request.Name}：{FormatBytes(localSize)} -> {dev}");
                    var (pc, pout, pe) = await RunProcessWithArgsAsync(
                        _adbExe, new[] { "-s", serial, "push", request.File, remote },
                        cancellationToken: token, timeoutSeconds: 0);
                    if (pc != 0) throw new InvalidOperationException("push 失败: " + (pout + pe).Trim());
                    var remoteSize = await VfRemoteFileSizeAsync(serial, prefix, remote, token);
                    if (remoteSize != localSize)
                        throw new InvalidOperationException("推送后文件大小不一致，已拒绝写入");

                    LogEvent("vf", "warn", $"写入 {request.Name}（{dev}）；写入开始后取消会被延后");
                    var (dc, dout, de) = await RunProcessAsync(
                        _adbExe, $"-s {serial} {prefix} \"dd if={remote} of={dev} bs=4M\"",
                        cancellationToken: CancellationToken.None, timeoutSeconds: 0);
                    if (dc != 0) throw new InvalidOperationException("dd 写入失败: " + (dout + de).Trim());
                    var (fc, fout, ferr) = await RunProcessAsync(
                        _adbExe, $"-s {serial} {prefix} \"sync\"",
                        cancellationToken: CancellationToken.None, timeoutSeconds: 30);
                    if (fc != 0) throw new InvalidOperationException("sync 落盘失败: " + (fout + ferr).Trim());
                }
                finally
                {
                    await VfRemoveRemoteAsync(serial, prefix, remote);
                }

                token.ThrowIfCancellationRequested();
                PushEventSafe("progress", new { percent = Math.Clamp((index + 1) * 100d / requests.Count, 0, 100), operationId });
            }
        }

        private async Task VfWriteFastbootAsync(string serial, IReadOnlyList<VisualPartitionRequest> requests, long operationId, CancellationToken token)
        {
            for (var index = 0; index < requests.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var request = requests[index];
                var localSize = (ulong)new FileInfo(request.File).Length;
                var partitionSizeText = await VfFastbootGetvarAsync(serial, $"partition-size:{request.Name}");
                if (!TryParseFastbootSize(partitionSizeText, out var partitionSize) || partitionSize == 0)
                    throw new InvalidOperationException($"无法读取分区 {request.Name} 的容量，已拒绝写入");
                if (request.SizeBytes != 0 && partitionSize != request.SizeBytes)
                    throw new InvalidOperationException(
                        $"分区 {request.Name} 的容量与读取的分区表不一致（表 {FormatBytes(request.SizeBytes)}，设备 {FormatBytes(partitionSize)}）");
                if (localSize > partitionSize)
                {
                    throw new InvalidOperationException(
                        $"镜像大小 {FormatBytes(localSize)} 超过分区 {request.Name} 容量 {FormatBytes(partitionSize)}");
                }

                LogEvent("vf", "info", $"fastboot flash {request.Name} <- {Path.GetFileName(request.File)}");
                var (code, output, error) = await RunProcessWithArgsAsync(
                    FastbootExe, new[] { "-s", serial, "flash", request.Name, request.File },
                    cancellationToken: CancellationToken.None, timeoutSeconds: 0);
                var combined = (output + "\n" + error).Trim();
                if (code != 0 || Regex.IsMatch(combined, @"(?i)\b(failed|failure|error|unknown partition|cannot)\b"))
                    throw new InvalidOperationException($"fastboot flash 失败: {combined}");
                token.ThrowIfCancellationRequested();
                PushEventSafe("progress", new { percent = Math.Clamp((index + 1) * 100d / requests.Count, 0, 100), operationId });
            }
        }

        private async Task VfEraseAdbAsync(string serial, string prefix, IReadOnlyList<VisualPartitionRequest> requests, long operationId, CancellationToken token)
        {
            for (var index = 0; index < requests.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var request = requests[index];
                var dev = await ResolveVfBlockDeviceAsync(serial, prefix, request.Name, token);
                var deviceSize = await VfBlockDeviceSizeAsync(serial, prefix, dev, token);
                if (deviceSize != request.SizeBytes)
                    throw new InvalidOperationException($"分区 {request.Name} 的块设备容量与 GPT 不一致");
                if (deviceSize % 4096 != 0)
                    throw new InvalidOperationException($"分区 {request.Name} 容量不是 4096 字节对齐，拒绝擦除");
                var blocks = deviceSize / 4096;
                LogEvent("vf", "warn", $"擦除 {request.Name}（{dev}，{FormatBytes(deviceSize)}，不可恢复）");
                var (dc, dout, de) = await RunProcessAsync(
                    _adbExe, $"-s {serial} {prefix} \"dd if=/dev/zero of={dev} bs=4096 count={blocks}\"",
                    cancellationToken: CancellationToken.None, timeoutSeconds: 0);
                if (dc != 0 || Regex.IsMatch(dout + de, @"(?i)\b(error|failed|no space)\b"))
                    throw new InvalidOperationException("擦除失败: " + (dout + de).Trim());
                var (fc, fout, ferr) = await RunProcessAsync(
                    _adbExe, $"-s {serial} {prefix} \"sync\"",
                    cancellationToken: CancellationToken.None, timeoutSeconds: 30);
                if (fc != 0) throw new InvalidOperationException("sync 落盘失败: " + (fout + ferr).Trim());
                token.ThrowIfCancellationRequested();
                PushEventSafe("progress", new { percent = Math.Clamp((index + 1) * 100d / requests.Count, 0, 100), operationId });
            }
        }

        private async Task VfEraseFastbootAsync(string serial, IReadOnlyList<VisualPartitionRequest> requests, long operationId, CancellationToken token)
        {
            for (var index = 0; index < requests.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var request = requests[index];
                LogEvent("vf", "warn", $"fastboot erase {request.Name}");
                var (code, output, error) = await RunProcessWithArgsAsync(
                    FastbootExe, new[] { "-s", serial, "erase", request.Name },
                    cancellationToken: CancellationToken.None, timeoutSeconds: 0);
                var combined = (output + "\n" + error).Trim();
                if (code != 0 || Regex.IsMatch(combined, @"(?i)\b(failed|failure|error|unknown partition|cannot)\b"))
                    throw new InvalidOperationException($"fastboot erase 失败: {combined}");
                token.ThrowIfCancellationRequested();
                PushEventSafe("progress", new { percent = Math.Clamp((index + 1) * 100d / requests.Count, 0, 100), operationId });
            }
        }

        // ════════════════════════ live GPT read ════════════════════════

        private async Task<List<VisualGptDisk>> VfReadDeviceGptDisksAsync(string serial, string prefix, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var (_, available, _) = await RunProcessAsync(
                _adbExe, $"-s {serial} {prefix} \"ls -1 /sys/class/block\"",
                cancellationToken: token, timeoutSeconds: 20);
            var candidates = available
                .Split(VfLineSeparators, StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .Where(name => Regex.IsMatch(name, @"^sd[a-z]$", RegexOptions.IgnoreCase) ||
                               name.Equals("mmcblk0", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var disks = new List<VisualGptDisk>();
            foreach (var blockName in candidates)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var (_, probe, _) = await RunProcessAsync(
                        _adbExe,
                        $"-s {serial} {prefix} \"test -b /dev/block/{blockName} && cat /sys/class/block/{blockName}/queue/logical_block_size && cat /sys/class/block/{blockName}/size && readlink -f /sys/class/block/{blockName}/device\"",
                        cancellationToken: token, timeoutSeconds: 20);
                    var lines = probe
                        .Split(VfLineSeparators, StringSplitOptions.RemoveEmptyEntries)
                        .Select(line => line.Trim())
                        .ToArray();
                    if (lines.Length < 2 ||
                        !int.TryParse(lines[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sectorSize) ||
                        !ulong.TryParse(lines[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var linuxSectors) ||
                        sectorSize < 512 || sectorSize > 65536 || (sectorSize & (sectorSize - 1)) != 0)
                    {
                        continue;
                    }

                    var totalBytes = checked(linuxSectors * 512UL);
                    var totalLogicalSectors = totalBytes / (ulong)sectorSize;
                    if (totalLogicalSectors < 6) continue;
                    var lun = ResolveVfLun(blockName, lines.Skip(2).FirstOrDefault() ?? "");
                    var disk = await VfReadAndValidateGptDiskAsync(serial, prefix, blockName, lun, sectorSize, totalLogicalSectors, token);
                    if (disk != null && disks.All(item => item.Lun != disk.Lun))
                        disks.Add(disk);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    LogEvent("vf", "warn", $"跳过 {blockName} 的 GPT 探测：{BridgeErrorText.Sanitize(ex.Message)}");
                }
            }

            if (disks.Count == 0)
                throw new InvalidOperationException("未读取到有效的物理 GPT；请确认设备已 root 且分区表可访问");
            return disks
                .GroupBy(disk => disk.Lun)
                .Select(group => group.First())
                .OrderBy(disk => disk.Lun)
                .ToList();
        }

        private async Task<VisualGptDisk?> VfReadAndValidateGptDiskAsync(
            string serial, string prefix, string blockName, int lun, int sectorSize, ulong totalLogicalSectors, CancellationToken token)
        {
            var initial = await VfReadAdbBlockRangeAsync(serial, prefix, blockName, sectorSize, 0, 2, token);
            if (initial.Length < sectorSize * 2 ||
                Encoding.ASCII.GetString(initial, sectorSize, 8) != "EFI PART")
                return null;

            var primaryHeader = initial.Skip(sectorSize).Take(sectorSize).ToArray();
            var backupHeaderLba = BinaryPrimitives.ReadUInt64LittleEndian(primaryHeader.AsSpan(32, 8));
            var entryLba = BinaryPrimitives.ReadUInt64LittleEndian(primaryHeader.AsSpan(72, 8));
            var entryCount = BinaryPrimitives.ReadUInt32LittleEndian(primaryHeader.AsSpan(80, 4));
            var entrySize = BinaryPrimitives.ReadUInt32LittleEndian(primaryHeader.AsSpan(84, 4));
            VfValidateGptGeometry(entryLba, entryCount, entrySize, backupHeaderLba, totalLogicalSectors, sectorSize);

            var entryBytes = checked((ulong)entryCount * entrySize);
            var mainSectorCount = VfDivideRoundUp(checked(entryLba * (ulong)sectorSize + entryBytes), (ulong)sectorSize);
            var mainBytes = await VfReadAdbBlockRangeAsync(serial, prefix, blockName, sectorSize, 0, mainSectorCount, token);
            VfValidateGptHeaderAndEntries(mainBytes, checked((int)(entryLba * (ulong)sectorSize)), sectorSize, entryCount, entrySize);

            var backupHeaderBytes = await VfReadAdbBlockRangeAsync(serial, prefix, blockName, sectorSize, backupHeaderLba, 1, token);
            if (backupHeaderBytes.Length < sectorSize || Encoding.ASCII.GetString(backupHeaderBytes, 0, 8) != "EFI PART")
                throw new InvalidDataException("备份 GPT Header 签名无效");
            var backupEntryLba = BinaryPrimitives.ReadUInt64LittleEndian(backupHeaderBytes.AsSpan(72, 8));
            if (backupEntryLba >= backupHeaderLba)
                throw new InvalidDataException("备份 GPT 条目位置无效");
            var backupSectorCount = backupHeaderLba - backupEntryLba + 1;
            var backupBytes = await VfReadAdbBlockRangeAsync(serial, prefix, blockName, sectorSize, backupEntryLba, backupSectorCount, token);
            var backupHeaderOffset = checked((int)((backupHeaderLba - backupEntryLba) * (ulong)sectorSize));
            VfValidateGptHeaderAndEntries(backupBytes, 0, sectorSize, entryCount, entrySize, backupHeaderOffset);

            var primaryEntries = mainBytes
                .Skip(checked((int)(entryLba * (ulong)sectorSize)))
                .Take(checked((int)entryBytes))
                .ToArray();
            var backupEntries = backupBytes.Take(checked((int)entryBytes)).ToArray();
            if (!primaryEntries.SequenceEqual(backupEntries))
                throw new InvalidDataException("主、备 GPT 分区条目不一致");

            var partitions = VfParseGptPartitions(primaryEntries, entryCount, entrySize, lun, sectorSize, backupEntryLba);
            return new VisualGptDisk
            {
                BlockName = blockName,
                Lun = lun,
                SectorSize = sectorSize,
                MainSectorCount = mainSectorCount,
                BackupStartLba = backupEntryLba,
                BackupSectorCount = backupSectorCount,
                MainBytes = mainBytes,
                BackupBytes = backupBytes,
                Partitions = partitions,
            };
        }

        private static void VfValidateGptGeometry(
            ulong entryLba, uint entryCount, uint entrySize, ulong backupHeaderLba, ulong totalLogicalSectors, int sectorSize)
        {
            if (entryLba < 2 || entryCount == 0 || entryCount > 16384 ||
                entrySize < 128 || entrySize > 4096 || entrySize % 8 != 0 ||
                backupHeaderLba <= entryLba || backupHeaderLba >= totalLogicalSectors)
            {
                throw new InvalidDataException("GPT 几何信息无效");
            }

            var bytes = checked((ulong)entryCount * entrySize);
            if (bytes > 64UL * 1024 * 1024 || entryLba + VfDivideRoundUp(bytes, (ulong)sectorSize) >= backupHeaderLba)
                throw new InvalidDataException("GPT 条目区域超出安全范围");
        }

        private static void VfValidateGptHeaderAndEntries(
            byte[] region, int entriesOffset, int sectorSize, uint expectedEntryCount, uint expectedEntrySize, int? headerOffsetOverride = null)
        {
            var headerOffset = headerOffsetOverride ?? sectorSize;
            if (headerOffset < 0 || headerOffset + sectorSize > region.Length ||
                Encoding.ASCII.GetString(region, headerOffset, 8) != "EFI PART")
                throw new InvalidDataException("GPT Header 签名无效");

            ReadOnlySpan<byte> header = region.AsSpan(headerOffset, sectorSize);
            var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(12, 4));
            var storedHeaderCrc = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(16, 4));
            var entryCount = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(80, 4));
            var entrySize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(84, 4));
            var storedEntriesCrc = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(88, 4));
            if (headerSize < 92 || headerSize > sectorSize || entryCount != expectedEntryCount || entrySize != expectedEntrySize)
                throw new InvalidDataException("GPT Header 字段无效");

            var headerForCrc = header.Slice(0, checked((int)headerSize)).ToArray();
            Array.Clear(headerForCrc, 16, 4);
            if (VfComputeCrc32(headerForCrc) != storedHeaderCrc)
                throw new InvalidDataException("GPT Header CRC 校验失败");

            var entryBytes = checked((int)((ulong)entryCount * entrySize));
            if (entriesOffset < 0 || entriesOffset + entryBytes > region.Length ||
                VfComputeCrc32(region.AsSpan(entriesOffset, entryBytes)) != storedEntriesCrc)
                throw new InvalidDataException("GPT 分区条目 CRC 校验失败");
        }

        private static List<VisualGptPartition> VfParseGptPartitions(
            ReadOnlySpan<byte> entries, uint entryCount, uint entrySize, int lun, int sectorSize, ulong backupEntryLba)
        {
            var result = new List<VisualGptPartition>();
            for (var index = 0; index < entryCount; index++)
            {
                var entry = entries.Slice(checked(index * (int)entrySize), checked((int)entrySize));
                var emptyTypeGuid = true;
                for (var i = 0; i < 16; i++)
                {
                    if (entry[i] != 0)
                    {
                        emptyTypeGuid = false;
                        break;
                    }
                }
                if (emptyTypeGuid) continue;

                var firstLba = BinaryPrimitives.ReadUInt64LittleEndian(entry.Slice(32, 8));
                var lastLba = BinaryPrimitives.ReadUInt64LittleEndian(entry.Slice(40, 8));
                var nameLength = Math.Min(72, entry.Length - 56);
                var name = Encoding.Unicode.GetString(entry.Slice(56, nameLength)).TrimEnd('\0').Trim();
                if (string.IsNullOrWhiteSpace(name) || lastLba < firstLba || firstLba < 2 || lastLba >= backupEntryLba)
                    continue;

                result.Add(new VisualGptPartition
                {
                    Name = name,
                    Lun = lun,
                    SectorSize = sectorSize,
                    FirstLba = firstLba,
                    LastLba = lastLba,
                });
            }
            return result;
        }

        private async Task<byte[]> VfReadAdbBlockRangeAsync(
            string serial, string prefix, string blockName, int sectorSize, ulong startSector, ulong sectorCount, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (sectorCount == 0 || sectorCount > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(sectorCount));
            if (!Regex.IsMatch(blockName, @"^(sd[a-z]|mmcblk0)$", RegexOptions.IgnoreCase))
                throw new InvalidOperationException("块设备名称非法");

            var temporary = Path.Combine(Path.GetTempPath(), $"violet_vf_gpt_{Guid.NewGuid():N}.bin");
            try
            {
                var args = new List<string> { "-s", serial, "exec-out" };
                if (prefix.Equals("shell su -c", StringComparison.OrdinalIgnoreCase))
                {
                    args.Add("su");
                    args.Add("-c");
                }
                else
                {
                    args.Add("sh");
                    args.Add("-c");
                }
                args.Add($"dd if=/dev/block/{blockName} bs={sectorSize} skip={startSector} count={sectorCount} 2>/dev/null");

                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = _adbExe,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                foreach (var arg in args) psi.ArgumentList.Add(arg);

                using var process = System.Diagnostics.Process.Start(psi)
                    ?? throw new InvalidOperationException("无法启动 ADB 进程");
                try
                {
                    var errorTask = process.StandardError.ReadToEndAsync(token);
                    await using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, true))
                    {
                        await process.StandardOutput.BaseStream.CopyToAsync(output, token);
                    }
                    await process.WaitForExitAsync(token);
                    var error = await errorTask;
                    if (process.ExitCode != 0)
                        throw new IOException(string.IsNullOrWhiteSpace(error) ? "ADB 读取块设备失败" : error.Trim());

                    var bytes = await File.ReadAllBytesAsync(temporary, token);
                    var expected = checked((ulong)sectorSize * sectorCount);
                    if ((ulong)bytes.LongLength != expected)
                        throw new EndOfStreamException($"块设备读取长度异常：期望 {expected}，实际 {bytes.LongLength}");
                    return bytes;
                }
                catch (OperationCanceledException)
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                    throw;
                }
            }
            finally
            {
                try { File.Delete(temporary); } catch { }
            }
        }

        // ════════════════════════ fastboot table ════════════════════════

        private async Task<VisualPartitionRow[]> VfReadFastbootPartitionsAsync(string serial)
        {
            var (_, output, error) = await RunProcessAsync(FastbootExe, $"-s {serial} getvar all", timeoutSeconds: 30);
            var values = ParseFastbootGetvarOutput(output + "\n" + error);
            var rows = new List<VisualPartitionRow>();
            foreach (var item in values
                         .Where(pair => pair.Key.StartsWith("partition-size:", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                var name = item.Key["partition-size:".Length..].Trim();
                if (!VisualPartitionNamePattern.IsMatch(name)) continue;
                if (!TryParseFastbootSize(item.Value, out var sizeBytes)) continue;
                rows.Add(new VisualPartitionRow
                {
                    Name = name,
                    Lun = -1,
                    FirstLba = 0,
                    LastLba = 0,
                    SizeBytes = sizeBytes,
                    SectorSize = 0,
                    Size = FormatBytes(sizeBytes),
                    Start = "-",
                    End = "-",
                    Writable = !IsVfWriteBlocked(name),
                    Erasable = !IsVfEraseBlocked(name),
                    BlockName = "",
                    File = "",
                });
            }
            return rows.ToArray();
        }

        // ════════════════════════ GPT / XML backup ════════════════════════

        private sealed record VisualSelection(VisualGptPartition Partition, VisualGptDisk Disk);

        private static void EnsureUniqueVisualRequests(IReadOnlyList<VisualPartitionRequest> requests)
        {
            var duplicate = requests
                .GroupBy(request => request.Name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicate != null)
                throw new InvalidOperationException($"分区列表中包含重复项: {duplicate.Key}");
        }

        private static List<VisualSelection> ValidateRequestsAgainstGpt(
            IReadOnlyList<VisualPartitionRequest> requests, IReadOnlyList<VisualGptDisk> disks)
        {
            EnsureUniqueVisualRequests(requests);
            var result = new List<VisualSelection>();
            foreach (var request in requests)
            {
                var matches = disks
                    .SelectMany(disk => disk.Partitions.Select(part => new VisualSelection(part, disk)))
                    .Where(item => item.Partition.Name.Equals(request.Name, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (matches.Count == 0)
                    throw new InvalidOperationException($"分区 {request.Name} 不存在于设备 GPT");
                if (matches.Count > 1)
                    throw new InvalidOperationException($"分区 {request.Name} 在设备 GPT 中匹配到多个条目");
                var match = matches[0];
                if (match.Partition.Lun != request.Lun ||
                    match.Partition.FirstLba != request.FirstLba ||
                    match.Partition.LastLba != request.LastLba ||
                    match.Partition.SizeBytes != request.SizeBytes ||
                    match.Partition.SectorSize != request.SectorSize)
                {
                    throw new InvalidOperationException($"分区 {request.Name} 的 LUN/LBA/容量与设备 GPT 不一致，已拒绝操作");
                }
                result.Add(match);
            }
            return result;
        }

        private async Task<List<string>> VfWriteGptBinsAndXmlAsync(
            string destDir,
            IReadOnlyList<VisualGptDisk> disks,
            IReadOnlyList<VisualSelection> selections,
            CancellationToken token,
            bool writeGptBins = true,
            IReadOnlyCollection<string>? generatedImages = null)
        {
            var generatedImagePaths = generatedImages?
                .Select(Path.GetFullPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (writeGptBins)
            {
                foreach (var disk in disks)
                {
                    token.ThrowIfCancellationRequested();
                    var main = SafePath.ValidateNewOutputFile(Path.Combine(destDir, $"gpt_main{disk.Lun}.bin"), "gpt_main");
                    var backup = SafePath.ValidateNewOutputFile(Path.Combine(destDir, $"gpt_backup{disk.Lun}.bin"), "gpt_backup");
                    await File.WriteAllBytesAsync(main, disk.MainBytes, token);
                    await File.WriteAllBytesAsync(backup, disk.BackupBytes, token);
                }
            }

            var imagesByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var selection in selections)
            {
                token.ThrowIfCancellationRequested();
                var safeName = SafePartitionFileToken(selection.Partition.Name);
                foreach (var extension in new[] { "img", "bin" })
                {
                    var path = Path.Combine(destDir, $"LUN{selection.Partition.Lun}_{safeName}.{extension}");
                    if (generatedImagePaths != null && !generatedImagePaths.Contains(Path.GetFullPath(path)))
                        continue;
                    if (File.Exists(path))
                    {
                        imagesByName[selection.Partition.Name] = path;
                        break;
                    }
                }
            }

            var generated = new List<string>();
            foreach (var disk in disks.OrderBy(item => item.Lun))
            {
                var entries = new List<VisualRawProgramEntry>();
                foreach (var selection in selections.Where(item => item.Disk.Lun == disk.Lun))
                {
                    if (!imagesByName.TryGetValue(selection.Partition.Name, out var imagePath))
                    {
                        LogEvent("vf", "warn", $"生成 XML 时跳过 {selection.Partition.Name}：未找到回读文件");
                        continue;
                    }
                    var expected = selection.Partition.SizeBytes;
                    var actual = (ulong)new FileInfo(imagePath).Length;
                    if (actual != expected)
                    {
                        LogEvent("vf", "warn", $"生成 XML 时跳过 {selection.Partition.Name}：镜像大小与 GPT 不一致");
                        continue;
                    }
                    entries.Add(new VisualRawProgramEntry(
                        Path.GetFileName(imagePath), selection.Partition.Name, disk.Lun, disk.SectorSize,
                        selection.Partition.FirstLba, selection.Partition.SectorCount));
                }

                entries.Add(new VisualRawProgramEntry(
                    $"gpt_main{disk.Lun}.bin", "PrimaryGPT", disk.Lun, disk.SectorSize, 0, disk.MainSectorCount));
                entries.Add(new VisualRawProgramEntry(
                    $"gpt_backup{disk.Lun}.bin", "BackupGPT", disk.Lun, disk.SectorSize, disk.BackupStartLba, disk.BackupSectorCount));

                var xmlPath = SafePath.ValidateNewOutputFile(Path.Combine(destDir, VisualFlashXml.FileNameForLun(disk.Lun)), "xml");
                await File.WriteAllTextAsync(xmlPath, VisualFlashXml.Build(disk.Lun, entries), new UTF8Encoding(false), token);
                generated.Add(xmlPath);
            }
            return generated;
        }

        // ════════════════════════ helpers ════════════════════════

        private static List<VisualPartitionRequest> ParseVisualRequests(JsonElement args, bool requireFile)
        {
            if (!args.TryGetProperty("partitions", out var parts) || parts.ValueKind != JsonValueKind.Array)
                return new List<VisualPartitionRequest>();

            var result = new List<VisualPartitionRequest>();
            foreach (var item in parts.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var name = item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()?.Trim() ?? "" : "";
                var file = item.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString()?.Trim() ?? "" : "";
                if (string.IsNullOrWhiteSpace(name) || (requireFile && string.IsNullOrWhiteSpace(file))) continue;
                var request = new VisualPartitionRequest
                {
                    Name = name,
                    Lun = item.TryGetProperty("lun", out var lun) && lun.ValueKind == JsonValueKind.Number ? lun.GetInt32() : -1,
                    FirstLba = ReadUInt64(item, "firstLba"),
                    LastLba = ReadUInt64(item, "lastLba"),
                    SizeBytes = ReadUInt64(item, "sizeBytes"),
                    SectorSize = item.TryGetProperty("sectorSize", out var ss) && ss.ValueKind == JsonValueKind.Number ? ss.GetInt32() : 0,
                    File = file,
                };
                result.Add(request);
            }
            return result;
        }

        private static ulong ReadUInt64(JsonElement item, string property)
        {
            if (!item.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Number) return 0;
            if (value.TryGetInt64(out var signed))
                return signed >= 0 ? (ulong)signed : 0;
            try
            {
                return value.GetUInt64();
            }
            catch (FormatException)
            {
                return 0;
            }
        }

        private static void ValidateVisualPartitionName(string name)
        {
            if (!VisualPartitionNamePattern.IsMatch(name))
                throw new InvalidOperationException($"分区名非法，已拒绝: {name}");
        }

        private static string SafePartitionFileToken(string name)
        {
            var safe = Regex.Replace(name, @"[^A-Za-z0-9_.-]", "_").Trim('.', ' ');
            if (string.IsNullOrWhiteSpace(safe)) safe = "partition";
            return safe.Length > 80 ? safe[..80] : safe;
        }

        private static bool IsVfWriteBlocked(string name)
        {
            var basename = PartitionBaseName(name);
            if (CriticalPartitionsBlock.Contains(basename)) return true;
            if (ConfirmRequiredPartitions.Contains(basename)) return true;
            return !EraseBlockWriteConfirmPartitions.Contains(basename);
        }

        private static bool IsVfEraseBlocked(string name) =>
            !ConfirmRequiredPartitions.Contains(PartitionBaseName(name));

        private static string NormalizeVfMode(string? mode)
        {
            var value = (mode ?? "").Trim().ToLowerInvariant();
            return value switch
            {
                "" or "auto" => "auto",
                "adb" => "adb",
                "fastboot" or "fb" => "fastboot",
                _ => throw new InvalidOperationException($"不支持的模式: {mode}"),
            };
        }

        private static string ParseExpectedVisualSerial(JsonElement args)
        {
            var value = Str(args, "serial", "").Trim();
            return value.Length == 0 ? "" : ValidateAdbSerial(value);
        }

        private static void EnsureVisualSerial(string current, string expected)
        {
            if (expected.Length > 0 && !string.Equals(current, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"当前设备序列号 {current} 与分区表所属设备 {expected} 不一致，已拒绝操作");
        }

        private static string ValidateAdbSerial(string? serial)
        {
            var value = (serial ?? "").Trim();
            if (!Regex.IsMatch(value, @"\A[A-Za-z0-9][A-Za-z0-9._:-]{0,127}\z", RegexOptions.CultureInvariant))
                throw new InvalidOperationException("设备序列号格式非法");
            return value;
        }

        private static List<string> ParseFastbootSerials(string output)
        {
            var result = new List<string>();
            foreach (var line in output.Split(VfLineSeparators, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Trim().Split(VfTokenSeparators, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[1].Equals("fastboot", StringComparison.OrdinalIgnoreCase))
                    result.Add(parts[0]);
            }
            return result;
        }

        private static Dictionary<string, string> ParseGetPropOutput(string output)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in output.Split('\n'))
            {
                var match = Regex.Match(line, @"\[(?<key>[^\]]+)\]:\s*\[(?<value>.*)\]");
                if (match.Success) result[match.Groups["key"].Value] = match.Groups["value"].Value.Trim();
            }
            return result;
        }

        private async Task<string> VfAdbGetPropAsync(string serial, string key)
        {
            var (_, output, _) = await RunProcessAsync(_adbExe, $"-s {serial} shell getprop {key}", timeoutSeconds: 15);
            return output.Trim();
        }

        private async Task<string> VfFastbootGetvarAsync(string serial, string key)
        {
            var (_, output, error) = await RunProcessAsync(FastbootExe, $"-s {serial} getvar {key}", timeoutSeconds: 20);
            var combined = output + "\n" + error;
            var match = Regex.Match(combined, $@"(?im)^\s*(?:\(bootloader\)\s*)?{Regex.Escape(key)}:\s*(?<value>.+?)\s*$");
            return match.Success ? match.Groups["value"].Value.Trim() : "";
        }

        private static Dictionary<string, string> ParseFastbootGetvarOutput(string output)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in output.Split('\n'))
            {
                // fastboot prints partition sizes as
                //   (bootloader) partition-size:boot: 0x0000000001000000
                // The key itself contains a colon, so it needs a dedicated parse.
                var sizeMatch = Regex.Match(line, @"^\s*(?:\(bootloader\)\s*)?partition-size:(?<name>[^:]+):\s*(?<value>.+?)\s*$");
                if (sizeMatch.Success)
                {
                    result["partition-size:" + sizeMatch.Groups["name"].Value.Trim()] = sizeMatch.Groups["value"].Value.Trim();
                    continue;
                }

                var match = Regex.Match(line, @"^\s*(?:\(bootloader\)\s*)?(?<key>[^:]+):\s*(?<value>.+?)\s*$");
                if (match.Success) result[match.Groups["key"].Value.Trim()] = match.Groups["value"].Value.Trim();
            }
            return result;
        }

        private static bool TryParseFastbootSize(string text, out ulong size)
        {
            size = 0;
            var value = text.Trim();
            if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return ulong.TryParse(value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out size);
            return ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out size);
        }

        private async Task<string> ResolveVfBlockDeviceAsync(string serial, string prefix, string partition, CancellationToken token)
        {
            ValidateVisualPartitionName(partition);
            var (code, output, error) = await RunProcessAsync(
                _adbExe, $"-s {serial} {prefix} \"readlink -f /dev/block/by-name/{partition}\"",
                cancellationToken: token, timeoutSeconds: 15);
            var path = output.Trim();
            if (code != 0 || !Regex.IsMatch(path, @"^/dev/block/(sd[a-z]\d+|mmcblk\d+p\d+|mmcblk\d+)$", RegexOptions.IgnoreCase))
                throw new InvalidOperationException($"无法解析分区 {partition} 的块设备: {(output + error).Trim()}");
            return path;
        }

        private async Task<ulong> VfBlockDeviceSizeAsync(string serial, string prefix, string device, CancellationToken token)
        {
            var (code, output, error) = await RunProcessAsync(
                _adbExe, $"-s {serial} {prefix} \"blockdev --getsize64 {device} 2>/dev/null || stat -c %s {device} 2>/dev/null\"",
                cancellationToken: token, timeoutSeconds: 15);
            if (code != 0 || !ulong.TryParse(output.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) || size == 0)
                throw new InvalidOperationException($"无法读取块设备容量: {(output + error).Trim()}");
            return size;
        }

        private async Task<ulong> VfRemoteFileSizeAsync(string serial, string prefix, string remote, CancellationToken token)
        {
            var (code, output, error) = await RunProcessAsync(
                _adbExe, $"-s {serial} {prefix} \"stat -c %s {remote}\"",
                cancellationToken: token, timeoutSeconds: 15);
            if (code != 0 || !ulong.TryParse(output.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size))
                throw new InvalidOperationException($"无法读取设备临时文件大小: {(output + error).Trim()}");
            return size;
        }

        private async Task VfRemoveRemoteAsync(string serial, string prefix, string remote)
        {
            if (string.IsNullOrWhiteSpace(serial) || string.IsNullOrWhiteSpace(prefix)) return;
            try
            {
                await RunProcessAsync(_adbExe, $"-s {serial} {prefix} \"rm -f {remote}\"",
                    cancellationToken: CancellationToken.None, timeoutSeconds: 15);
            }
            catch (Exception ex)
            {
                LogEvent("vf", "warn", $"设备临时文件清理失败: {BridgeErrorText.Sanitize(ex.Message)}");
            }
        }

        private static int ResolveVfLun(string blockName, string devicePath)
        {
            var match = Regex.Matches(devicePath ?? "", @":(\d+)(?:/|$)");
            if (match.Count > 0 && int.TryParse(match[^1].Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lun))
                return lun;
            if (Regex.IsMatch(blockName, @"^sd[a-z]$", RegexOptions.IgnoreCase))
                return char.ToLowerInvariant(blockName[2]) - 'a';
            return 0;
        }

        private static ulong VfDivideRoundUp(ulong value, ulong divisor) => (value + divisor - 1) / divisor;

        private static uint VfComputeCrc32(ReadOnlySpan<byte> data)
        {
            uint crc = 0xFFFFFFFFu;
            foreach (var value in data)
            {
                crc ^= value;
                for (var bit = 0; bit < 8; bit++)
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
            return ~crc;
        }

        private static string FormatBytes(ulong bytes)
        {
            if (bytes >= 1024UL * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
            if (bytes >= 1024UL * 1024) return $"{bytes / (1024.0 * 1024):F2} MB";
            if (bytes >= 1024) return $"{bytes / 1024.0:F2} KB";
            return $"{bytes} B";
        }

        // ════════════════════════ Xiaomi flash-all script replay (EDL-52/53/55) ════════════════════════

        /// <summary>
        /// Read-only parse of a Xiaomi flash-all batch script. Every step is classified against
        /// the shared partition gates before the UI offers it for replay; nothing executes here.
        /// </summary>
        private static object VfParseScript(JsonElement args)
        {
            var file = BridgePathPolicy.EnsureRegularFile(Str(args, "file"), "script");
            var ext = Path.GetExtension(file).TrimStart('.').ToLowerInvariant();
            if (ext is not ("bat" or "cmd"))
                throw new InvalidOperationException("脚本只接受 .bat / .cmd 文件");
            var slotA = Bool(args, "slotA");

            var imagesDir = VfResolveScriptImagesDir(file);
            var lines = File.ReadAllLines(file);
            var parsed = XiaomiFlashScriptParser.Parse(lines, slotA,
                rel => BridgePathPolicy.IsRegularFile(VfResolveScriptImagePath(imagesDir, rel)));

            var rows = new List<object>();
            foreach (var step in parsed.Steps)
            {
                var blocked = false;
                var reason = "";
                string? imageAbs = null;
                switch (step.Action)
                {
                    case XiaomiScriptAction.Flash:
                        if (!step.ValidPartitionName)
                        {
                            blocked = true;
                            reason = "分区名非法";
                        }
                        else if (step.ImageRelativePath is null)
                        {
                            blocked = true;
                            reason = "fastboot flash 缺少镜像参数";
                        }
                        else if (step.ImageMissing)
                        {
                            blocked = true;
                            reason = $"镜像缺失: {step.ImageRelativePath}";
                        }
                        else
                        {
                            imageAbs = VfResolveScriptImagePath(imagesDir, step.ImageRelativePath);
                            try { GuardPartitionWrite(step.Partition); }
                            catch (Exception ex) { blocked = true; reason = ex.Message; }
                        }
                        break;
                    case XiaomiScriptAction.Erase:
                        if (!step.ValidPartitionName)
                        {
                            blocked = true;
                            reason = "分区名非法";
                        }
                        else
                        {
                            try { GuardPartitionErase(step.Partition); }
                            catch (Exception ex) { blocked = true; reason = ex.Message; }
                        }
                        break;
                    case XiaomiScriptAction.SetActive:
                        if (step.Partition is not ("a" or "b"))
                        {
                            blocked = true;
                            reason = "set_active 只允许切换到槽位 a 或 b";
                        }
                        break;
                    default:
                        blocked = true;
                        reason = "未登记的 fastboot 命令，受控回放不执行";
                        break;
                }

                rows.Add(new
                {
                    index = step.Index,
                    line = step.LineNumber,
                    action = step.Action.ToString().ToLowerInvariant(),
                    partition = step.Partition,
                    image = imageAbs,
                    imageMissing = step.ImageMissing,
                    validName = step.ValidPartitionName,
                    blocked,
                    reason,
                    crcList = step.IsCrcList,
                    raw = step.RawLine,
                });
            }

            return new
            {
                ok = true,
                steps = rows,
                hasSetActiveA = parsed.HasSetActiveA,
                hasOemLock = parsed.HasOemLock,
                imagesDir,
            };
        }

        /// <summary>
        /// Controlled replay of selected parsed script steps in script order. Every command is
        /// re-checked against <see cref="GuardFastbootArguments"/> and the partition gates both
        /// before launch and again inside the worker; post-flash options follow the upstream
        /// priority (wipe data -&gt; switch slot A -&gt; lock BL -&gt; reboot) and failures are logged
        /// instead of being swallowed.
        /// </summary>
        private object VfReplayScript(JsonElement args)
        {
            var file = BridgePathPolicy.EnsureRegularFile(Str(args, "file"), "script");
            var ext = Path.GetExtension(file).TrimStart('.').ToLowerInvariant();
            if (ext is not ("bat" or "cmd"))
                throw new InvalidOperationException("脚本只接受 .bat / .cmd 文件");
            var slotA = Bool(args, "slotA");
            var expectedSerial = ParseExpectedVisualSerial(args);
            var skipCrc = BoolArgOrOptions(args, "skipCrc");
            var wipeData = BoolArgOrOptions(args, "wipeData");
            var lockBl = BoolArgOrOptions(args, "lockBl");
            var switchSlotA = BoolArgOrOptions(args, "switchSlotA");
            var autoReboot = BoolArgOrOptions(args, "autoReboot");
            var selected = ParseSelectedStepIndexes(args);
            if (selected.Count == 0) throw new InvalidOperationException("请先勾选要回放的脚本步骤");

            var imagesDir = VfResolveScriptImagesDir(file);
            var lines = File.ReadAllLines(file);
            var parsed = XiaomiFlashScriptParser.Parse(lines, slotA,
                rel => BridgePathPolicy.IsRegularFile(VfResolveScriptImagePath(imagesDir, rel)));

            var required = new HashSet<string>(StringComparer.Ordinal);
            var chosen = new List<XiaomiScriptStep>();
            foreach (var idx in selected)
            {
                if (idx < 0 || idx >= parsed.Steps.Count)
                    throw new InvalidOperationException($"步骤 {idx} 不存在于脚本中");
                var step = parsed.Steps[idx];
                if (skipCrc && step.IsCrcList)
                    throw new InvalidOperationException(
                        $"步骤 {step.Index + 1}（第 {step.LineNumber} 行）是 CRC 列表镜像，已开启跳过 CRC，请勿勾选");
                VfValidateScriptStepForReplay(step, imagesDir, required);
                chosen.Add(step);
            }

            if (wipeData) required.Add("WIPE-DATA");
            if (lockBl) required.Add("BL-LOCK");
            if (switchSlotA) required.Add("SWITCH-SLOT");
            VfConfirmGrammar.ValidateReplay(Str(args, "confirm"), required);

            var operationId = NextLongOperationId();
            var cts = new CancellationTokenSource();
            _vfCts.Replace(cts);
            if (!_vfCts.TryGetToken(out var ct))
                throw new InvalidOperationException("任务槽已关闭，请重试");

            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async token =>
            {
                var gateAcquired = false;
                var optionalFailures = 0;
                var executed = 0;
                var total = chosen.Count + (wipeData ? 1 : 0) + (switchSlotA ? 1 : 0) + (lockBl ? 1 : 0) + (autoReboot ? 1 : 0);
                try
                {
                    await DeviceOperationGate.WaitAsync(token);
                    gateAcquired = true;
                    var serial = ValidateAdbSerial(await RequireSingleFastbootSerialAsync());
                    EnsureVisualSerial(serial, expectedSerial);

                    foreach (var step in chosen)
                    {
                        token.ThrowIfCancellationRequested();
                        VfValidateScriptStepForReplay(step, imagesDir, required);
                        executed++;
                        switch (step.Action)
                        {
                            case XiaomiScriptAction.Flash:
                            {
                                var image = VfResolveScriptImagePath(imagesDir, step.ImageRelativePath!);
                                LogEvent("vf", "info", $"[{executed}/{chosen.Count}] fastboot flash {step.Partition} <- {Path.GetFileName(image)}");
                                var (fc, fout, ferr) = await RunProcessWithArgsAsync(
                                    FastbootExe, new[] { "-s", serial, "flash", step.Partition, image },
                                    cancellationToken: CancellationToken.None, timeoutSeconds: 0);
                                var text = (fout + "\n" + ferr).Trim();
                                if (fc != 0 || Regex.IsMatch(text, @"(?i)\b(failed|failure|error|unknown partition|cannot)\b"))
                                    throw new InvalidOperationException($"步骤 {step.Index + 1} 刷写 {step.Partition} 失败: {text}");
                                break;
                            }
                            case XiaomiScriptAction.Erase:
                            {
                                LogEvent("vf", "warn", $"[{executed}/{chosen.Count}] fastboot erase {step.Partition}");
                                var (ec, eout, eerr) = await RunProcessWithArgsAsync(
                                    FastbootExe, new[] { "-s", serial, "erase", step.Partition },
                                    cancellationToken: CancellationToken.None, timeoutSeconds: 0);
                                var text = (eout + "\n" + eerr).Trim();
                                if (ec != 0 || Regex.IsMatch(text, @"(?i)\b(failed|failure|error|unknown partition|cannot)\b"))
                                    throw new InvalidOperationException($"步骤 {step.Index + 1} 擦除 {step.Partition} 失败: {text}");
                                break;
                            }
                            case XiaomiScriptAction.SetActive:
                            {
                                LogEvent("vf", "info", $"[{executed}/{chosen.Count}] fastboot set_active {step.Partition}");
                                var (sc, sout, serr) = await RunProcessWithArgsAsync(
                                    FastbootExe, new[] { "-s", serial, "set_active", step.Partition },
                                    cancellationToken: CancellationToken.None, timeoutSeconds: 0);
                                var text = (sout + "\n" + serr).Trim();
                                if (sc != 0 || Regex.IsMatch(text, @"(?i)\b(failed|failure|error|unknown partition|cannot)\b"))
                                    throw new InvalidOperationException($"步骤 {step.Index + 1} 切换槽位失败: {text}");
                                break;
                            }
                            default:
                                throw new InvalidOperationException($"步骤 {step.Index + 1} 命令未登记，已拒绝回放");
                        }
                        PushEventSafe("progress", new { percent = Math.Clamp(executed * 100d / total, 0, 100), operationId });
                    }

                    // Post-flash options, upstream priority: wipe data -> switch slot A -> lock BL -> reboot.
                    if (wipeData)
                    {
                        token.ThrowIfCancellationRequested();
                        LogEvent("vf", "warn", "后置：清除数据（fastboot -w）...");
                        var (wc, wout, werr) = await RunProcessWithArgsAsync(
                            FastbootExe, new[] { "-s", serial, "-w" },
                            cancellationToken: CancellationToken.None, timeoutSeconds: 0);
                        if (wc != 0 || Regex.IsMatch(wout + werr, @"(?i)\b(failed|failure|error)\b"))
                        {
                            optionalFailures++;
                            LogEvent("vf", "error", "清除数据失败: " + (wout + werr).Trim());
                        }
                        executed++;
                        PushEventSafe("progress", new { percent = Math.Clamp(executed * 100d / total, 0, 100), operationId });
                    }
                    if (switchSlotA)
                    {
                        token.ThrowIfCancellationRequested();
                        LogEvent("vf", "info", "后置：切换到 A 槽（set_active a）...");
                        var (ac, aout, aerr) = await RunProcessWithArgsAsync(
                            FastbootExe, new[] { "-s", serial, "set_active", "a" },
                            cancellationToken: CancellationToken.None, timeoutSeconds: 0);
                        if (ac != 0 || Regex.IsMatch(aout + aerr, @"(?i)\b(failed|failure|error|unknown partition|cannot)\b"))
                        {
                            optionalFailures++;
                            LogEvent("vf", "error", "切换 A 槽失败: " + (aout + aerr).Trim());
                        }
                        executed++;
                        PushEventSafe("progress", new { percent = Math.Clamp(executed * 100d / total, 0, 100), operationId });
                    }
                    if (lockBl)
                    {
                        token.ThrowIfCancellationRequested();
                        LogEvent("vf", "warn", "后置：回锁 Bootloader（oem lock）...");
                        var (lc, lout, lerr) = await RunProcessWithArgsAsync(
                            FastbootExe, new[] { "-s", serial, "oem", "lock" },
                            cancellationToken: CancellationToken.None, timeoutSeconds: 0);
                        if (lc != 0 || Regex.IsMatch(lout + lerr, @"(?i)\b(failed|failure|error|unknown command)\b"))
                        {
                            optionalFailures++;
                            LogEvent("vf", "error", "回锁失败: " + (lout + lerr).Trim());
                        }
                        executed++;
                        PushEventSafe("progress", new { percent = Math.Clamp(executed * 100d / total, 0, 100), operationId });
                    }
                    if (autoReboot)
                    {
                        token.ThrowIfCancellationRequested();
                        LogEvent("vf", "info", "后置：重启设备...");
                        var (rc, rout, rerr) = await RunProcessAsync(
                            FastbootExe, $"-s {serial} reboot",
                            cancellationToken: CancellationToken.None, timeoutSeconds: 30);
                        if (rc != 0)
                        {
                            optionalFailures++;
                            LogEvent("vf", "warn", "重启命令失败: " + (rout + rerr).Trim());
                        }
                        executed++;
                        PushEventSafe("progress", new { percent = 100d, operationId });
                    }

                    if (optionalFailures == 0)
                    {
                        LogEvent("vf", "success", $"脚本回放完成（{chosen.Count} 个步骤）");
                        PushEventSafe(VisualFlashCompletion.Channel,
                            VisualFlashCompletion.Succeeded(operationId, VisualFlashCompletion.OperationScriptReplay));
                    }
                    else
                    {
                        var summary = $"脚本回放存在失败：附加步骤失败 {optionalFailures}";
                        LogEvent("vf", "error", summary);
                        PushEventSafe(VisualFlashCompletion.Channel,
                            VisualFlashCompletion.Failed(operationId, VisualFlashCompletion.OperationScriptReplay, summary));
                    }
                }
                catch (OperationCanceledException)
                {
                    LogEvent("vf", "warn", "脚本回放已取消；已开始的设备写入会完整落盘后再停止");
                    PushEventSafe(VisualFlashCompletion.Channel, VisualFlashCompletion.Cancelled(operationId, VisualFlashCompletion.OperationScriptReplay));
                }
                catch (Exception ex)
                {
                    LogEvent("vf", "error", "脚本回放失败: " + BridgeErrorText.Sanitize(ex.Message));
                    PushEventSafe(VisualFlashCompletion.Channel,
                        VisualFlashCompletion.Failed(operationId, VisualFlashCompletion.OperationScriptReplay, BridgeErrorText.Sanitize(ex.Message)));
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    _vfCts.Clear(cts);
                }
            }, ct);

            return new { ok = true, operationId };
        }

        /// <summary>
        /// Read-only ADB batch backup (EDL-54): every visible GPT partition (userdata skipped) or
        /// an explicit selection, plus optional modem fingerprint partitions, through the same
        /// dd + pull read-back channel and output-path validation as <c>vf.readPartitions</c>.
        /// </summary>
        private async Task<object> VfBackupBatchAsync(JsonElement args)
        {
            var destDir = SafePath.ValidateUserOutputDirectory(Str(args, "destDir"), "destDir");
            Directory.CreateDirectory(destDir);
            var extension = Str(args, "extension", "img").Trim().TrimStart('.').ToLowerInvariant();
            if (extension is not ("img" or "bin"))
                throw new InvalidOperationException("回读格式只允许 img 或 bin");
            var exportXml = Bool(args, "exportXml");
            var includeFingerprint = Bool(args, "includeFingerprint", true);
            var expectedSerial = ParseExpectedVisualSerial(args);
            var requests = ParseVisualRequests(args, requireFile: false);

            var operationId = NextLongOperationId();
            var cts = new CancellationTokenSource();
            _vfCts.Replace(cts);
            if (!_vfCts.TryGetToken(out var ct))
                throw new InvalidOperationException("任务槽已关闭，请重试");

            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async token =>
            {
                var gateAcquired = false;
                try
                {
                    await DeviceOperationGate.WaitAsync(token);
                    gateAcquired = true;
                    var serial = ValidateAdbSerial(await RequireSingleAdbSerialAsync());
                    EnsureVisualSerial(serial, expectedSerial);
                    var prefix = await AdbRootPrefixAsync(serial);
                    var disks = await VfReadDeviceGptDisksAsync(serial, prefix, token);

                    List<VisualSelection> selected;
                    if (requests.Count > 0)
                    {
                        EnsureUniqueVisualRequests(requests);
                        foreach (var request in requests)
                            ValidateVisualPartitionName(request.Name);
                        selected = ValidateRequestsAgainstGpt(requests, disks);
                    }
                    else
                    {
                        selected = VfBuildFullTableRequests(disks, includeFingerprint);
                    }

                    var (files, xmlFiles) = await VfRunPartitionReadbackAsync(
                        serial, prefix, disks, selected, destDir, extension, exportXml, operationId, token);

                    LogEvent("vf", "success", $"批量备份完成：{files.Count} 个分区，{xmlFiles.Count} 个 XML");
                    PushEventSafe(VisualFlashCompletion.Channel,
                        VisualFlashCompletion.Succeeded(operationId, VisualFlashCompletion.OperationBackupBatch, destDir, files, xmlFiles));
                }
                catch (OperationCanceledException)
                {
                    LogEvent("vf", "warn", "批量备份已取消");
                    PushEventSafe(VisualFlashCompletion.Channel, VisualFlashCompletion.Cancelled(operationId, VisualFlashCompletion.OperationBackupBatch));
                }
                catch (Exception ex)
                {
                    LogEvent("vf", "error", "批量备份失败: " + BridgeErrorText.Sanitize(ex.Message));
                    PushEventSafe(VisualFlashCompletion.Channel,
                        VisualFlashCompletion.Failed(operationId, VisualFlashCompletion.OperationBackupBatch, BridgeErrorText.Sanitize(ex.Message)));
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    _vfCts.Clear(cts);
                }
            }, ct);

            return new { ok = true, operationId };
        }

        // ── script replay helpers ────────────────────────────────────────────────

        private static string VfResolveScriptImagesDir(string scriptFile)
        {
            var scriptDir = Path.GetFullPath(Path.GetDirectoryName(scriptFile) ?? string.Empty);
            var imagesDir = Path.Combine(scriptDir, "images");
            return Directory.Exists(imagesDir) ? Path.GetFullPath(imagesDir) : scriptDir;
        }

        private static string VfResolveScriptImagePath(string imagesDir, string? relative)
        {
            if (string.IsNullOrWhiteSpace(relative))
                throw new InvalidOperationException("脚本镜像路径为空，已拒绝");
            var full = Path.GetFullPath(Path.Combine(imagesDir, relative));
            var root = Path.TrimEndingDirectorySeparator(imagesDir) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"镜像路径越出脚本 images 目录，已拒绝: {relative}");
            return full;
        }

        private static List<int> ParseSelectedStepIndexes(JsonElement args)
        {
            var result = new List<int>();
            if (!args.TryGetProperty("selected", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return result;
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var idx))
                    result.Add(idx);
            }
            return result;
        }

        /// <summary>
        /// Pre-launch gate for one selected step: partition name, image existence / path policy,
        /// and the shared fastboot argument gate with the matching confirm token.
        /// </summary>
        private static void VfValidateScriptStepForReplay(XiaomiScriptStep step, string imagesDir, HashSet<string> required)
        {
            switch (step.Action)
            {
                case XiaomiScriptAction.Flash:
                    ValidateVisualPartitionName(step.Partition);
                    if (step.ImageRelativePath is null)
                        throw new InvalidOperationException($"步骤 {step.Index + 1}（第 {step.LineNumber} 行）fastboot flash 缺少镜像参数");
                    var image = VfResolveScriptImagePath(imagesDir, step.ImageRelativePath);
                    if (!BridgePathPolicy.IsRegularFile(image))
                        throw new InvalidOperationException($"步骤 {step.Index + 1}（第 {step.LineNumber} 行）镜像缺失: {step.ImageRelativePath}");
                    GuardFastbootArguments(new[] { "flash", step.Partition, image }, VfConfirmRequest("FLASH-BOOT"));
                    required.Add("FLASH-BOOT");
                    break;
                case XiaomiScriptAction.Erase:
                    ValidateVisualPartitionName(step.Partition);
                    GuardFastbootArguments(new[] { "erase", step.Partition }, VfConfirmRequest("ERASE"));
                    required.Add("ERASE");
                    break;
                case XiaomiScriptAction.SetActive:
                    GuardFastbootArguments(new[] { "set_active", step.Partition }, VfConfirmRequest("SWITCH-SLOT"));
                    required.Add("SWITCH-SLOT");
                    break;
                default:
                    throw new InvalidOperationException($"步骤 {step.Index + 1}（第 {step.LineNumber} 行）命令未登记，受控回放不执行");
            }
        }

        private static JsonElement VfConfirmRequest(string token)
        {
            using var doc = JsonDocument.Parse($"{{\"confirm\":\"{token}\"}}");
            return doc.RootElement.Clone();
        }

        // ── shared ADB read-back loop (vf.readPartitions / vf.backupBatch) ────────

        private async Task<(List<string> Files, List<string> XmlFiles)> VfRunPartitionReadbackAsync(
            string serial, string prefix, IReadOnlyList<VisualGptDisk> disks, List<VisualSelection> selected,
            string destDir, string extension, bool exportXml, long operationId, CancellationToken token)
        {
            var files = new List<string>();
            var totalBytes = selected.Sum(item => (decimal)item.Partition.SizeBytes);
            var root = Path.GetPathRoot(destDir);
            if (!string.IsNullOrEmpty(root))
            {
                try
                {
                    var drive = new DriveInfo(root);
                    if (drive.AvailableFreeSpace < totalBytes)
                        throw new InvalidOperationException("目标磁盘剩余空间不足，已拒绝回读");
                }
                catch (ArgumentException) { /* UNC or virtual path: skip the free-space probe */ }
            }

            for (var index = 0; index < selected.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var item = selected[index];
                var safeName = SafePartitionFileToken(item.Partition.Name);
                var remote = $"/sdcard/violet_vf_{safeName}_{Guid.NewGuid():N}.{extension}";
                var output = SafePath.ValidateNewOutputFile(
                    Path.Combine(destDir, $"LUN{item.Partition.Lun}_{safeName}.{extension}"), "output");
                var dev = await ResolveVfBlockDeviceAsync(serial, prefix, item.Partition.Name, token);
                var deviceSize = await VfBlockDeviceSizeAsync(serial, prefix, dev, token);
                if (deviceSize != item.Partition.SizeBytes)
                    throw new InvalidOperationException(
                        $"分区 {item.Partition.Name} 的块设备容量与 GPT 不一致，已拒绝回读");

                try
                {
                    LogEvent("vf", "info", $"回读 {item.Partition.Name}（{FormatBytes(item.Partition.SizeBytes)}）...");
                    var (dc, dout, de) = await RunProcessAsync(
                        _adbExe,
                        $"-s {serial} {prefix} \"dd if={dev} of={remote} bs=4M\"",
                        cancellationToken: token, timeoutSeconds: 0);
                    if (dc != 0) throw new InvalidOperationException("dd 回读失败: " + (dout + de).Trim());
                    var remoteSize = await VfRemoteFileSizeAsync(serial, prefix, remote, token);
                    if (remoteSize != item.Partition.SizeBytes)
                        throw new InvalidOperationException("设备临时镜像大小与 GPT 不一致");
                    var (pc, pout, pe) = await RunProcessWithArgsAsync(
                        _adbExe,
                        new[] { "-s", serial, "pull", remote, output },
                        cancellationToken: token, timeoutSeconds: 0);
                    if (pc != 0) throw new InvalidOperationException("pull 失败: " + (pout + pe).Trim());
                    var localSize = (ulong)new FileInfo(output).Length;
                    if (localSize != item.Partition.SizeBytes)
                        throw new InvalidOperationException(
                            $"回读文件大小异常（期望 {item.Partition.SizeBytes}，实际 {localSize}）");
                    files.Add(output);
                }
                catch
                {
                    if (File.Exists(output))
                    {
                        try { File.Delete(output); } catch { }
                    }
                    throw;
                }
                finally
                {
                    await VfRemoveRemoteAsync(serial, prefix, remote);
                }

                PushEventSafe("progress", new
                {
                    percent = Math.Clamp((index + 1) * 100d / selected.Count, 0, 100),
                    operationId,
                });
            }

            var xmlFiles = exportXml
                ? await VfWriteGptBinsAndXmlAsync(destDir, disks, selected, token, generatedImages: files)
                : new List<string>();
            return (files, xmlFiles);
        }

        private static List<VisualSelection> VfBuildFullTableRequests(
            IReadOnlyList<VisualGptDisk> disks, bool includeFingerprint)
        {
            var selected = new List<VisualSelection>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var disk in disks)
            {
                foreach (var part in disk.Partitions)
                {
                    if (part.Name.Equals("userdata", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!includeFingerprint &&
                        Regex.IsMatch(part.Name, @"^(modemst1|modemst2|modem)$", RegexOptions.IgnoreCase))
                        continue;
                    if (!seen.Add(part.Name)) continue;
                    selected.Add(new VisualSelection(part, disk));
                }
            }
            if (selected.Count == 0)
                throw new InvalidOperationException("设备 GPT 中没有可备份的分区");
            return selected;
        }
    }
}
