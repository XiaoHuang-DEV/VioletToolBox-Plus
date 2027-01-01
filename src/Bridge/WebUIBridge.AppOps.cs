using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using VioletToolBox.Core;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Dedicated app-management bridge methods: freeze / unfreeze / clear data and
    /// the MIUI system-updater freeze / restore. Every write carries its own confirm
    /// word, validates the package name through <see cref="ValidateAndroidPackageName"/>,
    /// and runs only the command prefix registered in DedicatedAppOperations
    /// (WebUISafety.cs). The generic adb shell surface
    /// stays closed to these verbs; they must never be routed through cmd.exec /
    /// basic.adbExec.
    /// </summary>
    public partial class WebUIBridge
    {
        private const string MiuiUpdaterPackage = "com.android.updater";

        // Registered command prefixes, kept as static arrays so the dedicated guard
        // receives a shared instance instead of a fresh array per call.
        private static readonly string[] FreezeCommand = { "pm", "disable-user" };
        private static readonly string[] UnfreezeCommand = { "pm", "enable" };
        private static readonly string[] ClearDataCommand = { "pm", "clear" };
        private static readonly string[] FreezeUpdaterCommand = { "pm", "uninstall", "-k", "--user", "0" };
        private static readonly string[] RestoreUpdaterCommand = { "cmd", "package", "install-existing" };
        private static readonly char[] PackageListSeparators = { '\r', '\n' };

        /// <summary>Reads and validates the <c>packages</c> array; rejects an empty list.</summary>
        private static List<string> ReadPackageList(JsonElement args)
        {
            var packages = new List<string>();
            if (args.TryGetProperty("packages", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    var raw = item.GetString()?.Trim();
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    packages.Add(ValidateAndroidPackageName(raw));
                }
            }
            if (packages.Count == 0)
                throw new InvalidOperationException("未提供有效的包名列表");
            return packages;
        }

        /// <summary>Reads pm list packages -d into a case-insensitive disabled set.</summary>
        private async Task<HashSet<string>> ReadDisabledPackageSetAsync(string serial)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var (code, out_, _) = await RunProcessAsync(_adbExe,
                $"-s {serial} shell pm list packages -d", timeoutSeconds: 15);
            if (code != 0) return set;
            foreach (var line in (out_ ?? "").Split(PackageListSeparators, StringSplitOptions.RemoveEmptyEntries))
            {
                var t = line.Trim();
                if (t.StartsWith("package:", StringComparison.Ordinal))
                    set.Add(t.Substring("package:".Length).Trim());
            }
            return set;
        }

        // ════════════════════════ app.freeze ════════════════════════
        private async Task<object> AppFreezeImpl(JsonElement args)
        {
            RequireConfirm(args, "APP-FREEZE");
            var packages = ReadPackageList(args);
            var serial = await RequireSingleAdbSerialAsync();
            var summary = new BatchTaskSummary();
            var gateAcquired = false;
            if (!await TryAcquireDeviceOperationGateAsync())
                return new { ok = false, reason = "busy", message = "有其它设备操作在进行，请等待当前操作完成后再试" };
            gateAcquired = true;
            try
            {
                foreach (var pkg in packages)
                {
                    GuardDedicatedAppOperation("app.freeze", FreezeCommand);
                    LogEvent("appmgr", "info", $"正在冻结: {pkg}");
                    var (code, out_, err) = await RunProcessAsync(_adbExe,
                        $"-s {serial} shell pm disable-user {pkg}", timeoutSeconds: 20);
                    var combined = BridgeErrorText.Sanitize((out_ + err).Trim());
                    LogEvent("appmgr", code == 0 ? "info" : "error", $"pm disable-user {pkg}: {combined}");
                    summary.Add(pkg, code == 0, code == 0 ? null : combined);
                }

                // Upstream-style final tally: re-read the disabled list and keep only
                // packages that actually appear in it.
                var disabled = await ReadDisabledPackageSetAsync(serial);
                if (disabled.Count > 0)
                {
                    var verified = new BatchTaskSummary();
                    foreach (var pkg in packages)
                    {
                        var ok = disabled.Contains(pkg);
                        verified.Add(pkg, ok, ok ? null : "未出现在禁用列表中");
                        LogEvent("appmgr", ok ? "success" : "error",
                            ok ? $"已冻结: {pkg}" : $"冻结未生效: {pkg}");
                    }
                    return verified.ToReport();
                }
                return summary.ToReport();
            }
            finally
            {
                if (gateAcquired) DeviceOperationGate.Release();
            }
        }

        // ════════════════════════ app.unfreeze ════════════════════════
        private async Task<object> AppUnfreezeImpl(JsonElement args)
        {
            RequireConfirm(args, "APP-UNFREEZE");
            var packages = ReadPackageList(args);
            var serial = await RequireSingleAdbSerialAsync();
            var summary = new BatchTaskSummary();
            var gateAcquired = false;
            if (!await TryAcquireDeviceOperationGateAsync())
                return new { ok = false, reason = "busy", message = "有其它设备操作在进行，请等待当前操作完成后再试" };
            gateAcquired = true;
            try
            {
                foreach (var pkg in packages)
                {
                    GuardDedicatedAppOperation("app.unfreeze", UnfreezeCommand);
                    LogEvent("appmgr", "info", $"正在解冻: {pkg}");
                    var (code, out_, err) = await RunProcessAsync(_adbExe,
                        $"-s {serial} shell pm enable {pkg}", timeoutSeconds: 20);
                    var combined = BridgeErrorText.Sanitize((out_ + err).Trim());
                    LogEvent("appmgr", code == 0 ? "info" : "error", $"pm enable {pkg}: {combined}");
                    summary.Add(pkg, code == 0, code == 0 ? null : combined);
                }

                var disabled = await ReadDisabledPackageSetAsync(serial);
                if (disabled.Count > 0 || packages.Any(p => disabled.Contains(p)))
                {
                    var verified = new BatchTaskSummary();
                    foreach (var pkg in packages)
                    {
                        var ok = !disabled.Contains(pkg);
                        verified.Add(pkg, ok, ok ? null : "仍在禁用列表中");
                        LogEvent("appmgr", ok ? "success" : "error",
                            ok ? $"已解冻: {pkg}" : $"解冻未生效: {pkg}");
                    }
                    return verified.ToReport();
                }
                return summary.ToReport();
            }
            finally
            {
                if (gateAcquired) DeviceOperationGate.Release();
            }
        }

        // ════════════════════════ app.clearData ════════════════════════
        private async Task<object> AppClearDataImpl(JsonElement args)
        {
            RequireConfirm(args, "APP-CLEAR-DATA");
            var packages = ReadPackageList(args);
            var serial = await RequireSingleAdbSerialAsync();
            var summary = new BatchTaskSummary();
            var gateAcquired = false;
            if (!await TryAcquireDeviceOperationGateAsync())
                return new { ok = false, reason = "busy", message = "有其它设备操作在进行，请等待当前操作完成后再试" };
            gateAcquired = true;
            try
            {
                foreach (var pkg in packages)
                {
                    GuardDedicatedAppOperation("app.clearData", ClearDataCommand);
                    LogEvent("appmgr", "info", $"正在清除应用数据: {pkg}");
                    var (code, out_, err) = await RunProcessAsync(_adbExe,
                        $"-s {serial} shell pm clear {pkg}", timeoutSeconds: 20);
                    var combined = (out_ + err).Trim();
                    var ok = code == 0 && combined.Contains("Success", StringComparison.OrdinalIgnoreCase);
                    summary.Add(pkg, ok, ok ? null : BridgeErrorText.Sanitize(combined));
                    LogEvent("appmgr", ok ? "success" : "error",
                        ok ? $"清除数据成功: {pkg}" : $"清除数据失败: {pkg} - {BridgeErrorText.Sanitize(combined)}");
                }
                return summary.ToReport();
            }
            finally
            {
                if (gateAcquired) DeviceOperationGate.Release();
            }
        }

        // ════════════════════════ app.freezeMiuiUpdater ════════════════════════
        private async Task<object> AppFreezeMiuiUpdaterImpl(JsonElement args)
        {
            RequireConfirm(args, "MIUI-UPDATER-FREEZE");
            var serial = await RequireSingleAdbSerialAsync();
            var gateAcquired = false;
            if (!await TryAcquireDeviceOperationGateAsync())
                return new { ok = false, reason = "busy", message = "有其它设备操作在进行，请等待当前操作完成后再试" };
            gateAcquired = true;
            try
            {
                GuardDedicatedAppOperation("app.freezeMiuiUpdater", FreezeUpdaterCommand);
                LogEvent("appmgr", "info", $"正在冻结系统更新 ({MiuiUpdaterPackage})");
                var (code, out_, err) = await RunProcessAsync(_adbExe,
                    $"-s {serial} shell pm uninstall -k --user 0 {MiuiUpdaterPackage}", timeoutSeconds: 20);
                var combined = (out_ + err).Trim();
                var ok = code == 0 && combined.Contains("Success", StringComparison.OrdinalIgnoreCase);
                LogEvent("appmgr", ok ? "success" : "error",
                    ok ? "小米系统更新已冻结" : $"冻结系统更新失败: {BridgeErrorText.Sanitize(combined)}");
                return new { ok, detail = BridgeErrorText.Sanitize(combined) };
            }
            finally
            {
                if (gateAcquired) DeviceOperationGate.Release();
            }
        }

        // ════════════════════════ app.restoreMiuiUpdater ════════════════════════
        private async Task<object> AppRestoreMiuiUpdaterImpl(JsonElement args)
        {
            RequireConfirm(args, "MIUI-UPDATER-RESTORE");
            var serial = await RequireSingleAdbSerialAsync();
            var gateAcquired = false;
            if (!await TryAcquireDeviceOperationGateAsync())
                return new { ok = false, reason = "busy", message = "有其它设备操作在进行，请等待当前操作完成后再试" };
            gateAcquired = true;
            try
            {
                GuardDedicatedAppOperation("app.restoreMiuiUpdater", RestoreUpdaterCommand);
                LogEvent("appmgr", "info", $"正在恢复系统更新 ({MiuiUpdaterPackage})");
                var (code, out_, err) = await RunProcessAsync(_adbExe,
                    $"-s {serial} shell cmd package install-existing {MiuiUpdaterPackage}", timeoutSeconds: 20);
                var combined = (out_ + err).Trim();
                var installed = code == 0 &&
                    (combined.Contains("installed", StringComparison.OrdinalIgnoreCase) ||
                     combined.Contains("Success", StringComparison.OrdinalIgnoreCase));

                // Second check: pm path reports the restored package.
                var (pc, pout, _) = await RunProcessAsync(_adbExe,
                    $"-s {serial} shell pm path {MiuiUpdaterPackage}", timeoutSeconds: 15);
                var hasPath = pc == 0 && pout.Contains("package:", StringComparison.OrdinalIgnoreCase);
                var ok = installed || hasPath;
                LogEvent("appmgr", ok ? "success" : "error",
                    ok ? "小米系统更新已恢复" : $"恢复系统更新失败: {BridgeErrorText.Sanitize(combined)}");
                return new { ok, detail = BridgeErrorText.Sanitize(combined) };
            }
            finally
            {
                if (gateAcquired) DeviceOperationGate.Release();
            }
        }
    }
}
