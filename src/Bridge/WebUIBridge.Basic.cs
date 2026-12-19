using System;
using System.Buffers.Binary;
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
using Payload_Dumper_C_.Core;
using VioletToolBox.Core;

namespace WpfApp1
{
    /// <summary>
    /// Basic flashing helpers and Ouga cloud payload extraction exposed to the WebUI.
    /// </summary>
    public partial class WebUIWindow
    {
        private readonly OperationCtsSlot _basicCts = new();
        private CancellationTokenSource? _basicCommandCts;

        // Slotless partitions: target partition names carry no _a/_b suffix during flashing.
        private static readonly HashSet<string> SlotlessPartitions = new(StringComparer.OrdinalIgnoreCase)
        {
            "userdata", "metadata", "misc", "frp", "bootloader", "cpu", "dsp", "abl", "aop",
            "xbl", "xbl_config", "tz", "hyp", "keymaster", "modem", "gpt", "sbl1", "devcfg",
            "rpm", "qcromfs", "sdi", "cmnlib", "cmnlib64", "pmic", "sec", "logo", "splash",
            "vbmeta", "vbmeta_system", "vbmeta_vendor", "cust", "recovery", "dtbo", "keystore", "super"
        };

        private static string? ReadOptionalText(string path) =>
            File.Exists(path) ? File.ReadAllText(path) : null;

        // ── Single ADB / Fastboot device (-s) ──
        // Serial picked on the device list; only used when several adb devices
        // are attached at the same time.
        private string? _selectedAdbSerial;

        private async Task<string> RequireSingleAdbSerialAsync()
        {
            var (_, out_, _) = await RunProcessAsync(_adbExe, "devices", timeoutSeconds: 15);
            var serials = ParseAdbSerials(out_);
            if (serials.Count == 0) throw new InvalidOperationException("未检测到 ADB 设备，请确认已连接并开启 USB 调试");
            var picked = AdbInvocation.Pick(_selectedAdbSerial, serials);
            if (picked is not null) return picked;
            throw new InvalidOperationException("检测到多台 ADB 设备，请在设备列表中选择要操作的一台");
        }

        /// <summary>
        /// Runs adb against one device. A null serial keeps the plain command line
        /// so callers that already resolved the target through
        /// <see cref="RequireSingleAdbSerialAsync"/> behave exactly as before.
        /// </summary>
        private Task<(int Code, string Out, string Err)> RunAdbAsync(
            string? serial, string arguments, int timeoutSeconds = 30, CancellationToken cancellationToken = default) =>
            RunProcessAsync(_adbExe, AdbInvocation.WithSerial(serial, arguments),
                timeoutSeconds: timeoutSeconds, cancellationToken: cancellationToken);

        /// <summary>
        /// Records the device the user picked on the list; an empty serial clears
        /// the selection and falls back to the single-device rule.
        /// </summary>
        private async Task<object> DeviceSelectImpl(JsonElement args)
        {
            var serial = Str(args, "serial").Trim();
            if (serial.Length == 0)
            {
                _selectedAdbSerial = null;
                return new { ok = true, serial = (string?)null };
            }
            var (_, out_, _) = await RunProcessAsync(_adbExe, "devices", timeoutSeconds: 15);
            var serials = ParseAdbSerials(out_);
            if (!serials.Contains(serial))
                return new { ok = false, error = "所选设备未连接，请刷新设备列表后重试" };
            _selectedAdbSerial = serial;
            return new { ok = true, serial = (string?)serial };
        }

        private async Task<string> RequireSingleFastbootSerialAsync()
        {
            var (_, out_, _) = await RunProcessAsync(FastbootExe, "devices", timeoutSeconds: 15);
            var serials = new List<string>();
            foreach (var line in out_.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var t = line.Trim();
                if (!t.EndsWith("fastboot", StringComparison.OrdinalIgnoreCase)) continue;
                serials.Add(t.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)[0]);
            }
            if (serials.Count == 0) throw new InvalidOperationException("未检测到 Fastboot 设备，请先进入 fastboot 模式");
            if (serials.Count > 1) throw new InvalidOperationException("检测到多台 Fastboot 设备，请只连接一台");
            return serials[0];
        }

        private static List<string> ParseAdbSerials(string adbOut)
        {
            var serials = new List<string>();
            foreach (var line in adbOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var t = line.Trim();
                if (t.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
                var parts = t.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[1] == "device") serials.Add(parts[0]);
            }
            return serials;
        }

        // Attempt root: direct adbd root, then su, then adb root; return the shell prefix.
        private async Task<string> AdbRootPrefixAsync(string serial)
        {
            var (idc, idout, _) = await RunAdbAsync(serial, $"shell id", timeoutSeconds: 10);
            if (idc == 0 && idout.Contains("uid=0", StringComparison.OrdinalIgnoreCase))
                return "shell";
            var (rc, rout, _) = await RunAdbAsync(serial, $"shell \"su -c 'echo violet_root_ok'\"", timeoutSeconds: 15);
            if (rc == 0 && rout.Contains("violet_root_ok", StringComparison.OrdinalIgnoreCase))
                return "shell su -c";
            var (dc, dout, _) = await RunAdbAsync(serial, $"root", timeoutSeconds: 15);
            var restarted = dout.Contains("restarting adbd", StringComparison.OrdinalIgnoreCase);
            if (dc == 0 && (restarted || dout.Contains("already running as root", StringComparison.OrdinalIgnoreCase)))
            {
                if (restarted) await Task.Delay(2000);
                var (vc, vout, _) = await RunAdbAsync(serial, $"shell id", timeoutSeconds: 10);
                if (vc == 0 && vout.Contains("uid=0", StringComparison.OrdinalIgnoreCase))
                    return "shell";
            }
            throw new InvalidOperationException("设备未获取 root 权限（su / adb root 均不可用）");
        }

        // ═══════════ 1. basic.adbExec: generic ADB shell (synchronous result) ═══════════
        private async Task<object> BasicAdbExec(JsonElement args)
        {
            var command = Str(args, "command");
            if (string.IsNullOrWhiteSpace(command)) throw new InvalidOperationException("缺少 command");
            GuardAdbShellCommand(command, args);
            var root = Bool(args, "root", false);
            var gateAcquired = false;
            CancellationTokenSource? commandCts = null;
            if (!await TryAcquireDeviceOperationGateAsync())
                return new { ok = false, reason = "busy", message = "有其它设备操作在进行，请等待当前操作完成后再试" };
            gateAcquired = true;
            try
            {
                if (!_basicCts.TryGetToken(out var slotToken))
                {
                    // Slot empty (previous task finished or a standalone call): fall back to a
                    // bounded standalone source instead of failing the command outright.
                    commandCts = new CancellationTokenSource(OperationCtsSlot.StandaloneCommandTimeout);
                }
                else
                {
                    commandCts = CancellationTokenSource.CreateLinkedTokenSource(slotToken);
                    commandCts.CancelAfter(OperationCtsSlot.StandaloneCommandTimeout);
                }
                lock (_longTaskCtsGate)
                {
                    _basicCommandCts = commandCts;
                }
                var serial = await RequireSingleAdbSerialAsync();
                LogEvent("basic", "info", $"adb({serial}): {command}");
                string adbArgs;
                if (root)
                {
                    var prefix = await AdbRootPrefixAsync(serial);
                    adbArgs = $"-s {serial} {prefix} \"{command}\"";
                }
                else
                    adbArgs = $"-s {serial} shell \"{command}\"";
                var (code, out_, err) = await RunProcessAsync(_adbExe, adbArgs, timeoutSeconds: 30, cancellationToken: commandCts.Token);
                var text = (out_ + "\n" + err).Trim();
                LogEvent("basic", code == 0 ? "success" : "error", string.IsNullOrEmpty(text) ? "(无输出)" : text);
                return new { ok = code == 0, @out = text };
            }
            finally
            {
                lock (_longTaskCtsGate)
                {
                    if (ReferenceEquals(_basicCommandCts, commandCts)) _basicCommandCts = null;
                }
                commandCts?.Dispose();
                if (gateAcquired) DeviceOperationGate.Release();
            }
        }

