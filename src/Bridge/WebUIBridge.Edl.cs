using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using OplusEdlTool.Services;
using VioletToolBox.Core;

namespace WpfApp1
{
    /// <summary>
    /// EDL maintenance operations exposed to the WebUI: factory reset, GPT backup,
    /// modem fingerprint backup, OEM unlock, and diagnostic port activation.
    /// </summary>
    public partial class WebUIWindow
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
                    LogEvent("edl", "info", $"擦除 {name} ...");
                    var ok = await svc.ErasePartitionAsync(port, rwmode, part, ct);
                    if (ok) erased++; else failed++;
                    LogEvent("edl", ok ? "success" : "error", $"擦除 {name} {(ok ? "成功" : "失败")}");
                }
                if (erased == 0)
                    throw new InvalidOperationException("没有成功擦除任何目标分区，恢复出厂设置中止。");
                if (failed > 0)
                    throw new InvalidOperationException($"恢复出厂设置存在失败分区：成功 {erased}，失败 {failed}。");
                LogEvent("edl", "info", "数据擦除完成，正在重启设备...");
                if (!await svc.ResetDeviceAsync(port, ct))
                    throw new InvalidOperationException("设备复位命令失败，无法确认设备已重启。");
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
                            LogEvent("edl", "warn", $"LUN{lun} GPT 原表备份失败: {ex.Message}");
                        }
                    }
                    if (rawSaved == 0)
                        throw new InvalidOperationException("分区表中未识别到 GPT 分区，且无法读取任何 LUN 的原始 GPT 表。");
                    LogEvent("edl", "success", $"GPT 备份完成（原始表 {rawSaved} 个文件）-> {backupDir}");
                    return;
                }
                int saved = 0;
                int failed = 0;
                foreach (var part in gptParts)
                {
                    ctCheck();
                    LogEvent("edl", "info", $"备份 GPT 分区 {part.Name} (LUN {part.Lun}) ...");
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
                    throw new InvalidOperationException("GPT 分区备份全部失败。");
                if (failed > 0)
                    throw new InvalidOperationException($"GPT 备份未全部成功：成功 {saved}，失败 {failed}。");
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
                    throw new InvalidOperationException("分区表中未识别到基带指纹分区（modemst1/modemst2）。");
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
                    LogEvent("edl", "info", $"备份基带分区 {part.Name} ...");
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
                    throw new InvalidOperationException("基带指纹分区备份全部失败。");
                if (failed > 0)
                    throw new InvalidOperationException($"基带指纹备份未全部成功：成功 {saved}，失败 {failed}。");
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
                    throw new InvalidOperationException("分区表中未找到 frp 分区，无法强开 OEM。");
                LogEvent("edl", "info", "正在擦除 frp 分区（强开 OEM 解锁）...");
                var ok = await svc.ErasePartitionAsync(port, rwmode, frp, ct);
                if (!ok)
                    throw new InvalidOperationException("frp 擦除失败，OEM 解锁未完成。");
                LogEvent("edl", "success", "frp 已擦除，OEM 解锁完成");
            }, storage);
            return new { ok = true, operationId };
        }

        // ═══════════ 5. basic.enableDiagPort: force-enable the modem diagnostic port ═══════════
        private async Task<object> BasicEnableDiagPort(JsonElement args)
        {
            RequireConfirm(args, "BASIC-USB-CONFIG");
            var gateAcquired = false;
            await DeviceOperationGate.WaitAsync();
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
                    $"基带调试端口命令{(success ? "已执行（切换后请重插 USB）" : "存在失败")}:\n{sb}");
                return new { ok = success, @out = sb.ToString() };
            }
            finally
            {
                if (gateAcquired) DeviceOperationGate.Release();
            }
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
                LogEvent("edl", "warn", $"备份半成品回滚失败: {ex.Message}");
            }
        }
    }
}
