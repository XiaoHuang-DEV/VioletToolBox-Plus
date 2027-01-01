using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OplusEdlTool.Services;
using VioletToolBox.Core;
using VioletToolBox.Edl;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// EDL maintenance operations exposed to the WebUI: factory reset, GPT backup,
    /// modem fingerprint backup, OEM unlock, and diagnostic port activation.
    /// </summary>
    public partial class WebUIBridge
    {
        // ═══════════ 1. edl.factoryReset: factory reset ═══════════
        private async Task<object> EdlFactoryReset(JsonElement args)
        {
            var port = await ResolveEdlPortAsync(Str(args, "port"));
            var storage = StorageArg(args);
            // Safety gate: erasing userdata/metadata/frp is irreversible; confirm word RESET is required.
            RequireConfirm(args, "RESET");
            var targets = new[] { "userdata", "metadata", "frp" };
            foreach (var target in targets) GuardPartitionErase(target);
            var operationId = EdlLongTaskAsync(port, async (svc, rwmode, ct) =>
            {
                var table = await svc.ReadPartitionTableAsync(port, rwmode, ct);
                int erased = 0, failed = 0;
                foreach (var name in targets)
                {
                    ctCheck();
                    var part = table?.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (part == null)
                    {
                        LogEvent("edl", "warn", $"分区 {name} 未在分区表中找到，跳过");
                        continue;
                    }
                    LogEvent("edl", "info", $"擦除 {name}");
                    var ok = await svc.ErasePartitionAsync(port, rwmode, part, ct);
                    if (ok) erased++; else failed++;
                    LogEvent("edl", ok ? "success" : "error", $"擦除 {name} {(ok ?"成功" : "失败")}");
                }
                if (erased == 0)
                    throw new InvalidOperationException("没有成功擦除任何目标分区，恢复出厂设置中止");
                if (failed > 0)
                    throw new InvalidOperationException($"恢复出厂设置存在失败分区：成功 {erased}，失败 {failed}");
                LogEvent("edl", "info", "数据擦除完成，正在重启设备");
                if (!await svc.ResetDeviceAsync(port, ct))
                    throw new InvalidOperationException("设备复位命令失败，无法确认设备已重启");
                LogEvent("edl", "success", "恢复出厂设置完成（设备已重启）");
            }, storage);
            return new { ok = true, operationId };
        }

        // ═══════════ 2. edl.backupGpt: back up the GPT partition ═══════════
        private async Task<object> EdlBackupGpt(JsonElement args)
        {
            var port = await ResolveEdlPortAsync(Str(args, "port"));
            var destDir = Str(args, "destDir");
            if (string.IsNullOrEmpty(destDir)) throw new InvalidOperationException("缺少备份目录");
            destDir = SafePath.ValidateUserOutputDirectory(destDir, "destDir");
            var storage = StorageArg(args);
            var operationId = EdlLongTaskAsync(port, async (svc, rwmode, ct) =>
            {
                var table = await svc.ReadPartitionTableAsync(port, rwmode, ct) ?? throw new InvalidOperationException("读取分区表失败");
                var gptParts = table.Where(p => p.Name.Contains("gpt", StringComparison.OrdinalIgnoreCase)).ToList();
                var backupDir = Path.Combine(destDir, "Violet_gpt_backup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                var dirExisted = Directory.Exists(backupDir);
                var preExisting = dirExisted
                    ? new HashSet<string>(Directory.EnumerateFiles(backupDir), StringComparer.OrdinalIgnoreCase)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Directory.CreateDirectory(backupDir);
                try
                {
                if (gptParts.Count == 0)
                {
                    // Standard devices do not expose a partition named "gpt": read the raw GPT table
                    // (primary header + entry array, backup header + entry array) from each LUN.
                    var maxLun = svc.StorageType == "emmc" ? 0 : (int)VioletToolBox.Core.EdlPartitionRules.MaxUfsLun;
                    var rawSaved = 0;
                    for (var lun = 0; lun <= maxLun; lun++)
                    {
                        ctCheck();
                        try
                        {
                            var files = await svc.BackupGptTableAsync(port, rwmode, lun, backupDir, ct);
                            if (files.Count == 0) continue;
                            rawSaved += files.Count;
                            foreach (var file in files)
                                LogEvent("edl", "success", $"已备份 GPT 原表 -> {file}");
                        }
                        catch (Exception ex)
                        {
                            LogEvent("edl", "warn", $"LUN{lun} GPT 原表备份失败: {BridgeErrorText.Sanitize(ex.Message)}");
                        }
                    }
                    if (rawSaved == 0)
                        throw new InvalidOperationException("分区表中未识别到 GPT 分区，且无法读取任何 LUN 的原始 GPT 表");
                    LogEvent("edl", "success", $"GPT 备份完成（原始表 {rawSaved} 个文件）-> {backupDir}");
                    return;
                }
                int saved = 0;
                int failed = 0;
                foreach (var part in gptParts)
                {
                    ctCheck();
                    LogEvent("edl", "info", $"备份 GPT 分区 {part.Name} (LUN {part.Lun})");
                    var file = await svc.BackupPartitionAsync(port, rwmode, part, backupDir, ct);
                    if (string.IsNullOrEmpty(file) || !File.Exists(file))
                    {
                        failed++;
                        LogEvent("edl", "error", $"备份 {part.Name} 失败");
                        continue;
                    }
                    saved++;
                    LogEvent("edl", "success", $"已备份 -> {file}");
                }
                if (saved == 0)
                    throw new InvalidOperationException("GPT 分区备份全部失败");
                if (failed > 0)
                    throw new InvalidOperationException($"GPT 备份未全部成功：成功 {saved}，失败 {failed}");
                LogEvent("edl", "success", $"GPT 备份完成 -> {backupDir}");
                }
                catch
                {
                    RollbackNewBackupFiles(backupDir, preExisting, dirExisted);
                    throw;
                }
            }, storage);
            return new { ok = true, operationId };
        }

        // ═══════════ 3. edl.backupModemFingerprint: back up the modem fingerprint ═══════════
        private async Task<object> EdlBackupModemFingerprint(JsonElement args)
        {
            var port = await ResolveEdlPortAsync(Str(args, "port"));
            var destDir = Str(args, "destDir");
            if (string.IsNullOrEmpty(destDir)) throw new InvalidOperationException("缺少备份目录");
            destDir = SafePath.ValidateUserOutputDirectory(destDir, "destDir");
            var storage = StorageArg(args);
            var operationId = EdlLongTaskAsync(port, async (svc, rwmode, ct) =>
            {
                var table = await svc.ReadPartitionTableAsync(port, rwmode, ct) ?? throw new InvalidOperationException("读取分区表失败");
                var modemParts = table
                    .Where(p => Regex.IsMatch(p.Name, @"^(modemst1|modemst2|modem)$", RegexOptions.IgnoreCase))
                    .ToList();
                if (modemParts.Count == 0)
                    throw new InvalidOperationException("分区表中未识别到基带指纹分区（modemst1/modemst2）");
                var backupDir = Path.Combine(destDir, "Violet_Backup_Modem_backup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                var dirExisted = Directory.Exists(backupDir);
                var preExisting = dirExisted
                    ? new HashSet<string>(Directory.EnumerateFiles(backupDir), StringComparer.OrdinalIgnoreCase)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Directory.CreateDirectory(backupDir);
                try
                {
                int saved = 0;
                int failed = 0;
                foreach (var part in modemParts)
                {
                    ctCheck();
                    LogEvent("edl", "info", $"备份基带分区 {part.Name}");
                    var file = await svc.BackupPartitionAsync(port, rwmode, part, backupDir, ct);
                    if (string.IsNullOrEmpty(file) || !File.Exists(file))
                    {
                        failed++;
                        LogEvent("edl", "error", $"备份 {part.Name} 失败");
                        continue;
                    }
                    saved++;
                    LogEvent("edl", "success", $"已备份 -> {file}");
                }
                if (saved == 0)
                    throw new InvalidOperationException("基带指纹分区备份全部失败");
                if (failed > 0)
                    throw new InvalidOperationException($"基带指纹备份未全部成功：成功 {saved}，失败 {failed}");
                LogEvent("edl", "success", $"基带指纹备份完成 -> {backupDir}");
                }
                catch
                {
                    RollbackNewBackupFiles(backupDir, preExisting, dirExisted);
                    throw;
                }
            }, storage);
            return new { ok = true, operationId };
        }

        // ═══════════ 4. edl.forceOem: force-enable OEM (unlock by erasing frp) ═══════════
        private async Task<object> EdlForceOem(JsonElement args)
        {
            var port = await ResolveEdlPortAsync(Str(args, "port"));
            var storage = StorageArg(args);
            // Safety gate: erasing frp removes the account lock / factory reset protection; confirm word CONFIRM-UNLOCK is required.
            RequireConfirm(args, "CONFIRM-UNLOCK");
            GuardPartitionErase("frp");
            var operationId = EdlLongTaskAsync(port, async (svc, rwmode, ct) =>
            {
                var table = await svc.ReadPartitionTableAsync(port, rwmode, ct) ?? throw new InvalidOperationException("读取分区表失败");
                var frp = table.FirstOrDefault(p => string.Equals(p.Name, "frp", StringComparison.OrdinalIgnoreCase));
                if (frp == null)
                    throw new InvalidOperationException("分区表中未找到 frp 分区，无法强开 OEM");
                LogEvent("edl", "info", "正在擦除 frp 分区（强开 OEM 解锁）");
                var ok = await svc.ErasePartitionAsync(port, rwmode, frp, ct);
                if (!ok)
                    throw new InvalidOperationException("frp 擦除失败，OEM 解锁未完成");
                LogEvent("edl", "success", "frp 已擦除，OEM 解锁完成");
            }, storage);
            return new { ok = true, operationId };
        }

        // ═══════════ 5. basic.enableDiagPort: force-enable the modem diagnostic port ═══════════
        private async Task<object> BasicEnableDiagPort(JsonElement args)
        {
            RequireConfirm(args, "BASIC-USB-CONFIG");
            var gateAcquired = false;
            if (!await TryAcquireDeviceOperationGateAsync())
                return new { ok = false, reason = "busy", message = "有其它设备操作在进行，请等待当前操作完成后再试" };
            gateAcquired = true;
            try
            {
                var serial = await RequireSingleAdbSerialAsync();
                var prefix = await AdbRootPrefixAsync(serial);
                var cmds = new[]
                {
                    "setprop sys.usb.config diag,adb",
                    "setprop persist.sys.usb.config diag,adb",
                    "setprop persist.vendor.usb.config diag,adb"
                };
                var sb = new StringBuilder();
                var failed = 0;
                foreach (var c in cmds)
                {
                    var (code, out_, err) = await RunProcessAsync(_adbExe, $"-s {serial} {prefix} \"{c}\"", timeoutSeconds: 15);
                    if (code != 0) failed++;
                    sb.AppendLine($"> {c}: {(code == 0 ? "ok" : "fail")} {out_.Trim()}{err.Trim()}");
                }
                var success = failed == 0;
                LogEvent("basic", success ? "success" : "error",
                    $"基带调试端口命令{(success ?"已执行（切换后请重插 USB）" : "存在失败")}:\n{sb}");
                return new { ok = success, @out = sb.ToString() };
            }
            finally
            {
                if (gateAcquired) DeviceOperationGate.Release();
            }
        }

        // ═══════════ 6. edl.rebootToEdl: send the power-reset reboot command back into EDL ═══════════
        private async Task<object> EdlRebootToEdl(JsonElement args)
        {
            var port = await ResolveEdlPortAsync(Str(args, "port"));
            var storage = StorageArg(args);
            var operationId = EdlLongTaskAsync(port, async (svc, rwmode, ct) =>
            {
                LogEvent("edl", "info", "正在发送重启到 EDL 命令（power reset）");
                if (!await svc.RebootToEdlAsync(port, ct))
                    throw new InvalidOperationException("重启到 EDL 命令发送失败，请查看通信日志");
                LogEvent("edl", "success", "重启命令已发送，设备正在重启进入 EDL");
            }, storage);
            return new { ok = true, operationId };
        }

        // ═══════════ 7. edl.ocdt.analyze: local TDCO/OCDT header + project-id analysis (offline) ═══════════
        private object EdlOcdtAnalyze(JsonElement args)
        {
            var input = BridgePathPolicy.EnsureRegularFile(Str(args, "input", Str(args, "file")), "input");
            var data = File.ReadAllBytes(input);
            var result = OcdtAnalyzer.Analyze(data, data.LongLength);

            LogEvent("edl", "info", $"OCDT 分析：{Path.GetFileName(input)}");
            LogEvent("edl", "info", $"版本 {result.Version}，数据偏移 0x{result.DataOffset:X}，长度 0x{result.DataLength:X}");
            LogEvent("edl", "info", $"projId [{result.ProjectId1}, {result.ProjectId2}, {result.ProjectId3}]，变体 {result.Variant}，{result.FileType}");
            if (result.MatchedDevice != null)
                LogEvent("edl", "info", $"匹配设备代号：{result.MatchedDevice}");
            if (result.MtkNeedsOsig)
                LogEvent("edl", "warn", "该机型为旧款 MTK，需要有效 OSIG 签名，空 OSIG 可能无法使用");
            if (result.HasOsig)
                LogEvent("edl", "info", $"OSIG Version={result.OsigVersion}，MD5={result.OsigMd5}");

            return new
            {
                ok = true,
                analysis = new
                {
                    version = result.Version,
                    dataOffset = result.DataOffset,
                    dataLength = result.DataLength,
                    projectIds = new[] { result.ProjectId1, result.ProjectId2, result.ProjectId3 },
                    projectIdsMatch = result.ProjectIdsMatch,
                    projectIdEmpty = result.ProjectIdEmpty,
                    variant = result.Variant,
                    fileType = result.FileType,
                    matchedDevice = result.MatchedDevice,
                    mtkNeedsOsig = result.MtkNeedsOsig,
                    hasOsig = result.HasOsig,
                    osigVersion = result.OsigVersion,
                    osigDeviceId = result.OsigDeviceId,
                    osigMd5 = result.OsigMd5,
                    hasTdcoCopy = result.HasTdcoCopy,
                    hasRsaSignature = result.HasRsaSignature,
                    hasBackupOsig = result.HasBackupOsig
                }
            };
        }

        // ═══════════ 8. edl.ocdt.generate: local 8MB/128KB OCDT image generation (offline) ═══════════
        private object EdlOcdtGenerate(JsonElement args)
        {
            var projId = Int(args, "projId");
            if (projId is < 1 or > 65535)
                throw new InvalidOperationException("projId 需为 1–65535 的数字项目号");
            var size = Str(args, "size", "128kb").ToLowerInvariant();
            if (size is not ("8mb" or "128kb"))
                throw new InvalidOperationException("size 仅支持 8mb / 128kb");
            var variant = Str(args, "variant", "standard");
            if (variant is not ("standard" or "fill02" or "geyixue_fill" or "mixed_projid"))
                throw new InvalidOperationException("variant 仅支持 standard / fill02 / geyixue_fill / mixed_projid");
            var strId = Str(args, "strId");
            var destDir = SafePath.ValidateUserOutputDirectory(Str(args, "destDir", Str(args, "outputDir")), "destDir");

            byte[]? osigBackup = null;
            var osigFile = Str(args, "osigFile");
            if (!string.IsNullOrWhiteSpace(osigFile))
                osigBackup = File.ReadAllBytes(BridgePathPolicy.EnsureRegularFile(osigFile, "osigFile"));

            byte[] image = size == "8mb"
                ? OcdtGenerator.Build8Mb(projId, variant, strId, osigBackup)
                : OcdtGenerator.Build128Kb(projId, variant, osigBackup);

            var fileName = SafePath.GetSafeFileName($"violet_ocdt_{projId}_{size}.img");
            var outputPath = SafePath.ValidateNewOutputFile(Path.Combine(destDir, fileName), "outputPath");
            File.WriteAllBytes(outputPath, image);

            LogEvent("edl", "success", $"已生成 {size} OCDT（projId={projId}, variant={variant}）-> {outputPath}");
            return new { ok = true, outputPath, size, projId, variant };
        }

        // ═══════════ 10. edl.rebootToRecovery / edl.rebootToFastbootd: write the built-in misc patch, verify, reboot ═══════════
        // EDL-13 / EDL-14: the bootloader reads the misc command field on the next boot.
        // Only the two fixed 2048-byte MiscImageBuilder images may reach misc; the generic
        // flash channel keeps misc rejected through GuardPartitionWrite. The original block
        // is backed up before the write, read back and byte-compared afterwards, and any
        // failure or mismatch rolls the backup back before reporting.
        private enum MiscRebootTarget { Recovery, Fastbootd }

        private async Task<object> EdlRebootToRecovery(JsonElement args) =>
            await EdlRebootViaMiscAsync(args, MiscRebootTarget.Recovery);

        private async Task<object> EdlRebootToFastbootd(JsonElement args) =>
            await EdlRebootViaMiscAsync(args, MiscRebootTarget.Fastbootd);

        private async Task<object> EdlRebootViaMiscAsync(JsonElement args, MiscRebootTarget target)
        {
            RequireConfirm(args, "MISC-REBOOT");
            var image = target == MiscRebootTarget.Recovery
                ? MiscImageBuilder.BuildRecovery()
                : MiscImageBuilder.BuildFastbootd();
            // Controlled exception: rejects non-misc targets and any non-built-in payload.
            GuardBuiltinMiscWrite("misc", image);

            var gateAcquired = false;
            var serial = "";
            var prefix = "";
            var dev = "";
            var backupLocal = "";
            var localPatch = "";
            var localReadback = "";
            var remoteBackup = "";
            var remotePatch = "";
            var remoteReadback = "";
            try
            {
                if (!await TryAcquireDeviceOperationGateAsync())
                    return new { ok = false, reason = "busy", message = "有其它设备操作在进行，请等待当前操作完成后再试" };
                gateAcquired = true;

                serial = await RequireSingleAdbSerialAsync();
                prefix = await AdbRootPrefixAsync(serial);
                dev = await ResolveTwrpBlockDeviceAsync(serial, prefix, "misc");

                // 1) Read the block size, back up the whole original misc block over dd, pull
                //    it to a local temp file, and verify the pulled size matches the device size.
                var (bsCode, bsOut, bsErr) = await RunProcessAsync(_adbExe,
                    $"-s {serial} {prefix} \"blockdev --getsize64 {dev}\"", timeoutSeconds: 15);
                if (bsCode != 0 || !long.TryParse(bsOut.Trim(), out var deviceSize) || deviceSize < MiscImageBuilder.TotalSize)
                    throw new InvalidOperationException(
                        $"无法读取 misc 分区容量，拒绝写入（{(bsOut + bsErr).Trim()}）");

                var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                remoteBackup = $"/sdcard/violet_misc_backup_{stamp}.bin";
                backupLocal = Path.Combine(Path.GetTempPath(), $"violet_misc_backup_{stamp}.bin");
                var (dc, dout, de) = await RunProcessAsync(_adbExe,
                    $"-s {serial} {prefix} \"dd if={dev} of={remoteBackup} bs=4M\"", timeoutSeconds: 0);
                if (dc != 0)
                    throw new InvalidOperationException("dd 备份原 misc 失败:" + (dout + de).Trim());
                var (pullCode, pullOut, pullErr) = await RunProcessAsync(_adbExe,
                    $"-s {serial} pull \"{remoteBackup}\" \"{backupLocal}\"", timeoutSeconds: 0);
                if (pullCode != 0)
                    throw new InvalidOperationException("备份拉取到本地失败:" + (pullOut + pullErr).Trim());
                var backupBytes = await File.ReadAllBytesAsync(backupLocal);
                if (backupBytes.Length != deviceSize)
                    throw new InvalidOperationException(
                        $"备份大小校验失败：设备 {deviceSize} 字节，本地备份 {backupBytes.Length} 字节");

                // 2) Push the fixed 2048-byte patch and verify its size on device before writing.
                remotePatch = $"/sdcard/violet_misc_patch_{stamp}.bin";
                localPatch = Path.Combine(Path.GetTempPath(), $"violet_misc_patch_{stamp}.bin");
                await File.WriteAllBytesAsync(localPatch, image);
                var (pushCode, pushOut, pushErr) = await RunProcessAsync(_adbExe,
                    $"-s {serial} push \"{localPatch}\" \"{remotePatch}\"", timeoutSeconds: 30);
                if (pushCode != 0)
                    throw new InvalidOperationException("补丁推送失败:" + (pushOut + pushErr).Trim());
                var (statCode, statOut, statErr) = await RunProcessAsync(_adbExe,
                    $"-s {serial} shell \"stat -c %s {remotePatch}\"", timeoutSeconds: 15);
                if (statCode != 0 || !long.TryParse(statOut.Trim(), out var patchSize) || patchSize != MiscImageBuilder.TotalSize)
                    throw new InvalidOperationException(
                        $"补丁大小校验失败（应为 {MiscImageBuilder.TotalSize} 字节，收到 {(statOut + statErr).Trim()}）");

                // 3) Write the patch. Cancellation is suppressed for dd: an interrupted write
                //    would leave misc half-patched.
                var (wc, wout, we) = await RunProcessAsync(_adbExe,
                    $"-s {serial} {prefix} \"dd if={remotePatch} of={dev} bs={MiscImageBuilder.TotalSize} count=1\"",
                    cancellationToken: CancellationToken.None, timeoutSeconds: 0);
                if (wc != 0)
                {
                    await RollbackMiscBackupAsync(serial, prefix, dev, backupLocal, remoteBackup);
                    throw new InvalidOperationException("dd 写入 misc 失败，已回滚备份:" + (wout + we).Trim());
                }
                await RunProcessAsync(_adbExe,
                    $"-s {serial} {prefix} \"sync\"", cancellationToken: CancellationToken.None, timeoutSeconds: 30);

                // 4) Read back 2048 bytes and byte-compare; mismatch rolls the backup back.
                remoteReadback = $"/sdcard/violet_misc_readback_{stamp}.bin";
                localReadback = Path.Combine(Path.GetTempPath(), $"violet_misc_readback_{stamp}.bin");
                var (rc, rout, re_) = await RunProcessAsync(_adbExe,
                    $"-s {serial} {prefix} \"dd if={dev} of={remoteReadback} bs={MiscImageBuilder.TotalSize} count=1\"",
                    timeoutSeconds: 0);
                if (rc != 0)
                {
                    await RollbackMiscBackupAsync(serial, prefix, dev, backupLocal, remoteBackup);
                    throw new InvalidOperationException("回读 misc 失败，已回滚备份:" + (rout + re_).Trim());
                }
                var (rbPullCode, _, rbPullErr) = await RunProcessAsync(_adbExe,
                    $"-s {serial} pull \"{remoteReadback}\" \"{localReadback}\"", timeoutSeconds: 0);
                if (rbPullCode == 0)
                {
                    var readback = await File.ReadAllBytesAsync(localReadback);
                    if (!MiscImageBuilder.ReadbackMatches(image, readback))
                    {
                        await RollbackMiscBackupAsync(serial, prefix, dev, backupLocal, remoteBackup);
                        throw new InvalidOperationException("misc 回读与随应用提供的镜像不一致，已回滚备份");
                    }
                }
                else
                {
                    // A written-but-unverified misc block is not acceptable: the whole point of
                    // the read-back is to prove the bytes landed. Restore the backup instead.
                    await RollbackMiscBackupAsync(serial, prefix, dev, backupLocal, remoteBackup);
                    throw new InvalidOperationException("回读拉取失败，无法校验写入结果，已回滚备份:" + rbPullErr.Trim());
                }

                LogEvent("edl", "success",
                    target == MiscRebootTarget.Recovery
                        ? "misc 已写入 boot-recovery 并校验通过，正在重启进入 Recovery"
                        : "misc 已写入 boot-fastboot 并校验通过，正在重启进入 FastbootD");

                // 5) Reboot into the target mode. The device drops off adb; the reboot command
                //    itself is fire-and-forget after the verified write.
                var rebootMode = target == MiscRebootTarget.Recovery ? "recovery" : "fastboot";
                await RunProcessAsync(_adbExe, $"-s {serial} reboot {rebootMode}", timeoutSeconds: 15);
                return new { ok = true, command = target == MiscRebootTarget.Recovery ? MiscImageBuilder.CommandRecovery : MiscImageBuilder.CommandFastbootd };
            }
            finally
            {
                if (gateAcquired) DeviceOperationGate.Release();
                await CleanupMiscRemoteTempAsync(serial, prefix, remoteBackup, remotePatch, remoteReadback);
                foreach (var local in new[] { backupLocal, localPatch, localReadback })
                {
                    try { if (File.Exists(local)) File.Delete(local); } catch { }
                }
            }
        }

        private async Task RollbackMiscBackupAsync(string serial, string prefix, string dev, string backupLocal, string remoteBackup)
        {
            try
            {
                var (pc, _, pe) = await RunProcessAsync(_adbExe,
                    $"-s {serial} push \"{backupLocal}\" \"{remoteBackup}\"", timeoutSeconds: 30);
                if (pc != 0)
                {
                    LogEvent("edl", "error", $"备份回滚推送失败: {pe.Trim()}");
                    return;
                }
                var (dc, dout, de) = await RunProcessAsync(_adbExe,
                    $"-s {serial} {prefix} \"dd if={remoteBackup} of={dev} bs=4M\"",
                    cancellationToken: CancellationToken.None, timeoutSeconds: 0);
                if (dc != 0)
                {
                    LogEvent("edl", "error", $"备份回滚 dd 失败: {(dout + de).Trim()}");
                    return;
                }
                await RunProcessAsync(_adbExe,
                    $"-s {serial} {prefix} \"sync\"", cancellationToken: CancellationToken.None, timeoutSeconds: 30);

                // A successful dd exit code alone does not prove the block carries the original
                // bytes again: read 2048 bytes back and compare against the local backup head
                // before telling the operator the device is safe.
                var verifyRemote = $"{remoteBackup}.verify";
                var verifyLocal = backupLocal + ".verify";
                try
                {
                    var (vc, vout, verr) = await RunProcessAsync(_adbExe,
                        $"-s {serial} {prefix} \"dd if={dev} of={verifyRemote} bs={MiscImageBuilder.TotalSize} count=1\"",
                        cancellationToken: CancellationToken.None, timeoutSeconds: 0);
                    if (vc != 0)
                    {
                        LogEvent("edl", "error", $"回滚已完成但回读失败，请手动核对 misc: {(vout + verr).Trim()}");
                        return;
                    }
                    var (pullCode, _, pullErr) = await RunProcessAsync(_adbExe,
                        $"-s {serial} pull \"{verifyRemote}\" \"{verifyLocal}\"", timeoutSeconds: 30);
                    if (pullCode != 0)
                    {
                        LogEvent("edl", "error", $"回滚已完成但回读拉取失败，请手动核对 misc: {pullErr.Trim()}");
                        return;
                    }
                    var original = await File.ReadAllBytesAsync(backupLocal);
                    var restored = await File.ReadAllBytesAsync(verifyLocal);
                    var matches = original.Length >= MiscImageBuilder.TotalSize
                        && MiscImageBuilder.ReadbackMatches(
                            original[..MiscImageBuilder.TotalSize], restored);
                    LogEvent("edl", matches ? "success" : "error",
                        matches
                            ? "原 misc 备份已回滚，回读逐字节一致"
                            : "回滚后回读与备份不一致，misc 状态需人工核对，请勿直接重启");
                }
                finally
                {
                    try { if (File.Exists(verifyLocal)) File.Delete(verifyLocal); } catch { }
                    await CleanupMiscRemoteTempAsync(serial, prefix, verifyRemote);
                }
            }
            catch (Exception ex)
            {
                LogEvent("edl", "error", $"备份回滚异常: {BridgeErrorText.Sanitize(ex.Message)}");
            }
        }

        private async Task CleanupMiscRemoteTempAsync(string serial, string prefix, params string[] remotes)
        {
            foreach (var remote in remotes)
            {
                if (string.IsNullOrEmpty(remote)) continue;
                try
                {
                    await RunProcessAsync(_adbExe,
                        $"-s {serial} {prefix} \"rm -f {remote}\"", timeoutSeconds: 15);
                }
                catch (Exception ex)
                {
                    LogEvent("edl", "warn", $"设备临时文件清理失败 {remote}: {BridgeErrorText.Sanitize(ex.Message)}");
                }
            }
        }

        // ═══════════ 9. edl.exportLogs: package the current session UI + comm logs into a local zip (offline) ═══════════
        private object EdlExportLogs(JsonElement args)
        {
            var destDir = SafePath.ValidateUserOutputDirectory(Str(args, "destDir", Str(args, "outputDir")), "destDir");
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var zipPath = SafePath.ValidateNewOutputFile(Path.Combine(destDir, $"violet_edl_logs_{stamp}.zip"), "zipPath");

            var ui = SessionLogBuffer.SnapshotUi();
            var comm = SessionLogBuffer.SnapshotComm();

            using var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create);
            var uiEntry = zip.CreateEntry("ui_log.txt", System.IO.Compression.CompressionLevel.Optimal);
            using (var w = new StreamWriter(uiEntry.Open(), new UTF8Encoding(false)))
                foreach (var e in ui)
                    w.WriteLine($"{e.Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{e.Channel}/{e.Level}] {e.Message}");
            var commEntry = zip.CreateEntry("comm_log.txt", System.IO.Compression.CompressionLevel.Optimal);
            using (var w = new StreamWriter(commEntry.Open(), new UTF8Encoding(false)))
                foreach (var line in comm)
                    w.WriteLine(line);

            LogEvent("edl", "success", $"会话日志已打包（界面 {ui.Count} 行，通信 {comm.Count} 行）-> {zipPath}");
            return new { ok = true, outputPath = zipPath, uiLines = ui.Count, commLines = comm.Count };
        }

        /// <summary>
        /// Removes only files created by this backup run; pre-existing files stay untouched.
        /// A backup directory created by this run is removed when it ends up empty.
        /// </summary>
        private void RollbackNewBackupFiles(string backupDir, HashSet<string> preExisting, bool dirExisted)
        {
            if (!Directory.Exists(backupDir)) return;
            try
            {
                foreach (var file in Directory.EnumerateFiles(backupDir))
                {
                    if (preExisting.Contains(file)) continue;
                    try { File.Delete(file); } catch { }
                }
                if (!dirExisted)
                {
                    Directory.Delete(backupDir, true);
                }
            }
            catch (Exception ex)
            {
                LogEvent("edl", "warn", $"备份半成品回滚失败: {BridgeErrorText.Sanitize(ex.Message)}");
            }
        }

        // ═══════════ EDL cloud loader catalog / download cache ═══════════

        private static readonly HttpClient EdlCloudCatalogHttp = new() { Timeout = TimeSpan.FromSeconds(20) };

        /// <summary>Fetches the Firehose loader catalog (manifest.php / index.json / manifest.json, legacy oneplus fallback).</summary>
        private static async Task<object> EdlCloudLoadersAsync()
        {
            var loaders = await EdlCloudCatalog.FetchOptionsAsync(EdlCloudCatalogHttp).ConfigureAwait(false);
            return new { ok = true, loaders };
        }

        /// <summary>Downloads, caches and resolves one cloud loader package selected from the catalog.</summary>
        private async Task<object> EdlCloudDownloadAsync(JsonElement args)
        {
            var displayName = Str(args, "displayName").Trim();
            var brand = Str(args, "brandName").Trim();
            var folder = Str(args, "folderName").Trim();
            var downloadUrl = Str(args, "downloadUrl").Trim();
            if (string.IsNullOrWhiteSpace(downloadUrl))
                throw new InvalidOperationException("缺少云端引导下载地址");
            var entry = new EdlCloudLoaderEntry(
                string.IsNullOrWhiteSpace(displayName) ? folder : displayName,
                brand,
                folder,
                downloadUrl,
                Bool(args, "requiresOplusPackage"),
                Int(args, "sortOrder", 0),
                Str(args, "loaderType"),
                Str(args, "firehoseProfile"),
                Str(args, "authType"));

            LogEvent("edl", "info", $"下载云端引导包: {entry.DisplayName}");
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            var lastPercent = -1;
            var result = await EdlCloudDownloader.ResolveAsync(entry, client, null, percent =>
            {
                var value = (int)Math.Clamp(percent, 0, 100);
                if (value >= lastPercent + 5 || value == 100)
                {
                    lastPercent = value;
                    PushEventSafe("edlCloudProgress", new { percent = value });
                }
            }).ConfigureAwait(false);
            LogEvent("edl", "success", $"云端引导包已加载: {entry.DisplayName}{(result.FromCache ?"（缓存）" : "")}");
            return new
            {
                ok = true,
                programmer = result.ProgrammerPath,
                digest = result.DigestPath ?? "",
                sig = result.SignaturePath ?? "",
                cacheDir = result.CacheDirectory,
                fromCache = result.FromCache
            };
        }
    }
}