        // ═══════════ 2. basic.fixAdb: restart the ADB service ═══════════
        private async Task<object> BasicFixAdb()
        {
            var gateAcquired = false;
            if (!await TryAcquireDeviceOperationGateAsync())
                return new { ok = false, reason = "busy", message = "有其它设备操作在进行，请等待当前操作完成后再试" };
            gateAcquired = true;
            try
            {
                LogEvent("basic", "info", "正在重启 ADB 服务（kill-server → start-server）");
                var (_, ko, ke) = await RunProcessAsync(_adbExe, "kill-server", timeoutSeconds: 15);
                LogEvent("basic", "info", (ko + ke).Trim());
                var (_, so, se) = await RunProcessAsync(_adbExe, "start-server", timeoutSeconds: 15);
                LogEvent("basic", "info", (so + se).Trim());
                var (d1, dout, _) = await RunProcessAsync(_adbExe, "devices", timeoutSeconds: 15);
                LogEvent("basic", d1 == 0 ? "success" : "error", "ADB 服务已就绪:" + dout.Trim());

                // Rooted repair sequence: rebuild /data/local/tmp with 777 and the
                // shell_data_file SELinux context (upstream FixAdbButton_Click). Runs
                // only when root is available; without root the restart still counts as fixed.
                var repair = new StringBuilder();
                try
                {
                    var serial = await RequireSingleAdbSerialAsync();
                    var prefix = await AdbRootPrefixAsync(serial);
                    var repairs = new[]
                    {
                        "rm -rf /data/local/tmp/",
                        "rm -rf /data/local/Tmp/",
                        "mkdir -p /data/local/tmp/",
                        "chmod 777 /data/local/tmp/",
                        "chcon -R u:object_r:shell_data_file:s0 /data/local/tmp"
                    };
                    foreach (var c in repairs)
                    {
                        var (code, out_, err) = await RunAdbAsync(serial, $"{prefix} \"{c}\"", timeoutSeconds: 15);
                        repair.AppendLine($"> {c}: {(code == 0 ? "ok" : "fail")} {out_.Trim()}{err.Trim()}");
                        if (code != 0) LogEvent("basic", "warn", $"重建 /data/local/tmp 失败：{c}");
                    }
                    LogEvent("basic", "info", "root 下已重建 /data/local/tmp 权限与 SELinux 上下文");
                }
                catch (InvalidOperationException rootEx)
                {
                    LogEvent("basic", "warn", $"未获取 root，跳过 /data/local/tmp 重建（{rootEx.Message}）");
                    repair.AppendLine($"root 不可用，跳过 tmp 重建：{rootEx.Message}");
                }

                return new { ok = d1 == 0, @out = dout.Trim() + Environment.NewLine + repair.ToString() };
            }
            finally
            {
                if (gateAcquired) DeviceOperationGate.Release();
            }
        }

        // ═══════════ 3. basic.switchMtp: switch USB to MTP+ADB ═══════════
        private async Task<object> BasicSwitchMtp(JsonElement args)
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
                // Framework path first: svc usb setFunctions mtp; fall back to the
                // persistent setprop branch when svc is unavailable (upstream SwitchToMtpButton_Click).
                var (svcCode, svcOut, svcErr) = await RunAdbAsync(serial, $"shell \"svc usb setFunctions mtp\"", timeoutSeconds: 15);
                var sb = new StringBuilder();
                var svcOk = svcCode == 0 && string.IsNullOrEmpty((svcErr + svcOut).Trim());
                sb.AppendLine($"> svc usb setFunctions mtp: {(svcOk ? "ok" : "fallback")} {svcOut.Trim()}{svcErr.Trim()}");
                if (!svcOk)
                {
                    var (code, out_, err) = await RunAdbAsync(serial, $"{prefix} \"setprop persist.sys.usb.config mtp,adb\"", timeoutSeconds: 15);
                    sb.AppendLine($"> setprop persist.sys.usb.config mtp,adb: {(code == 0 ? "ok" : "fail")} {out_.Trim()}{err.Trim()}");
                    svcOk = code == 0;
                }
                var text = sb.ToString().Trim();
                LogEvent("basic", svcOk ? "success" : "error", "切换 MTP+ADB:" + (string.IsNullOrEmpty(text) ? "ok" : text));
                return new { ok = svcOk, @out = text };
            }
            finally
            {
                if (gateAcquired) DeviceOperationGate.Release();
            }
        }

        // ═══════════ 4. basic.stop: cancel the current basic long-running task ═══════════
        private object BasicStop()
        {
            CancellationTokenSource? commandCts;
            lock (_longTaskCtsGate)
            {
                commandCts = _basicCommandCts;
            }
            if (!_basicCts.HasActive && commandCts == null)
                return new { ok = false, error = "没有正在执行的基础任务" };
            _basicCts.CancelActive();
            // The command source is disposed in its finally block; a late stop may
            // race that disposal, which is expected and must not surface here.
            try { commandCts?.Cancel(); } catch (ObjectDisposedException) { }
            LogEvent("basic", "warn", "已发送停止信号");
            return new { ok = true, message = "已发送停止信号" };
        }

        // ═══════════ 5. basic.forceUsbSettings: force-enable Xiaomi USB security settings ═══════════
        private async Task<object> BasicForceUsbSettings(JsonElement args)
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
                    "settings put global development_settings_enabled 1",
                    "settings put global usb_mi_debug 0",
                    "setprop persist.sys.usb.config mtp,adb"
                };
                var sb = new StringBuilder();
                var failed = 0;
                foreach (var c in cmds)
                {
                    var (code, out_, err) = await RunAdbAsync(serial, $"{prefix} \"{c}\"", timeoutSeconds: 15);
                    if (code != 0) failed++;
                    sb.AppendLine($"> {c}: {(code == 0 ? "ok" : "fail")} {out_.Trim()}{err.Trim()}");
                }

                // Persist security properties and the securitycenter XML items (upstream
                // :6751-6766). Every command runs isolated and reports itself; a failure
                // never aborts the remaining items.
                var suWrap = prefix == "shell su -c";
                string WrapShell(string c) => suWrap ? c.Replace("\"", "\\\"") : c;
                var xmlFile = "/data/data/com.miui.securitycenter/shared_prefs/remote_provider_preferences.xml";
                var extraCmds = new[]
                {
                    "getprop persist.security.adbinput | grep -q '^1$' || setprop persist.security.adbinput 1; getprop persist.security.adbinput",
                    "getprop persist.fastboot.enable | grep -q '^1$' || setprop persist.fastboot.enable 1; getprop persist.fastboot.enable",
                    $"XML_FILE={xmlFile}; if [ -f \"\\$XML_FILE\" ]; then echo securitycenter_xml_found; else echo securitycenter_xml_missing; fi",
                    $"XML_FILE={xmlFile}; if grep -q security_adb_install_enable \"\\$XML_FILE\"; then sed -i \"/security_adb_install_enable/s/false/true/\" \"\\$XML_FILE\" && echo adb_install_enable_set; else sed -i \"3a \\\\    <boolean name=\\\"security_adb_install_enable\\\" value=\\\"true\\\" />\" \"\\$XML_FILE\" && echo adb_install_enable_inserted; fi",
                    $"XML_FILE={xmlFile}; if grep -q permcenter_install_intercept_enabled \"\\$XML_FILE\"; then sed -i \"/permcenter_install_intercept_enabled/s/true/false/\" \"\\$XML_FILE\" && echo install_intercept_disabled; else sed -i \"3a \\\\    <boolean name=\\\"permcenter_install_intercept_enabled\\\" value=\\\"false\\\" />\" \"\\$XML_FILE\" && echo install_intercept_inserted; fi",
                    $"grep security_adb_install_enable \"\\$XML_FILE\"; grep permcenter_install_intercept_enabled \"\\$XML_FILE\"",
                    "PROCESS_ID=$(pidof com.miui.securitycenter.remote); if [ -n \"\\$PROCESS_ID\" ]; then kill -9 \"\\$PROCESS_ID\" && echo securitycenter_remote_killed; else echo securitycenter_remote_not_running; fi"
                };
                foreach (var c in extraCmds)
                {
                    var (code, out_, err) = await RunAdbAsync(serial, $"{prefix} \"{WrapShell(c)}\"", timeoutSeconds: 15);
                    if (code != 0) failed++;
                    sb.AppendLine($"> {c}: {(code == 0 ? "ok" : "fail")} {out_.Trim()}{err.Trim()}");
                }
                var success = failed == 0;
                LogEvent("basic", success ? "success" : "error",
                    $"小米 USB 安全设置命令{(success ?"已执行" : "存在失败")}:\n{sb}");
                return new { ok = success, @out = sb.ToString() };
            }
            finally
            {
                if (gateAcquired) DeviceOperationGate.Release();
            }
        }

        // ═══════════ 5. basic.readDdr: read DDR version (OnePlus and similar) ═══════════
        private async Task<object> BasicReadDdr()
        {
            var cts = new CancellationTokenSource();
            _basicCts.Replace(cts);
            var gateAcquired = false;
            try
            {
                if (!_basicCts.TryGetToken(out var ct))
                    throw new InvalidOperationException("任务已结束或已取消，请重试");
                await DeviceOperationGate.WaitAsync(ct);
                gateAcquired = true;
                ct.ThrowIfCancellationRequested();
                var serial = await RequireSingleAdbSerialAsync();
                var prefix = await AdbRootPrefixAsync(serial);
                var probes = new[]
                {
                    "getprop ro.boot.ddr_info",
                    "getprop ro.boot.ddr_type",
                    "cat /proc/device-tree/ddr_info 2>/dev/null",
                    "ls -l /sys/kernel/debug/ddr* 2>/dev/null",
                    "dmesg | grep -iE 'ddr|lpddr' | tail -n 5"
                };
                var sb = new StringBuilder();
                foreach (var p in probes)
                {
                    ct.ThrowIfCancellationRequested();
                    var (_, out_, _) = await RunAdbAsync(serial, $"{prefix} \"{p}\"", timeoutSeconds: 15, cancellationToken: ct);
                    var line = out_.Trim();
                    if (!string.IsNullOrEmpty(line)) sb.AppendLine($"{p}: {line}");
                }
                var result = sb.ToString().Trim();
                LogEvent("basic", string.IsNullOrEmpty(result) ? "warn" : "success",
                    string.IsNullOrEmpty(result) ? "未探测到 DDR 信息（设备可能不支持该读取方式）" : result);
                return new { ok = true, @out = result };
            }
            finally
            {
                if (gateAcquired) DeviceOperationGate.Release();
                _basicCts.Clear(cts);
            }
        }

        // ═══════════ 6. basic.readPartition: read back a partition via ADB root (dd → pull) ═══════════
        private async Task<object> BasicReadPartition(JsonElement args)
        {
            var partition = Str(args, "partition");
            var destDir = Str(args, "destDir");
            if (string.IsNullOrWhiteSpace(partition)) throw new InvalidOperationException("缺少 partition");
            partition = NormalizePartition(partition);
            if (string.IsNullOrWhiteSpace(destDir)) throw new InvalidOperationException("缺少 destDir");
            destDir = SafePath.ValidateUserOutputDirectory(destDir, "destDir");
            var outputPath = SafePath.ValidateNewOutputFile(Path.Combine(destDir, partition + ".img"));

            // Fail fast before the asynchronous task is detached: without root the
            // dd read can never work, and returning ok=true would look like success.
            var preflightSerial = await RequireSingleAdbSerialAsync();
            await AdbRootPrefixAsync(preflightSerial);

            var cts = new CancellationTokenSource();
            _basicCts.Replace(cts);
            if (!_basicCts.TryGetToken(out var ct))
                throw new InvalidOperationException("任务通道已关闭，请重试");
            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                ct.ThrowIfCancellationRequested();
                var gateAcquired = false;
                try
                {
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;
                    Directory.CreateDirectory(destDir);
                    var serial = await RequireSingleAdbSerialAsync();
                    var prefix = await AdbRootPrefixAsync(serial);
                    var safeName = Regex.Replace(partition, @"[^A-Za-z0-9_\-]", "_");
                    var remote = $"/sdcard/violet_part_{safeName}.img";
                    try
                    {
                        LogEvent("basic", "info", $"定位分区 {partition} 块设备");
                        var (_, lout, _) = await RunAdbAsync(serial, $"{prefix} \"ls -l /dev/block/by-name/{partition} 2>/dev/null || ls -l /dev/block/bootdevice/by-name/{partition}\"", cancellationToken: ct, timeoutSeconds: 15);
                        var dev = Regex.Match(lout, @"(/dev/block/\S+)\s*$", RegexOptions.Multiline).Groups[1].Value.Trim();
                        if (string.IsNullOrEmpty(dev)) throw new InvalidOperationException($"未找到分区 {partition} 的块设备");
                        if (!BridgePathPolicy.IsSafeDevicePath(dev))
                            throw new InvalidOperationException($"块设备路径非法，已拒绝: {dev}");
                        LogEvent("basic", "info", $"块设备: {dev}，开始 dd 回读");
                        var (dc, dout, de) = await RunAdbAsync(serial, $"{prefix} \"dd if={dev} of={remote} bs=4M\"", cancellationToken: ct, timeoutSeconds: 0);
                        if (dc != 0) throw new InvalidOperationException("dd 回读失败:" + (dout + de).Trim());
                        LogEvent("basic", "info", $"拉取到本地 {destDir}");
                        var (pc, pout, pe) = await RunAdbAsync(serial, $"pull \"{remote}\" \"{outputPath}\"", cancellationToken: ct, timeoutSeconds: 0);
                        if (pc != 0) throw new InvalidOperationException("pull 失败:" + (pout + pe).Trim());
                        if (!File.Exists(outputPath) || new FileInfo(outputPath).Length == 0)
                            throw new InvalidOperationException("回读镜像为空或未产出，提取失败");
                        LogEvent("basic", "success", $"分区 {partition} 已回读 -> {outputPath}");
                        PushEventSafe("basic.done", new { ok = true, subOperation = "read-partition", partition, path = outputPath });
                    }
                    finally
                    {
                        try
                        {
                            await RunAdbAsync(serial, $"shell rm -f {remote}", cancellationToken: ct, timeoutSeconds: 15);
                        }
                        catch (Exception cleanupEx)
                        {
                            LogEvent("basic", "warn", $"设备临时镜像清理失败: {cleanupEx.Message}");
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    LogEvent("basic", "warn", "回读已取消");
                    PushEventSafe("basic.done", new { ok = false, subOperation = "read-partition", error = "已取消" });
                }
                catch (Exception ex)
                {
                    LogEvent("basic", "error", "回读失败:" + ex);
                    PushEventSafe("basic.done", new { ok = false, subOperation = "read-partition", error = BridgeErrorText.Sanitize(ex.Message) });
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    _basicCts.Clear(cts);
                }
            }, ct);
            return new { ok = true };
        }

        // ═══════════ 7. basic.backupGpt: back up GPT (prefer the gpt partition; fall back to primary GPT plus trailing backup GPT) ═══════════
        private async Task<object> BasicBackupGpt(JsonElement args)
        {
            var destDir = Str(args, "destDir");
            if (string.IsNullOrWhiteSpace(destDir)) throw new InvalidOperationException("缺少 destDir");
            destDir = SafePath.ValidateUserOutputDirectory(destDir, "destDir");
            var gptPath = SafePath.ValidateNewOutputFile(Path.Combine(destDir, "gpt.bin"));
            var gptBackupPath = SafePath.ValidateNewOutputFile(Path.Combine(destDir, "gpt_backup.bin"));

            // Same fail-fast rule as basic.readPartition: no root means the dd copy
            // cannot succeed, so reject synchronously instead of acking a doomed task.
            var preflightSerial = await RequireSingleAdbSerialAsync();
            await AdbRootPrefixAsync(preflightSerial);

            var cts = new CancellationTokenSource();
            _basicCts.Replace(cts);
            if (!_basicCts.TryGetToken(out var ct))
                throw new InvalidOperationException("任务通道已关闭，请重试");
            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                ct.ThrowIfCancellationRequested();
                var gateAcquired = false;
                string serial = "";
                try
                {
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;
                    Directory.CreateDirectory(destDir);
                    serial = await RequireSingleAdbSerialAsync();
                    var prefix = await AdbRootPrefixAsync(serial);
                    var remote = "/sdcard/violet_gpt.bin";
                    LogEvent("basic", "info", "定位 GPT 分区");
                    var (_, gout, _) = await RunAdbAsync(serial, $"{prefix} \"ls -l /dev/block/by-name/gpt 2>/dev/null || ls -l /dev/block/bootdevice/by-name/gpt 2>/dev/null\"", cancellationToken: ct, timeoutSeconds: 15);
                    var gptDev = Regex.Match(gout, @"(/dev/block/\S+)\s*$", RegexOptions.Multiline).Groups[1].Value.Trim();
                    if (!string.IsNullOrEmpty(gptDev) && !BridgePathPolicy.IsSafeDevicePath(gptDev))
                        throw new InvalidOperationException($"块设备路径非法，已拒绝: {gptDev}");
                    if (!string.IsNullOrEmpty(gptDev))
                    {
                        LogEvent("basic", "info", "正在备份 GPT 分区");
                        var (dc, dout, de) = await RunAdbAsync(serial, $"{prefix} \"dd if={gptDev} of={remote} bs=4M\"", cancellationToken: ct, timeoutSeconds: 0);
                        if (dc != 0) throw new InvalidOperationException("GPT 备份失败:" + (dout + de).Trim());
                        var (pc, pout, pe) = await RunAdbAsync(serial, $"pull \"{remote}\" \"{gptPath}\"", cancellationToken: ct, timeoutSeconds: 0);
                        if (pc != 0) throw new InvalidOperationException("pull 失败:" + (pout + pe).Trim());
                        if (!File.Exists(gptPath) || new FileInfo(gptPath).Length == 0)
                            throw new InvalidOperationException("GPT 备份为空或未产出，备份失败");
                        LogEvent("basic", "success", $"GPT 已备份 -> {gptPath}");
                        PushEventSafe("basic.done", new { ok = true, subOperation = "backup-gpt", path = gptPath });
                    }
                    else
                    {
                        // Fallback: locate the primary block device (UFS sda / eMMC mmcblk0) and
                        // read the primary GPT (LBA0..33) plus the backup GPT (last 33 sectors).
                        var candidates = new[] { "/dev/block/sda", "/dev/block/mmcblk0", "/dev/block/mmcblk1" };
                        string? diskDev = null;
                        long diskBytes = 0;
                        foreach (var candidate in candidates)
                        {
                            var (qc, qout, qerr) = await RunProcessAsync(_adbExe,
                                $"-s {serial} {prefix} \"blockdev --getsize64 {candidate} 2>/dev/null\"",
                                cancellationToken: ct, timeoutSeconds: 15);
                            if (qc == 0 && long.TryParse(qout.Trim(), out var parsed) && parsed > 0)
                            {
                                diskDev = candidate;
                                diskBytes = parsed;
                                break;
                            }
                            LogEvent("basic", "info", $"GPT 回退探测 {candidate} 失败: {(qout + qerr).Trim()}");
                        }
                        if (diskDev == null)
                            throw new InvalidOperationException("未能定位主块设备（sda/mmcblk0/mmcblk1），拒绝生成不完整的 GPT 备份");

                        LogEvent("basic", "warn", $"未找到 gpt 分区，回退为读取主块设备 {diskDev} 的主 GPT + 末尾备份 GPT");
                        var (ssc, ssout, sserr) = await RunAdbAsync(serial, $"{prefix} \"blockdev --getss {diskDev}\"", cancellationToken: ct, timeoutSeconds: 15);
                        var sectorSize = ssc == 0 && int.TryParse(ssout.Trim(), out var parsedSectorSize) && parsedSectorSize > 0
                            ? parsedSectorSize
                            : 512;
                        if (diskBytes < (long)sectorSize * 34)
                            throw new InvalidOperationException("磁盘容量不足 34 个扇区，无法备份 GPT");
                        var totalSectors = diskBytes / sectorSize;
                        if (totalSectors < 34)
                            throw new InvalidOperationException("磁盘扇区数不足，无法备份 GPT");
                        var backupStart = totalSectors - 33;
                        var (pc, pout, pe) = await RunProcessAsync(_adbExe,
                            $"-s {serial} {prefix} \"dd if={diskDev} of=/sdcard/violet_gpt_primary.bin bs={sectorSize} count=34\"", cancellationToken: ct, timeoutSeconds: 0);
                        if (pc != 0) throw new InvalidOperationException("备份主 GPT 失败:" + (pout + pe).Trim());
                        var (bc, bout, berr) = await RunProcessAsync(_adbExe,
                            $"-s {serial} {prefix} \"dd if={diskDev} of=/sdcard/violet_gpt_backup.bin bs={sectorSize} skip={backupStart} count=33\"", cancellationToken: ct, timeoutSeconds: 0);
                        if (bc != 0) throw new InvalidOperationException("备份 GPT 备份表失败:" + (bout + berr).Trim());
                        var (p1, o1, e1) = await RunAdbAsync(serial, $"pull /sdcard/violet_gpt_primary.bin \"{gptPath}\"", cancellationToken: ct, timeoutSeconds: 0);
                        var (p2, o2, e2) = await RunAdbAsync(serial, $"pull /sdcard/violet_gpt_backup.bin \"{gptBackupPath}\"", cancellationToken: ct, timeoutSeconds: 0);
                        if (p1 != 0 || p2 != 0)
                            throw new InvalidOperationException($"GPT 备份拉取失败: {(o1 + e1 + o2 + e2).Trim()}");
                        try
                        {
                            ValidateBasicGptBackup(gptPath, gptBackupPath, sectorSize);
                        }
                        catch
                        {
                            try { File.Delete(gptPath); } catch { }
                            try { File.Delete(gptBackupPath); } catch { }
                            throw;
                        }
                        LogEvent("basic", "success", $"GPT 主表+备份表已备份 -> {gptPath} / {gptBackupPath}");
                        PushEventSafe("basic.done", new { ok = true, subOperation = "backup-gpt", path = gptPath, backupPath = gptBackupPath });
                    }
                }
                catch (OperationCanceledException)
                {
                    LogEvent("basic", "warn", "备份已取消");
                    PushEventSafe("basic.done", new { ok = false, subOperation = "backup-gpt", error = "已取消" });
                }
                catch (Exception ex)
                {
                    LogEvent("basic", "error", "备份失败:" + ex);
                    PushEventSafe("basic.done", new { ok = false, subOperation = "backup-gpt", error = BridgeErrorText.Sanitize(ex.Message) });
                }
                finally
                {
                    if (!string.IsNullOrEmpty(serial))
                    {
                        try
                        {
                            await RunProcessAsync(_adbExe,
                                $"-s {serial} shell rm -f /sdcard/violet_gpt.bin /sdcard/violet_gpt_primary.bin /sdcard/violet_gpt_backup.bin",
                                timeoutSeconds: 15, cancellationToken: CancellationToken.None);
                        }
                        catch (Exception cleanupEx)
                        {
                            LogEvent("basic", "warn", $"设备临时 GPT 文件清理失败: {cleanupEx.Message}");
                        }
                    }
                    if (gateAcquired) DeviceOperationGate.Release();
                    _basicCts.Clear(cts);
                }
            }, ct);
            return new { ok = true };
        }

        // Validates the fallback GPT copy before it is reported as a backup. The
        // emulator/loop images used in acceptance have no GPT at LBA0..33; copying
        // 34 sectors would otherwise "succeed" with a boot sector, so the primary
        // and backup headers and both entry arrays must pass the same CRC checks
        // used by the visual-flash GPT reader.
        private static void ValidateBasicGptBackup(string primaryPath, string backupPath, int sectorSize)
        {
            var primary = File.ReadAllBytes(primaryPath);
            var headerOffset = sectorSize;
            if (sectorSize <= 0 || primary.Length < headerOffset + 92 ||
                Encoding.ASCII.GetString(primary, headerOffset, 8) != "EFI PART")
                throw new InvalidDataException("主 GPT Header 签名无效，设备可能没有 GPT 分区表");

            var entryLba = BinaryPrimitives.ReadUInt64LittleEndian(primary.AsSpan(headerOffset + 72, 8));
            var entryCount = BinaryPrimitives.ReadUInt32LittleEndian(primary.AsSpan(headerOffset + 80, 4));
            var entrySize = BinaryPrimitives.ReadUInt32LittleEndian(primary.AsSpan(headerOffset + 84, 4));
            VfValidateGptHeaderAndEntries(
                primary,
                checked((int)(entryLba * (ulong)sectorSize)),
                sectorSize,
                entryCount,
                entrySize);

            var backup = File.ReadAllBytes(backupPath);
            var backupHeaderOffset = 32 * sectorSize;
            if (backup.Length < backupHeaderOffset + 92 ||
                Encoding.ASCII.GetString(backup, backupHeaderOffset, 8) != "EFI PART")
                throw new InvalidDataException("备份 GPT Header 签名无效");
            VfValidateGptHeaderAndEntries(
                backup,
                0,
                sectorSize,
                entryCount,
                entrySize,
                backupHeaderOffset);
        }

        // ═══════════ 8. basic.xiaomiFlash: official Xiaomi fastboot flash (per-partition fastboot + optional data wipe/relock) ═══════════
        private object BasicXiaomiFlash(JsonElement args)
        {
            var dir = Str(args, "dir");
            var clearData = Bool(args, "clearData", false);
            var lockBl = Bool(args, "lockBl", false);
            var expectedProduct = Str(args, "expectedProduct", "").Trim();
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) throw new InvalidOperationException("刷机包目录不存在");
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("刷机包目录是符号链接或重解析点，已拒绝刷写");
            if (string.IsNullOrWhiteSpace(expectedProduct))
                throw new InvalidOperationException("必须填写期望机型代号：不允许在未绑定机型的情况下整包刷写");
            if (!Regex.IsMatch(expectedProduct, @"^[A-Za-z0-9_\-]{1,64}$"))
                throw new InvalidOperationException("期望机型代号包含非法字符");
            // Confirm word combines the base token with optional WIPE-DATA (data wipe),
            // BL-LOCK (relock) and SKIP-ARB-CHECK (explicit anti-rollback override). The
            // parser rejects a missing base token or a wipe/relock/override that does not
            // match the requested flags.
            var skipArbCheck = false;
            WebUIWindow.ValidateXiaomiFlashConfirm(Str(args, "confirm", ""), clearData, lockBl, out skipArbCheck);
            var cts = new CancellationTokenSource();
            _basicCts.Replace(cts);
            if (!_basicCts.TryGetToken(out var ct))
                throw new InvalidOperationException("任务通道已关闭，请重试");
            var basicTail = DoneEventContract.Tail(DoneEventContract.OperationBasic);
            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                ct.ThrowIfCancellationRequested();
                var gateAcquired = false;
                try
                {
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;
                    var serial = await RequireSingleFastbootSerialAsync();
                    var optionalFailures = 0;
                    VerifyPackageIntegrity(dir);
                    LogEvent("basic", "success", $"已连接设备 {serial}（fastboot）");
                    var prodOut = await ReadFastbootGetvarAsync(serial, "product", CancellationToken.None);
                    var product = Regex.Match(prodOut, @"product:\s*(\S+)", RegexOptions.IgnoreCase).Groups[1].Value;
                    LogEvent("basic", "info", $"设备 product={product}");
                    if (string.IsNullOrWhiteSpace(product) ||
                        !product.Equals(expectedProduct, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(
                            $"机型校验失败：设备为 {(string.IsNullOrWhiteSpace(product) ?"(未知)" : product)}，期望 {expectedProduct}，已拒绝刷写");
                    }
                    var slotOut = await ReadFastbootGetvarAsync(serial, "current-slot", CancellationToken.None);
                    var slot = Regex.Match(slotOut, @"current-slot:\s*([ab])", RegexOptions.IgnoreCase).Groups[1].Value.ToLowerInvariant();
                    // Fail-closed bootloader state: only an explicit unlocked: yes passes; a failed
                    // getvar, an empty/unknown response, or any other state rejects before any flash.
                    var (ulCode, ulOut, ulErr) = await RunProcessAsync(FastbootExe, $"-s {serial} getvar unlocked", cancellationToken: ct);
                    VerifyFastbootUnlocked(ulCode == 0, (ulOut + "\n" + ulErr).Trim());
                    var imagesDir = Directory.Exists(Path.Combine(dir, "images")) ? Path.Combine(dir, "images") : dir;
                    if ((File.GetAttributes(imagesDir) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("镜像目录是符号链接或重解析点，已拒绝刷写");
                    var imgs = Directory.GetFiles(imagesDir, "*.img").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                    if (imgs.Count == 0) throw new InvalidOperationException("未在目录中找到 *.img 镜像（检查 images/ 子目录）");
                    var imageRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(imagesDir)) + Path.DirectorySeparatorChar;
                    foreach (var img in imgs)
                    {
                        var fullImagePath = Path.GetFullPath(img);
                        if (!fullImagePath.StartsWith(imageRoot, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException($"镜像不在刷机包目录内，已拒绝刷写: {img}");
                        var imageInfo = new FileInfo(fullImagePath);
                        if (imageInfo.Length <= 0)
                            throw new InvalidOperationException($"镜像为空文件，已拒绝刷写: {Path.GetFileName(img)}");
                        if (imageInfo.LinkTarget != null)
                            throw new InvalidOperationException($"镜像是指向其他位置的链接文件，已拒绝刷写: {Path.GetFileName(img)}");
                    }

                    var packageImages = imgs
                        .Select(i => (Name: NormalizePartition(Path.GetFileNameWithoutExtension(i)),
                                      ImageSize: (ulong)new FileInfo(i).Length))
                        .ToList();
                    var targetNames = packageImages.Select(p => p.Name).ToList();

                    // Anti-rollback gate (Xiaomi fastboot path). The package anti index is read
                    // from the official flash-all.bat / android-info.txt; the device index comes
                    // from `getvar anti`. A boot-chain package without package metadata proceeds
                    // only under the explicit SKIP-ARB-CHECK strong confirmation, recorded below.
                    var packageAnti = ParseXiaomiPackageAntiIndex(
                        ReadOptionalText(Path.Combine(dir, "flash-all.bat")),
                        ReadOptionalText(Path.Combine(dir, "android-info.txt")),
                        ReadOptionalText(Path.Combine(imagesDir, "flash-all.bat")),
                        ReadOptionalText(Path.Combine(imagesDir, "android-info.txt")));
                    var (antiCode, antiOut, antiErr) = await RunProcessAsync(FastbootExe, $"-s {serial} getvar anti", cancellationToken: ct);
                    var antiMatch = Regex.Match((antiOut + "\n" + antiErr).Trim(), @"anti:\s*(\d+)", RegexOptions.IgnoreCase);
                    int? deviceAnti = antiMatch.Success && int.TryParse(antiMatch.Groups[1].Value, out var parsedAnti) ? parsedAnti : null;
                    VerifyXiaomiAntiRollback(targetNames, antiCode == 0, deviceAnti, packageAnti, skipArbCheck, out var arbOverrideApplied);
                    if (arbOverrideApplied)
                        LogEvent("basic", "warn", "已按 SKIP-ARB-CHECK 强确认跳过 anti 版本核对（人工担责，审计留痕）");

                    // Whole-ROM policy: evaluate against reported device capacities. The protected
                    // skip list is applied in every branch, so never-write partitions are removed
                    // before any flash even when the device reports no sizes.
                    var capacities = await ReadFastbootCapacitiesAsync(serial, targetNames, ct);
                    var romPolicy = WholeRomPolicy.Evaluate(packageImages, capacities);
                    IReadOnlyList<string> skippedRomPartitions = Array.Empty<string>();
                    skippedRomPartitions = romPolicy.SkippedPartitions;
                    if (skippedRomPartitions.Count > 0)
                    {
                        LogEvent("basic", "warn", $"整包策略跳过受保护分区: {string.Join(", ", skippedRomPartitions)}");
                        imgs = imgs
                            .Where(i => !skippedRomPartitions.Contains(
                                NormalizePartition(Path.GetFileNameWithoutExtension(i)), StringComparer.OrdinalIgnoreCase))
                            .ToList();
                        if (imgs.Count == 0)
                            throw new InvalidOperationException("整包策略跳过全部分区，未执行刷写");
                    }

                    if (capacities.Count == 0)
                    {
                        // Fail-closed: no reported sizes means image sizes cannot be verified.
                        // Boot-chain targets are rejected outright; any protected partition leaked
                        // past the skip filter is rejected too. A data-only remainder proceeds only
                        // under an explicit waiver whose scope is logged below, never silently continued.
                        var remainingNames = imgs.Select(i => NormalizePartition(Path.GetFileNameWithoutExtension(i))).ToList();
                        ValidateOugaCapacityTable(remainingNames, capacities);
                        LogEvent("basic", "warn",
                            $"设备未报告分区容量；以下纯数据分区按豁免放行（未做镜像大小校验）: {string.Join(", ", remainingNames)}");
                    }
                    else
                    {
                        if (romPolicy.Blocked)
                            throw new InvalidOperationException(romPolicy.RejectReason ?? "整包策略拒绝刷写");
                    }
                    LogEvent("basic", "info", $"发现 {imgs.Count} 个镜像，开始刷写（槽位: {(string.IsNullOrEmpty(slot) ?"auto" : slot)}）...");
                    var idx = 0;
                    foreach (var img in imgs)
                    {
                        ct.ThrowIfCancellationRequested();
                        idx++;
                        var raw = Path.GetFileNameWithoutExtension(img);
                        var slotMatch = Regex.Match(raw, @"_(?<slot>[ab])$", RegexOptions.IgnoreCase);
                        var baseName = NormalizePartition(slotMatch.Success ? raw[..slotMatch.Index] : raw);
                        if (!clearData && (baseName.Equals("userdata", StringComparison.OrdinalIgnoreCase) ||
                                           baseName.Equals("metadata", StringComparison.OrdinalIgnoreCase) ||
                                           baseName.Equals("frp", StringComparison.OrdinalIgnoreCase)))
                        {
                            LogEvent("basic", "warn", $"保留数据模式：跳过 {Path.GetFileName(img)}");
                            continue;
                        }
                        var explicitSlot = slotMatch.Success ? slotMatch.Groups["slot"].Value.ToLowerInvariant() : null;
                        var target = baseName;
                        if (!SlotlessPartitions.Contains(baseName))
                        {
                            if (explicitSlot != null)
                                target = $"{baseName}_{explicitSlot}";
                            else if (!string.IsNullOrEmpty(slot))
                                target = $"{baseName}_{slot}";
                        }
                        LogEvent("basic", "info", $"[{idx}/{imgs.Count}] flash {target} <- {Path.GetFileName(img)}");
                        var (fc, fout, ferr) = await RunProcessAsync(FastbootExe, $"-s {serial} flash \"{target}\" \"{img}\"", cancellationToken: ct);
                        var text = (fout + ferr).Trim();
                        if (fc != 0 || Regex.IsMatch(text, @"FAIL|error", RegexOptions.IgnoreCase))
                            throw new InvalidOperationException($"刷写 {target} 失败: {text}");
                    }
                    if (clearData)
                    {
                        LogEvent("basic", "warn", "清除数据（erase userdata/metadata/frp）");
                        foreach (var p in new[] { "userdata", "metadata", "frp" })
                        {
                            ct.ThrowIfCancellationRequested();
                            var (ec, eout, eerr) = await RunProcessAsync(FastbootExe, $"-s {serial} erase {p}", cancellationToken: ct);
                            if (ec != 0 || Regex.IsMatch(eout + eerr, @"FAIL|error", RegexOptions.IgnoreCase))
                            {
                                optionalFailures++;
                                LogEvent("basic", "warn", $"erase {p} 失败，已跳过");
                            }
                        }
                    }
                    if (lockBl)
                    {
                        LogEvent("basic", "warn", "回锁 Bootloader");
                        var (lc, lout, lerr) = await RunProcessAsync(FastbootExe, $"-s {serial} flashing lock", cancellationToken: ct);
                        if (lc != 0 || Regex.IsMatch(lout + lerr, @"FAIL|error", RegexOptions.IgnoreCase))
                        {
                            optionalFailures++;
                            LogEvent("basic", "error", "回锁失败:" + (lout + lerr).Trim());
                        }
                    }
                    LogEvent("basic", "info", "重启设备");
                    var (rc, rout, rerr) = await RunProcessAsync(FastbootExe, $"-s {serial} reboot", cancellationToken: ct);
                    if (rc != 0 || Regex.IsMatch(rout + rerr, @"FAIL|error", RegexOptions.IgnoreCase))
                    {
                        optionalFailures++;
                        LogEvent("basic", "warn", "重启命令失败:" + (rout + rerr).Trim());
                    }
                    if (optionalFailures == 0)
                    {
                        LogEvent("basic", "success", "小米官方线刷完成");
                        PushEventSafe("basic.done", new { ok = true, operation = basicTail.Operation, subOperation = "xiaomi-flash", epoch = basicTail.Epoch, skipped = skippedRomPartitions.ToArray() });
                    }
                    else
                    {
                        LogEvent("basic", "warn", $"小米官方线刷完成，但有 {optionalFailures} 个附加步骤失败");
                        PushEventSafe("basic.done", new
                        {
                            ok = false,
                            operation = basicTail.Operation,
                            subOperation = "xiaomi-flash",
                            epoch = basicTail.Epoch,
                            error = $"有 {optionalFailures} 个附加步骤失败",
                            skipped = skippedRomPartitions.ToArray()
                        });
                    }
                }
                catch (OperationCanceledException)
                {
                    LogEvent("basic", "warn", "线刷已取消");
                    PushEventSafe("basic.done", new { ok = false, operation = basicTail.Operation, subOperation = "xiaomi-flash", epoch = basicTail.Epoch, error = "线刷已取消" });
                }
                catch (Exception ex)
                {
                    LogEvent("basic", "error", "线刷失败:" + ex);
                    PushEventSafe("basic.done", new { ok = false, operation = basicTail.Operation, subOperation = "xiaomi-flash", epoch = basicTail.Epoch, error = BridgeErrorText.Sanitize(ex.Message) });
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    _basicCts.Clear(cts);
                }
            }, ct);
            // Synchronous ack only: final success/failure is delivered via basic.done.
            return new { ok = true, started = true, pending = true, operation = "xiaomi-flash" };
        }

        // ═══════════ 9. ouga.extractPartition: Ouga cloud payload extraction (download payload → unpack) ═══════════
        private object OugaExtractPartitionImpl(JsonElement args)
        {
            var source = Str(args, "source");
            var outDir = Str(args, "outDir", OugaImagesDir);
            var scheme = Str(args, "scheme", "all");
            var expectedSha256 = Str(args, "sha256").Trim();
            if (string.IsNullOrWhiteSpace(source)) throw new InvalidOperationException("缺少 source（全量包链接或本地路径）");
            if (!string.IsNullOrWhiteSpace(expectedSha256) &&
                !Regex.IsMatch(expectedSha256, "^[0-9a-fA-F]{64}$"))
                throw new InvalidOperationException("sha256 必须为 64 位十六进制哈希");
            if (args.TryGetProperty("outDir", out _))
                outDir = SafePath.ValidateUserOutputDirectory(outDir, "outDir");
            var cts = RegisterLongTaskCts(ref _ougaCts);
            var ct = cts.Token;
            var operationId = NextLongOperationId();
            var ougaTail = DoneEventContract.Tail(DoneEventContract.OperationOuga);
            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                string local;
                string? tempDownload = null;
                string? hashWarning = null;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    Directory.CreateDirectory(outDir);
                    if (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        LogEvent("ouga", "info", $"下载全量包: {source}");
                        tempDownload = Path.Combine(Path.GetTempPath(), "violet_extract_" + Guid.NewGuid().ToString("N")[..8]);
                        Directory.CreateDirectory(tempDownload);
                        var rawName = Path.GetFileName(new Uri(source).AbsolutePath);
                        if (string.IsNullOrWhiteSpace(rawName) || !rawName.Contains('.')) rawName = "payload.bin";
                        var name = SafePath.GetSafeFileName(rawName);
                        local = Path.Combine(tempDownload, name);
                        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
                        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromHours(2) };
                        client.DefaultRequestHeaders.UserAgent.ParseAdd("VioletToolBox/3.2");
                        await DownloadOugaFileAsync(client, source, local, ct);
                        LogEvent("ouga", "success", $"下载完成: {Path.GetFileName(local)} ({new FileInfo(local).Length / 1048576.0:F1} MiB)");
                    }
                    else
                    {
                        local = BridgePathPolicy.EnsureRegularFile(source, "source");
                    }

                    if (!string.IsNullOrWhiteSpace(expectedSha256))
                    {
                        var actualHash = ComputeSha256(local);
                        if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException($"包体 SHA-256 校验失败：期望 {expectedSha256}，实际 {actualHash}");
                        LogEvent("ouga", "success", "包体 SHA-256 校验通过");
                    }
                    else
                    {
                        hashWarning = "未提供 sha256，包体未做完整性校验，请确认下载来源可信";
                        LogEvent("ouga", "warn", hashWarning);
                    }

                    LogEvent("ouga", "info", $"解析 payload: {Path.GetFileName(local)}");
                    await using IRandomAccessReader sourceReader = await PayloadProcessing.OpenSourceAsync(local, ct);
                    var (reader, _) = await PayloadProcessing.OpenPayloadReaderAsync(sourceReader, ct,
                        log: m => LogEvent("ouga", "info", m), extractProgress: null, eagerExtract: false);
                    await using (reader)
                    {
                        var ctx = await PayloadProcessing.ReadManifestAsync(reader, ct);
                        var parts = PayloadProcessing.GetPartitions(ctx);
                        var set = ResolveOugaExtractSet(scheme, parts.Select(p => p.Name));
                        LogEvent("ouga", "info", $"共 {parts.Count} 个分区，按方案 '{scheme}' 提取 {set.Count} 个到 {outDir}");
                        var progress = new Progress<(long done, long total)>(t =>
                            PushEventSafe("progress", new
                            {
                                percent = t.total > 0 ? Math.Min(100, t.done * 100.0 / t.total) : 0.0,
                                speed = "",
                                operationId
                            }));
                        await PayloadProcessing.ExtractPartitionsAsync(ctx, set, outDir, 4,
                            m => LogEvent("ouga", "info", m), progress, ct);
                    }
                    LogEvent("ouga", "success", $"提取完成 -> {outDir}");
                    PushEventSafe("ouga.done", new { ok = true, imagesDir = outDir, operationId, operation = ougaTail.Operation, epoch = ougaTail.Epoch, warning = hashWarning });
                }
                catch (OperationCanceledException)
                {
                    LogEvent("ouga", "warn", "提取已取消");
                    PushEventSafe("ouga.done", new { ok = false, error = "已取消", operationId, operation = ougaTail.Operation, epoch = ougaTail.Epoch });
                }
                catch (Exception ex)
                {
                    LogEvent("ouga", "error", "提取失败:" + ex);
                    PushEventSafe("ouga.done", new { ok = false, error = BridgeErrorText.Sanitize(ex.Message), operationId, operation = ougaTail.Operation, epoch = ougaTail.Epoch });
                }
                finally
                {
                    if (tempDownload != null)
                    {
                        try { Directory.Delete(tempDownload, true); } catch { }
                    }
                    ReleaseLongTaskCts(ref _ougaCts, cts);
                }
            }, ct);
            return new { ok = true, operationId };
        }

        private const long MaxOugaDownloadBytes = 32L * 1024 * 1024 * 1024;

        /// <summary>
        /// Downloads with automatic redirects disabled: each hop is validated and followed
        /// manually (http/https only, at most <see cref="RedirectPolicy.MaxRedirectHops"/>
        /// hops; host, port and scheme changes are rejected). The payload is streamed only
        /// from the final non-redirect response, so the validated location and the saved
        /// bytes are the same request.
        /// </summary>
        private async Task DownloadOugaFileAsync(
            HttpClient client, string source, string destination, CancellationToken ct)
        {
            if (!Uri.TryCreate(source, UriKind.Absolute, out var current) ||
                (current.Scheme != Uri.UriSchemeHttp && current.Scheme != Uri.UriSchemeHttps))
                throw new InvalidOperationException("下载链接仅支持 http/https 协议");

            var originalUri = current;
            for (var hop = 0; ; hop++)
            {
                using var response = await client.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, ct);
                if (IsRedirectStatusCode(response.StatusCode))
                {
                    if (!RedirectPolicy.IsRedirectHopAllowed(hop))
                    {
                        throw new InvalidOperationException(
                            $"重定向链超过 {RedirectPolicy.MaxRedirectHops} 跳，已拒绝");
                    }

                    var location = response.Headers.Location
                        ?? throw new InvalidOperationException(
                            $"服务器返回 {(int)response.StatusCode} 跳转但缺少 Location 头，已拒绝");
                    current = RedirectPolicy.ResolveAndValidate(originalUri, current, location);
                    continue;
                }

                response.EnsureSuccessStatusCode();
                var contentLength = response.Content.Headers.ContentLength;
                if (contentLength.HasValue && contentLength.Value > MaxOugaDownloadBytes)
                    throw new InvalidOperationException(
                        $"下载文件 {contentLength.Value} 字节超过上限 {MaxOugaDownloadBytes} 字节，已拒绝下载");

                var fullPath = Path.GetFullPath(destination);
                var root = Path.GetPathRoot(fullPath);
                if (!string.IsNullOrEmpty(root) && Directory.Exists(root))
                {
                    var drive = new DriveInfo(root);
                    var reserve = contentLength ?? 512L * 1024 * 1024;
                    if (drive.AvailableFreeSpace < reserve + 64L * 1024 * 1024)
                        throw new InvalidOperationException(
                            $"临时磁盘剩余空间不足（需要约 {reserve / 1048576.0:F1} MiB + 64 MiB 余量）");
                }

                long total = 0;
                try
                {
                    await using var output = File.Create(destination);
                    await using var input = await response.Content.ReadAsStreamAsync(ct);
                    var buffer = new byte[1 << 20];
                    while (true)
                    {
                        var read = await input.ReadAsync(buffer.AsMemory(), ct);
                        if (read <= 0) break;
                        total += read;
                        if (total > MaxOugaDownloadBytes)
                            throw new InvalidOperationException(
                                $"下载数据超过上限 {MaxOugaDownloadBytes} 字节，已中止");
                        await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    }
                    if (contentLength.HasValue && total != contentLength.Value)
                        throw new InvalidOperationException($"下载不完整：期望 {contentLength.Value} 字节，实际 {total} 字节");
                }
                catch
                {
                    try { File.Delete(destination); } catch { }
                    throw;
                }

                return;
            }

            throw new InvalidOperationException($"重定向链超过 {RedirectPolicy.MaxRedirectHops} 跳，已拒绝");
        }
    }
}
