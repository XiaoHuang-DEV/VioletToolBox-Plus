using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using OplusEdlTool.Services;
using VioletToolBox.Core;
using VioletToolBox.Core.Platform;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Safety gates for destructive operations (preventing device damage):
    /// Goal — eliminate bricking, critical-partition damage, and full data wipe caused by mis-taps, wrong parameters, or tool defects.
    /// Layered policy:
    ///  - BLOCK group (critical partitions; any erase/write is rejected): super / gpt / system / vendor / abl / xbl / vbmeta etc.,
    ///    touching them can make the device unbootable or require professional recovery, so the tool intercepts them outright.
    ///  - ERASE_BLOCK_WRITE_CONFIRM group (boot/recovery images such as boot / recovery, plus irreplaceable state persist/sns/secdata):
    ///    erase is always rejected (fatal or unrecoverable), writes must be validated against the confirm field on the backend
    ///    (FLASH-BOOT for this group; the frontend requires manual entry in the dialog).
    ///  - CONFIRM group (regular data partitions such as userdata / metadata / frp): both erase and write require confirm-field validation.
    ///  - Partitions not listed: treat as critical and reject — the tool must never touch an unrecognized partition.
    /// </summary>
    public partial class WebUIBridge
    {
        // Any erase/write rejected (touching it bricks the device / requires professional recovery)
        private static readonly HashSet<string> CriticalPartitionsBlock = new(StringComparer.OrdinalIgnoreCase)
        {
            // Dynamic partition containers and system images
            "super", "system", "system_ext", "vendor", "vendor_dlkm", "system_dlkm", "odm", "odm_dlkm", "product",
            // GPT / boot chain
            "gpt", "gpt_main", "gpt_backup", "abl", "abl_a", "abl_b", "xbl", "xbl_a", "xbl_b", "xbl_config",
            "lk", "sml", "sdi", "uefi", "tz", "hyp", "pmic", "rpm", "sec", "bootctrl",
            // Modem / security
            "modem", "dtbo", "dts", "vbmeta", "vbmeta_system", "vbmeta_vendor", "preloader", "sbl1",
            "devcfg", "keymaster", "storsec", "qupfw", "mdtp", "splash", "logfs", "apdp", "msadp",
            "dsp", "cp_eng", "multiimgoem", "oem", "limits", "battery", "devinfo", "frp_bak",
        };

        // Erase rejected; write requires confirm. Holds boot/recovery images (flashable but
        // unbootable on mismatch) plus irreplaceable calibration/security state: persist/sns/secdata
        // cannot be rebuilt after erase, so erase is always rejected; a restore backup may still be
        // written through the caller's FLASH-BOOT confirmation.
        private static readonly HashSet<string> EraseBlockWriteConfirmPartitions = new(StringComparer.OrdinalIgnoreCase)
        {
            "boot", "init_boot", "vendor_boot", "recovery", "cust", "dtb", "dtbdump", "ramdisk",
            "persist", "sns", "secdata",
        };

        // Both erase and write require confirm (regular data/state partitions; the operation itself is legal but irreversible)
        private static readonly HashSet<string> ConfirmRequiredPartitions = new(StringComparer.OrdinalIgnoreCase)
        {
            "userdata", "metadata", "frp", "cache", "misc", "ddr", "resize",
        };

        internal static string WorkspaceRoot => WorkspacePaths.Root;

        // Generic cmd.exec allow-list lives with the safety policy. fh_loader is intentionally absent:
        // raw Firehose arguments must go through the dedicated EDL bridge only. Keep this list to
        // executables that have a constrained argument policy in GuardExecCommand; every other tool
        // must be invoked through a dedicated bridge method instead of raw cmd.exec.
        internal static readonly HashSet<string> AllowedExecutables = new(StringComparer.OrdinalIgnoreCase)
        {
            "adb.exe", "fastboot.exe", "taskkill.exe", "explorer.exe"
        };

        // The same tools ship without the Windows suffix on macOS and Linux. Comparisons stay on
        // base names there so the allow-list keeps its original members on every platform.
        private static readonly HashSet<string> AllowedExecutableBaseNames = new(
            AllowedExecutables.Select(entry => Path.GetFileNameWithoutExtension(entry)),
            StringComparer.OrdinalIgnoreCase);

        /// <summary>True when the file name (with or without the platform suffix) is allow-listed.</summary>
        internal static bool IsAllowedExecutable(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return false;
            }

            if (AllowedExecutables.Contains(fileName))
            {
                return true;
            }

            return !PlatformInfo.IsWindows &&
                   AllowedExecutableBaseNames.Contains(Path.GetFileNameWithoutExtension(fileName));
        }

        internal static string ResolveAllowedExecutable(
            string file,
            string? baseDirectory = null,
            string? localToolsDirectory = null)
        {
            if (string.IsNullOrWhiteSpace(file))
                throw new InvalidOperationException("缺少可执行文件名");

            var name = Path.GetFileName(file);
            if (!IsAllowedExecutable(name))
                throw new InvalidOperationException($"不允许执行该程序: {name}");

            if (PlatformInfo.IsWindows && name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
            {
                var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                if (File.Exists(explorer)) return explorer;
            }

            if (PlatformInfo.IsWindows && name.Equals("taskkill.exe", StringComparison.OrdinalIgnoreCase))
            {
                var taskkill = Path.Combine(Environment.SystemDirectory, "taskkill.exe");
                if (File.Exists(taskkill)) return taskkill;
            }

            // Non-Windows hosts reveal a directory through the system opener; the argument
            // guard accepts the same single existing directory as for explorer.exe.
            if (!PlatformInfo.IsWindows && Path.GetFileNameWithoutExtension(name).Equals("explorer", StringComparison.OrdinalIgnoreCase))
            {
                var opener = PlatformInfo.IsMacOS ? "/usr/bin/open" : "/usr/bin/xdg-open";
                if (File.Exists(opener)) return opener;
                throw new InvalidOperationException("系统缺少 open / xdg-open，无法打开目录");
            }

            var full = Path.IsPathRooted(file)
                ? Path.GetFullPath(file)
                : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, file));

            // Fetched or self-built adb/fastboot live in the provisioner cache or the user
            // drop-in folder, outside the application directory. Only the exact path the
            // resolver reports for an allow-listed tool name is accepted from there.
            if (!PlatformInfo.IsWindows && IsResolvedToolPath(full, baseDirectory, localToolsDirectory))
                return full;

            var baseDir = Path.GetFullPath(AppContext.BaseDirectory);
            var baseWithSeparator = baseDir.EndsWith(Path.DirectorySeparatorChar)
                ? baseDir
                : baseDir + Path.DirectorySeparatorChar;

            if (!full.StartsWith(baseWithSeparator, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"可执行文件必须位于程序目录内: {file}");
            if (!File.Exists(full))
                throw new InvalidOperationException($"可执行文件不存在: {file}");

            return full;
        }

        private static bool IsResolvedToolPath(string fullPath, string? baseDirectory, string? localToolsDirectory)
        {
            var baseName = Path.GetFileNameWithoutExtension(fullPath);
            if (!AllowedExecutableBaseNames.Contains(baseName))
                return false;

            var logicalName = baseName.ToLowerInvariant();
            if (!ToolNames.All.Contains(logicalName, StringComparer.Ordinal))
                return false;

            var resolved = ToolResolver.Resolve(logicalName, baseDirectory, localToolsDirectory);
            return resolved.Found &&
                   string.Equals(Path.GetFullPath(resolved.FullPath!), fullPath, StringComparison.Ordinal);
        }

        // Raw adb install/restore verbs are never allowed through cmd.exec: the dedicated
        // bridge entry owns the APK extension check, local file validation, and confirm word.
        // Any other install-* variant is rejected by prefix as well, so new adb subcommands
        // in this family cannot slip past an exact-match list.
        private static readonly HashSet<string> BlockedAdbInstallRestoreVerbs = new(StringComparer.OrdinalIgnoreCase)
        {
            "install", "install-multiple", "install-multi-package",
            "install-create", "install-commit", "install-abandon",
            "uninstall", "restore"
        };

        // adb global options that consume the following token as their value; other
        // leading-dash tokens are boolean flags and are skipped on their own.
        private static readonly HashSet<string> AdbGlobalValueOptions = new(StringComparer.OrdinalIgnoreCase)
        {
            "-s", "-t", "-H", "-P", "-L",
            "--product", "--socket", "--sync-timeout", "--commandline"
        };

        /// <summary>True when a partition is in the shared critical list (warning gate for whole packages).</summary>
        internal static bool IsCriticalPartition(string partition) =>
            CriticalPartitionsBlock.Contains(PartitionBaseName(partition));

        /// <summary>Partition write gate: critical partitions rejected; writable partitions go through the caller's unified FLASH-BOOT confirmation.</summary>
        internal static void GuardPartitionWrite(string partition)
        {
            var p = PartitionBaseName(partition);
            if (CriticalPartitionsBlock.Contains(p))
                throw new InvalidOperationException($"已阻止写入：分区 {p} 是设备关键分区（super/system/vendor/GPT/引导/基带等），直接写入会导致设备无法开机或永久损坏");
            if (ConfirmRequiredPartitions.Contains(p))
                throw new InvalidOperationException($"已阻止写入：分区 {p} 属于数据/状态分区，不应被镜像覆盖；如需清空请使用擦除操作");
            if (!EraseBlockWriteConfirmPartitions.Contains(p))
                throw new InvalidOperationException($"已阻止写入：分区 {p} 不在受控分区清单内，工具不执行未知分区的写入（防止误操作导致设备故障）");
            // Boot/recovery-class partitions are allowed only through the caller's explicit FLASH-BOOT confirmation.
        }

        /// <summary>
        /// Controlled exception for the built-in misc reboot patch only: <c>misc</c> stays
        /// rejected by <see cref="GuardPartitionWrite"/> (so generic edl.flashSelected /
        /// TWRP user images cannot write it), and this gate opens solely when the payload is
        /// one of the two fixed <see cref="MiscImageBuilder"/> images. User-supplied files,
        /// arbitrary bytes, and any other partition are rejected here as well.
        /// </summary>
        internal static void GuardBuiltinMiscWrite(string partition, byte[] image)
        {
            var p = PartitionBaseName(partition);
            if (!p.Equals("misc", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"随应用提供的 misc 镜像仅允许写入 misc 分区，已拒绝写入 {p}");
            if (!MiscImageBuilder.IsBuiltinMiscImage(image))
                throw new InvalidOperationException(
                    "拒绝写入非本工具预置的 misc 镜像：仅允许 boot-recovery / boot-fastboot 固定 2048 字节镜像，不接受用户文件或自定义字节");
        }

        /// Local offline AVB re-sign allow-list: only vbmeta / vbmeta_system / boot /
        /// init_boot image files may be rewritten, and only as local working copies.
        /// boot / init_boot additionally pass the shared <see cref="GuardPartitionWrite"/>
        /// device-write gate; vbmeta / vbmeta_system stay blocked for device writes by
        /// <see cref="CriticalPartitionsBlock"/> and are never flashed here. This gate
        /// does not relax <see cref="GuardPartitionWrite"/> for any other partition.
        /// </summary>
        private static readonly HashSet<string> AvbLocalRewritePartitions = new(StringComparer.OrdinalIgnoreCase)
        {
            "vbmeta", "vbmeta_system", "boot", "init_boot",
        };

        internal static void GuardAvbLocalRewrite(string partition)
        {
            var p = PartitionBaseName(partition);
            if (!AvbLocalRewritePartitions.Contains(p))
                throw new InvalidOperationException($"已阻止：AVB 重签仅允许 vbmeta / vbmeta_system / boot / init_boot，分区 {p} 不在允许清单内");
            if (p is "boot" or "init_boot")
                GuardPartitionWrite(p);
        }

        /// <summary>Partition erase gate: critical and erase-blocked partitions rejected; erasable partitions return whether confirm is still required.</summary>
        internal static void GuardPartitionErase(string partition)
        {
            var p = PartitionBaseName(partition);
            if (CriticalPartitionsBlock.Contains(p))
                throw new InvalidOperationException($"已阻止擦除：分区 {p} 是设备关键分区（super/system/vendor/GPT/引导/基带等），擦除会导致设备无法开机或永久损坏");
            if (EraseBlockWriteConfirmPartitions.Contains(p))
                throw new InvalidOperationException($"已阻止擦除：分区 {p} 属于引导/恢复分区或不可重建的校准/安全状态分区，擦除会导致设备无法启动或数据不可恢复；请勿擦除");
            if (!ConfirmRequiredPartitions.Contains(p))
                throw new InvalidOperationException($"已阻止擦除：分区 {p} 不在受控分区清单内，工具不执行未知分区的擦除（防止误操作导致设备故障）");
            // userdata / metadata / frp / cache / misc / ddr etc.: allowed, but RequireConfirm(partition) is required
        }

        /// <summary>
        /// LUN format gate: LUN0 and any LUN carrying GPT/boot-chain/critical entries are rejected;
        /// only a non-zero LUN whose entries are all data/state partitions passes. The confirm word
        /// is validated separately by the caller and cannot waive this hard precondition.
        /// </summary>
        internal static void GuardFormatLun(int lun, IReadOnlyList<PartitionEntry> lunParts)
        {
            var reason = FormatLunRules.RejectionReason(lun, lunParts.Select(p => p.Name).ToList());
            if (reason != null)
                throw new InvalidOperationException(reason);
        }

        /// <summary>
        /// Normalize an EDL port identifier before it is interpolated into a command line.
        /// Windows accepts COM1..COM999; non-Windows native transport accepts the USB alias
        /// (or USB1..USB999) returned by the libusb scanner.
        /// </summary>
        internal static string NormalizeEdlPort(string? port)
        {
            var trimmed = (port ?? "").Trim();
            var match = Regex.Match(trimmed, @"^COM(?<n>[1-9]\d{0,2})$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (match.Success)
                return "COM" + match.Groups["n"].Value;
            if (!PlatformInfo.IsWindows)
            {
                var usb = Regex.Match(trimmed, @"^USB(?<n>[1-9]\d{0,2})?$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (usb.Success)
                    return usb.Groups["n"].Success ? "USB" + usb.Groups["n"].Value : "USB";
            }
            throw new InvalidOperationException("9008 端口格式非法：只允许 COM1 到 COM999");
        }

        /// <summary>Validate an Android package name before it is passed to a device shell.</summary>
        internal static string ValidateAndroidPackageName(string packageName)
        {
            if (packageName.Length > 255 ||
                !Regex.IsMatch(packageName, @"\A[A-Za-z0-9_]+(?:\.[A-Za-z0-9_]+)*\z", RegexOptions.CultureInvariant))
            {
                throw new InvalidOperationException($"非法 Android 包名: {packageName}");
            }
            return packageName;
        }

        // ── Dedicated app-management operations ──
        // These device writes intentionally bypass GuardAdbShellCommand: each owns a
        // dedicated bridge method that re-validates the package name and enforces
        // its own confirm word. The generic shell surface must never gain
        // `pm disable-user`, `pm enable`, `pm clear`, multi-user/keep-data
        // `pm uninstall -k --user 0`, or `cmd package install-existing`; the
        // whitelist above rejects every one of those. Plain `pm uninstall` is
        // the deliberate exception, gated by the ADB-UNINSTALL confirm word.
        internal static readonly IReadOnlyDictionary<string, string[]> DedicatedAppOperations =
            new Dictionary<string, string[]>
            {
                ["app.freeze"] = new[] { "pm", "disable-user" },
                ["app.unfreeze"] = new[] { "pm", "enable" },
                ["app.clearData"] = new[] { "pm", "clear" },
                ["app.freezeMiuiUpdater"] = new[] { "pm", "uninstall", "-k", "--user", "0" },
                ["app.restoreMiuiUpdater"] = new[] { "cmd", "package", "install-existing" },
            };

        /// <summary>
        /// Double-checks that a dedicated app-management method runs exactly the
        /// command prefix registered for it. The package-name / fixed-argument
        /// tail is supplied by the method itself; an unexpected prefix means the
        /// method drifted off its registered surface and is rejected before
        /// execution.
        /// </summary>
        internal static void GuardDedicatedAppOperation(string operation, IReadOnlyList<string> tokens)
        {
            if (!DedicatedAppOperations.TryGetValue(operation, out var expected))
                throw new InvalidOperationException($"未登记的专用应用操作: {operation}");
            if (tokens.Count < expected.Length)
                throw new InvalidOperationException($"专用应用操作 {operation} 命令不完整，已拒绝");
            for (var i = 0; i < expected.Length; i++)
            {
                if (!tokens[i].Equals(expected[i], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"专用应用操作 {operation} 命令前缀不符，已拒绝");
            }
        }

        /// <summary>Allow a working directory inside the program directory, including its root.</summary>
        internal static string? NormalizeWorkingDirectory(string? cwd)
        {
            if (string.IsNullOrWhiteSpace(cwd)) return null;
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cwd));
            var baseDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
            if (full.Equals(baseDir, StringComparison.OrdinalIgnoreCase))
                return full;
            var baseWithSeparator = baseDir + Path.DirectorySeparatorChar;
            if (!full.StartsWith(baseWithSeparator, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"工作目录必须位于程序目录内: {cwd}");
            return full;
        }

        /// <summary>
        /// The caller may supply arbitrary LBA/size values in the bridge payload. Before any write
        /// or erase, compare every requested range with the GPT read back from the device so a forged
        /// range cannot be redirected onto another partition (or the GPT itself).
        /// </summary>
        internal static void ValidatePartitionsAgainstDevice(
            IReadOnlyList<PartitionEntry> requested,
            IReadOnlyList<PartitionEntry> deviceTable)
        {
            if (requested.Count == 0)
                throw new InvalidOperationException("没有可校验的分区");
            if (deviceTable == null || deviceTable.Count == 0)
                throw new InvalidOperationException("设备分区表为空，拒绝盲写/盲擦");

            var duplicates = requested
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToList();
            if (duplicates.Count > 0)
                throw new InvalidOperationException($"分区列表中包含重复项：{string.Join(", ", duplicates)}");

            foreach (var part in requested)
            {
                if (part.FirstLBA == 0)
                    throw new InvalidOperationException($"分区 {part.Name} 的起始 LBA 为 0，拒绝覆盖 GPT");

                var matches = deviceTable
                    .Where(p => p.Name.Equals(part.Name, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (matches.Count == 0)
                    throw new InvalidOperationException($"分区 {part.Name} 不存在于设备 GPT，已拒绝操作");
                if (matches.Count > 1)
                    throw new InvalidOperationException($"分区 {part.Name} 在设备 GPT 中匹配到多个条目，已拒绝操作");

                var actual = matches[0];
                if (actual.Lun != part.Lun ||
                    actual.FirstLBA != part.FirstLBA ||
                    actual.LastLBA != part.LastLBA ||
                    actual.SizeBytes != part.SizeBytes)
                {
                    throw new InvalidOperationException(
                        $"分区 {part.Name} 的 LUN/LBA/容量与设备 GPT 不一致" +
                        $"（请求 LUN{part.Lun} {part.FirstLBA}-{part.LastLBA}/{part.SizeBytes}B，" +
                        $"实际 LUN{actual.Lun} {actual.FirstLBA}-{actual.LastLBA}/{actual.SizeBytes}B），已拒绝操作");
                }
            }
        }

        /// <summary>Backend strong validation of confirm field (front-end must require manual input).</summary>
        internal static void RequireConfirm(JsonElement args, string expected)
        {
            var got = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("confirm", out var c)
                ? c.GetString()
                : "";
            if (!string.Equals(got?.Trim(), expected, StringComparison.Ordinal))
                throw new InvalidOperationException($"未通过破坏性操作确认：需要输入确认词「{expected}」才能执行（已阻止）");
        }

        /// <summary>
        /// Unified safety gate for raw cmd.exec. Direct adb/fastboot access from the frontend and the MCP exec_command share this entry,
        /// so the partition allow-list and confirm-word checks in dedicated bridge methods cannot be bypassed.
        /// </summary>
        internal static void GuardExecCommand(string executableName, IReadOnlyList<string> arguments, JsonElement request, string? workingDirectory = null)
        {
            var name = Path.GetFileNameWithoutExtension(Path.GetFileName(executableName));
            if (name.Equals("fh_loader", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "已阻止直接调用 fh_loader：该工具只能由 EDL 专用功能内部使用，禁止通过 cmd.exec 传入原始参数");
            }

            if (name.Equals("fastboot", StringComparison.OrdinalIgnoreCase))
            {
                GuardFastbootArguments(arguments, request, workingDirectory);
                return;
            }

            if (name.Equals("taskkill", StringComparison.OrdinalIgnoreCase))
            {
                GuardTaskkillArguments(arguments);
                return;
            }

            if (name.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
                (!PlatformInfo.IsWindows && (name.Equals("open", StringComparison.OrdinalIgnoreCase) ||
                                            name.Equals("xdg-open", StringComparison.OrdinalIgnoreCase))))
            {
                GuardExplorerArguments(arguments);
                return;
            }

            if (name.Equals("adb", StringComparison.OrdinalIgnoreCase))
            {
                if (IsBlockedAdbInstallRestoreVerb(arguments))
                {
                    throw new InvalidOperationException(
                        "已阻止原始 adb install 家族 / uninstall / restore：请使用专用安装入口（程序会校验本地文件与确认词）");
                }

                var pullIndex = FindArgument(arguments, "pull");
                if (pullIndex >= 0)
                    GuardAdbPullArguments(arguments, pullIndex);

                var pushIndex = FindArgument(arguments, "push");
                if (pushIndex >= 0)
                    GuardAdbPushArguments(arguments, pushIndex, request);

                if (FindArgument(arguments, "sideload") >= 0)
                    RequireConfirm(request, "SIDELOAD");

                if (FindArgument(arguments, "root", "unroot", "remount", "disable-verity", "enable-verity", "reboot") >= 0)
                    RequireConfirm(request, "ADB-SHELL");

                var shellIndex = FindArgument(arguments, "shell", "exec-out", "exec-in");
                if (shellIndex >= 0)
                {
                    var command = string.Join(" ", arguments.Skip(shellIndex + 1));
                    GuardAdbShellCommand(command, request);
                }
                return;
            }

            throw new InvalidOperationException($"未登记的可执行文件：{executableName}");
        }

        private static void GuardTaskkillArguments(IReadOnlyList<string> arguments)
        {
            // taskkill is used only to stop the bundled scrcpy helper; refuse arbitrary image names.
            if (arguments.Count != 3 ||
                !string.Equals(arguments[0].Trim(), "/f", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(arguments[1].Trim(), "/im", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("已阻止 taskkill：仅允许 taskkill /f /im scrcpy.exe 或 scrcpy-server.exe");
            }

            var image = arguments[2].Trim();
            if (!image.Equals("scrcpy.exe", StringComparison.OrdinalIgnoreCase) &&
                !image.Equals("scrcpy-server.exe", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"已阻止 taskkill：不允许结束外部程序 {image}");
            }
        }

        private static void GuardExplorerArguments(IReadOnlyList<string> arguments)
        {
            // explorer.exe is allowed only to reveal an existing local directory in the file manager.
            if (arguments.Count != 1 || string.IsNullOrWhiteSpace(arguments[0]) ||
                !Directory.Exists(arguments[0]))
            {
                throw new InvalidOperationException("已阻止 explorer：仅允许打开一个已存在的本地目录");
            }
        }

        private static readonly string[] DestructiveFastbootVerbs =
        {
            "flash", "flash:raw", "erase", "flashing", "oem", "format", "formatall", "flashall",
            "update", "-w", "wipe", "delete-logical-partition", "create-logical-partition",
            "set_active"
        };

        private static readonly HashSet<string> FastbootValueOptions = new(StringComparer.OrdinalIgnoreCase)
        {
            "-s", "--slot", "-S", "--base", "--page-size", "--header-version", "--os-version",
            "--os-patch-level", "--kernel-offset", "--ramdisk-offset", "--tags-offset",
            "--dtb-offset", "--cmdline"
        };

        /// <summary>Parses one `fastboot flash[:raw] partition image` command into its partition and local image path.</summary>
        private static (string Partition, string ImagePath) ParseFastbootFlashTarget(List<string> effective, int verbIndex)
        {
            var positional = new List<string>();
            for (var i = verbIndex + 1; i < effective.Count; i++)
            {
                var token = effective[i].Trim();
                if (token.StartsWith("-", StringComparison.Ordinal))
                {
                    if (!token.Contains('=') && FastbootValueOptions.Contains(token))
                        i++;
                    continue;
                }
                positional.Add(token);
            }
            if (positional.Count < 1 || string.IsNullOrWhiteSpace(positional[0]))
                throw new InvalidOperationException("fastboot flash 缺少目标分区");
            if (positional.Count < 2 || string.IsNullOrWhiteSpace(positional[1]))
                throw new InvalidOperationException("fastboot flash 缺少本地镜像文件");
            if (positional.Count > 2)
                throw new InvalidOperationException("fastboot flash 参数数量异常，已拒绝执行");
            return (positional[0], positional[1]);
        }

        /// <summary>Returns flash target/image pairs for a raw cmd.exec fastboot argument list (empty if not a flash command).</summary>
        internal static List<(string Partition, string ImagePath)> GetFastbootFlashTargets(IReadOnlyList<string> arguments)
        {
            var effective = new List<string>(arguments.Count);
            for (var i = 0; i < arguments.Count; i++)
            {
                var token = (arguments[i] ?? "").Trim();
                if (token.StartsWith("--set-active=", StringComparison.OrdinalIgnoreCase)) continue;
                if (token.Equals("--set-active", StringComparison.OrdinalIgnoreCase)) { i++; continue; }
                effective.Add(arguments[i]);
            }
            var verbIndex = FindArgument(effective, DestructiveFastbootVerbs);
            if (verbIndex < 0) return new();
            var verb = effective[verbIndex].Trim().ToLowerInvariant();
            if (verb != "flash" && verb != "flash:raw") return new();
            var target = ParseFastbootFlashTarget(effective, verbIndex);
            return new() { target };
        }

        private static void GuardFastbootArguments(IReadOnlyList<string> arguments, JsonElement request, string? workingDirectory = null)
        {
            // fastboot accepts both "--set-active=a" and "--set-active a"; cover both
            // forms, and keep scanning the remaining arguments so a combined invocation
            // cannot use SWITCH-SLOT to skip the flash/erase gates.
            var sawSetActive = false;
            var effective = new List<string>(arguments.Count);
            for (var i = 0; i < arguments.Count; i++)
            {
                var token = arguments[i].Trim();
                if (token.StartsWith("--set-active=", StringComparison.OrdinalIgnoreCase))
                {
                    ValidateFastbootSlot(token[(token.IndexOf('=') + 1)..]);
                    sawSetActive = true;
                    continue;
                }
                if (token.Equals("--set-active", StringComparison.OrdinalIgnoreCase))
                {
                    var next = i + 1 < arguments.Count ? arguments[i + 1] : null;
                    ValidateFastbootSlot(next);
                    sawSetActive = true;
                    i++;
                    continue;
                }
                effective.Add(arguments[i]);
            }
            if (sawSetActive)
                RequireConfirm(request, "SWITCH-SLOT");

            var verbIndex = FindArgument(effective, DestructiveFastbootVerbs);
            if (verbIndex < 0) return;

            var verb = effective[verbIndex].Trim().ToLowerInvariant();
            // fastboot executes a single command per invocation. Reject any additional
            // destructive verb after it instead of validating only the first one, so a
            // combined argv cannot smuggle a second flash/erase/wipe past its own gate.
            var extraScanFrom = verb is "oem" or "flashing" ? verbIndex + 2 : verbIndex + 1;
            for (var i = extraScanFrom; i < effective.Count; i++)
            {
                var token = effective[i].Trim().ToLowerInvariant();
                if (DestructiveFastbootVerbs.Contains(token))
                    throw new InvalidOperationException(
                        $"fastboot 命令包含额外的破坏性动作 {token}，已拒绝组合命令；请一次只执行一个动作");
            }
            switch (verb)
            {
                case "flash":
                case "flash:raw":
                {
                    var (partition, imagePath) = ParseFastbootFlashTarget(effective, verbIndex);
                    GuardPartitionWrite(partition);
                    // Raw cmd.exec fastboot writes must point at a real, regular, non-empty
                    // local image; existence/link/capacity checks happen before the gate is
                    // acquired in ExecAsync.
                    var resolvedImage = Path.IsPathRooted(imagePath) || string.IsNullOrWhiteSpace(workingDirectory)
                        ? imagePath
                        : Path.Combine(workingDirectory, imagePath);
                    BridgePathPolicy.EnsureRegularFile(resolvedImage, "image");
                    RequireConfirm(request, "FLASH-BOOT");
                    break;
                }
                case "erase":
                {
                    var partition = FirstValueAfter(effective, verbIndex);
                    if (string.IsNullOrWhiteSpace(partition))
                        throw new InvalidOperationException("fastboot erase 缺少目标分区");
                    GuardPartitionErase(partition);
                    RequireConfirm(request, "ERASE");
                    break;
                }
                case "flashing":
                {
                    var action = FirstValueAfter(effective, verbIndex)?.ToLowerInvariant() ?? "";
                    if (action == "unlock") RequireConfirm(request, "BL-UNLOCK");
                    else if (action == "lock") RequireConfirm(request, "BL-LOCK");
                    else throw new InvalidOperationException($"不支持的 fastboot flashing 子命令: {action}");
                    break;
                }
                case "oem":
                {
                    var action = FirstValueAfter(effective, verbIndex)?.ToLowerInvariant() ?? "";
                    switch (action)
                    {
                        case "unlock":
                        case "unlock-go":
                            RequireConfirm(request, "BL-UNLOCK");
                            break;
                        case "lock":
                        case "lock-go":
                            RequireConfirm(request, "BL-LOCK");
                            break;
                        case "format":
                            RequireConfirm(request, "OEM-FORMAT");
                            break;
                        case "device-info":
                        case "getvar":
                            break;
                        default:
                            throw new InvalidOperationException(
                                $"已阻止原始 fastboot oem {action} 命令：该厂商子命令未登记为只读操作，必须改用专用功能或显式扩展白名单");
                    }
                    break;
                }
                case "set_active":
                {
                    var slot = FirstValueAfter(effective, verbIndex);
                    ValidateFastbootSlot(slot);
                    RequireConfirm(request, "SWITCH-SLOT");
                    break;
                }
                case "-w":
                case "wipe":
                    RequireConfirm(request, "WIPE-DATA");
                    break;
                case "format":
                case "formatall":
                case "flashall":
                case "update":
                case "delete-logical-partition":
                case "create-logical-partition":
                    throw new InvalidOperationException(
                        $"已阻止原始 fastboot {verb} 命令：该操作必须使用专用功能，并在界面上完成确认");
                default:
                    break;
            }
        }

        private static void ValidateFastbootSlot(string? slot)
        {
            var normalized = slot?.Trim().ToLowerInvariant();
            if (normalized != "a" && normalized != "b")
                throw new InvalidOperationException("fastboot set_active 只允许切换到槽位 a 或 b");
        }

        private static bool IsDestructiveAdbShellCommand(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return false;

            return Regex.IsMatch(command,
                @"(?i)(^|\s)(dd)(\s|$)|\bmkfs(\.|\s|$)|\bformat\s+/|\bpm\s+clear\b|" +
                @"\brm\s+(-\S+\s+)*/(?:\*|[\s;&|]|$)|" +
                @"\brm\s+(-\S+\s+)*/\S*[*?]|\bfind\s+/\S*\s+-delete|" +
                @"\brm\s+(-\S+\s+)*/(?:data|system|vendor|product|odm|sdcard|storage|dev/block)(/|\s|$)|" +
                @"\bof\s*=\s*/dev/block|\bwipe\s+(data|userdata|metadata|frp)\b");
        }

        private static readonly HashSet<string> ReadOnlyAdbShellVerbs = new(StringComparer.OrdinalIgnoreCase)
        {
            "getprop", "ls", "cat", "id", "whoami", "uname", "df", "dumpsys", "stat"
        };

        private static void GuardAdbPullArguments(IReadOnlyList<string> arguments, int pullIndex)
        {
            var values = arguments.Skip(pullIndex + 1)
                .Where(a => !a.StartsWith("-", StringComparison.Ordinal))
                .ToList();
            if (values.Count != 2)
                throw new InvalidOperationException("adb pull 只接受一个设备源路径和一个本地目标路径，已拒绝");
            var remote = values[0];
            BridgePathPolicy.RequireSafeDevicePath(remote, "remote");

            var local = values[1];
            if (Directory.Exists(local) || local.EndsWith(Path.DirectorySeparatorChar) ||
                local.EndsWith(Path.AltDirectorySeparatorChar))
                SafePath.ValidateUserOutputDirectory(local, "local");
            else
                SafePath.ValidateNewOutputFile(local, "local");
        }

        private static void GuardAdbPushArguments(IReadOnlyList<string> arguments, int pushIndex, JsonElement request)
        {
            var values = arguments.Skip(pushIndex + 1)
                .Where(a => !a.StartsWith("-", StringComparison.Ordinal))
                .ToList();
            if (values.Count != 2)
                throw new InvalidOperationException("adb push 只接受一个本地源和一个设备目标路径，已拒绝");

            var remote = values[1];
            BridgePathPolicy.RequireSafeDevicePath(remote, "remote");

            var local = values[0];
            if (File.Exists(local))
                SafePath.ValidateUserOutputFile(local, "local");
            else if (Directory.Exists(local))
                SafePath.ValidateUserOutputDirectory(local, "local");
            else
                throw new InvalidOperationException($"adb push 本地源不存在: {local}");

            RequireConfirm(request, "ADB-TRANSFER");
        }

        private static void GuardAdbShellCommand(string command, JsonElement request)
        {
            if (string.IsNullOrWhiteSpace(command))
                throw new InvalidOperationException("adb shell 命令为空，已拒绝");

            // The previous regex-only blocklist could be bypassed with shell syntax
            // (rm -rf /data vs. r\m, variable indirection, etc.). Raw shell now accepts
            // only a small read-only command surface and rejects metacharacters outright.
            if (command.IndexOfAny(new[] { ';', '&', '|', '$', '`', '<', '>', '\r', '\n', '\\' }) >= 0)
                throw new InvalidOperationException("adb shell 命令包含 shell 控制字符，已拒绝");

            var tokens = command
                .Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.Trim('"', '\''))
                .Where(t => t.Length > 0)
                .ToList();
            if (tokens.Count == 0)
                throw new InvalidOperationException("adb shell 命令为空，已拒绝");

            var verb = tokens[0];
            if (ReadOnlyAdbShellVerbs.Contains(verb)) return;

            if (verb.Equals("settings", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Count < 2 || !tokens[1].Equals("get", StringComparison.OrdinalIgnoreCase) && !tokens[1].Equals("list", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("adb shell settings 只允许 get/list 查询，已拒绝写入");
                return;
            }

            if (verb.Equals("wm", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Count < 2 || !tokens[1].Equals("size", StringComparison.OrdinalIgnoreCase) && !tokens[1].Equals("density", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("adb shell wm 只允许查询 size/density，已拒绝修改显示参数");
                return;
            }

            if (verb.Equals("service", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Count != 2 || !tokens[1].Equals("list", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("adb shell service 只允许 list，已拒绝其他服务操作");
                return;
            }

            if (verb.Equals("content", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Count < 2 || !tokens[1].Equals("query", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("adb shell content 只允许 query 查询，已拒绝写入");
                return;
            }

            if (verb.Equals("pm", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Count < 2) throw new InvalidOperationException("adb shell pm 缺少子命令，已拒绝");
                var sub = tokens[1].ToLowerInvariant();
                if (sub is not ("list" or "path" or "dump" or "uninstall"))
                    throw new InvalidOperationException($"adb shell pm {sub} 未登记为只读/受控命令，已拒绝");
                if (sub == "uninstall")
                {
                    if (tokens.Count != 3)
                        throw new InvalidOperationException("adb shell pm uninstall 只接受一个合法包名，已拒绝");
                    ValidateAndroidPackageName(tokens[2]);
                    // Uninstall is the only admitted device-write path in this shell surface;
                    // the schema-declared confirm must be enforced on the bridge side as well.
                    RequireConfirm(request, "ADB-UNINSTALL");
                }
                return;
            }

            throw new InvalidOperationException("adb shell 命令未登记在只读白名单内，已拒绝:" + verb);
        }

        internal static bool ShouldSerializeDeviceCommand(string executableName, IReadOnlyList<string> arguments)
        {
            var name = Path.GetFileNameWithoutExtension(Path.GetFileName(executableName));
            if (name.Equals("fh_loader", StringComparison.OrdinalIgnoreCase)) return true;

            if (name.Equals("fastboot", StringComparison.OrdinalIgnoreCase))
            {
                return FindArgument(arguments,
                    "flash", "flash:raw", "erase", "flashing", "oem", "format", "formatall", "flashall",
                    "update", "-w", "wipe", "delete-logical-partition", "create-logical-partition",
                    "reboot", "reboot-bootloader", "set_active", "--set-active", "continue") >= 0 ||
                    arguments.Any(a => a.StartsWith("--set-active=", StringComparison.OrdinalIgnoreCase));
            }

            if (name.Equals("adb", StringComparison.OrdinalIgnoreCase))
            {
                var shellIndex = FindArgument(arguments, "shell", "exec-out", "exec-in");
                if (shellIndex >= 0)
                {
                    // exec-out/exec-in stream arbitrary remote commands just like shell; always serialize
                    // them so they cannot interleave with a flash/erase operation.
                    var verb = arguments[shellIndex].Trim();
                    if (verb.Equals("exec-out", StringComparison.OrdinalIgnoreCase) ||
                        verb.Equals("exec-in", StringComparison.OrdinalIgnoreCase))
                        return true;

                    var command = string.Join(" ", arguments.Skip(shellIndex + 1))
                        .Replace("\"", "")
                        .Replace("'", "");
                    return IsDestructiveAdbShellCommand(command);
                }

                return FindArgument(arguments,
                    "push", "pull", "install", "uninstall", "sideload", "reboot",
                    "root", "unroot", "remount", "disable-verity", "enable-verity") >= 0;
            }

            return false;
        }

        private static bool IsBlockedAdbInstallRestoreVerb(IReadOnlyList<string> arguments)
        {
            var verb = FirstAdbTopLevelVerb(arguments);
            if (verb == null) return false;
            return BlockedAdbInstallRestoreVerbs.Contains(verb) ||
                   verb.StartsWith("install-", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Returns the first non-option token after adb global options (e.g. `-s &lt;serial&gt;`,
        /// `-H &lt;host&gt;`, `-P &lt;port&gt;`). Tokens inside a `shell` body are not inspected
        /// here; <see cref="GuardAdbShellCommand"/> owns the shell-level allowlist.
        /// </summary>
        private static string? FirstAdbTopLevelVerb(IReadOnlyList<string> arguments)
        {
            for (var i = 0; i < arguments.Count; i++)
            {
                var value = arguments[i].Trim();
                if (value.Length == 0) continue;
                if (!value.StartsWith("-", StringComparison.Ordinal)) return value;
                if (value.Contains('=')) continue; // --option=value carries its value inline
                if (AdbGlobalValueOptions.Contains(value)) i++; // skip the option's value
            }
            return null;
        }

        private static int FindArgument(IReadOnlyList<string> arguments, params string[] candidates)
        {
            for (var i = 0; i < arguments.Count; i++)
            {
                var value = arguments[i].Trim();
                if (candidates.Any(c => string.Equals(value, c, StringComparison.OrdinalIgnoreCase)))
                    return i;
            }
            return -1;
        }

        private static string? FirstValueAfter(List<string> arguments, int index)
        {
            for (var i = index + 1; i < arguments.Count; i++)
            {
                var value = arguments[i].Trim();
                if (!value.StartsWith("-", StringComparison.Ordinal))
                    return value;
            }
            return null;
        }

        /// <summary>Resolve Ouga extraction schemes (including the Chinese UI presets) against the payload manifest.</summary>
        internal static HashSet<string> ResolveOugaExtractSet(string scheme, IEnumerable<string> partitionNames)
        {
            var available = partitionNames
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var normalized = (scheme ?? "").Trim();

            if (string.IsNullOrWhiteSpace(normalized) ||
                normalized.Equals("all", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("全量", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("全量", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("云端", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("云解包", StringComparison.OrdinalIgnoreCase))
                return new HashSet<string>(available, StringComparer.Ordinal);

            var selected = new HashSet<string>(StringComparer.Ordinal);
            void AddIfAvailable(string name)
            {
                if (available.Contains(name)) selected.Add(available.First(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)));
            }

            if (normalized.Contains("高通", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var name in new[] { "boot", "init_boot", "vendor_boot", "dtbo", "vbmeta" })
                    AddIfAvailable(name);
            }
            else if (normalized.Contains("联发科", StringComparison.OrdinalIgnoreCase) ||
                     normalized.Contains("MediaTek", StringComparison.OrdinalIgnoreCase) ||
                     normalized.Contains("mtk", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var name in new[] { "boot", "init_boot", "vendor_boot", "dtbo", "vbmeta", "lk", "preloader" })
                    AddIfAvailable(name);
            }
            else
            {
                var want = normalized.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim())
                    .Where(s => s.Length > 0)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var name in available.Where(n => want.Contains(n)))
                    selected.Add(name);
            }

            if (selected.Count == 0)
                throw new InvalidOperationException($"提取方案「{scheme}」没有匹配到 payload 中的任何分区，已拒绝执行");
            return selected;
        }

        private static string NormalizePartition(string partition)
        {
            if (string.IsNullOrWhiteSpace(partition)) throw new InvalidOperationException("缺少分区名");
            var p = partition.Trim();
            if (p.Length > 64 || !p.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.'))
                throw new InvalidOperationException($"非法分区名：{partition}");
            if (p is "." or ".." || p.Contains("..", StringComparison.Ordinal))
                throw new InvalidOperationException($"非法分区名：{partition}");
            return p;
        }

        // Strips the trailing _a/_b slot suffix before set lookups, so slot-suffixed names
        // such as boot_a / recovery_b are matched against the base partition rules.
        private static string PartitionBaseName(string partition)
        {
            var p = NormalizePartition(partition);
            var slot = Regex.Match(p, @"_(?<slot>[ab])$", RegexOptions.IgnoreCase);
            return slot.Success ? p[..slot.Index] : p;
        }

        // ── Xiaomi anti-rollback gate ───────────────────────────────────────
        // Anti-rollback versions are declared by and compared against the bootloader
        // chain. A boot/system image alone has no anti-rollback index, so it must not
        // be forced through this gate; cross-model boot/system images are still covered
        // by OugaProductBoundPartitions.
        private static readonly HashSet<string> XiaomiAntiRollbackPartitions = new(StringComparer.OrdinalIgnoreCase)
        {
            "bootloader", "abl", "xbl", "xbl_config", "aop", "tz", "hyp", "keymaster",
            "sbl1", "sbl2", "sbl3", "pmic", "rpm", "uefi", "cmnlib", "cmnlib64",
            "tzdrm", "storsec", "devcfg", "qupfw", "logfs", "mdtp", "cpu", "dsp",
        };

        // ── Ouga whole-ROM product binding gate ──────────────────────────────
        // Any partition that carries model-specific boot firmware or the system image must
        // be bound to the declared device product before flash. This includes the low-level
        // bootloader chain and the boot/vbmeta/super chain: a cross-model vbmeta or boot
        // image breaks AVB, and a cross-model super image produces an unbootable system.
        // Only pure user-data partitions are waived from product binding.
        private static readonly HashSet<string> OugaProductBoundPartitions = new(StringComparer.OrdinalIgnoreCase)
        {
            "bootloader", "abl", "xbl", "xbl_config", "aop", "tz", "hyp", "keymaster",
            "sbl1", "sbl2", "sbl3", "pmic", "rpm", "uefi", "cmnlib", "cmnlib64",
            "tzdrm", "storsec", "devcfg", "qupfw", "logfs", "mdtp", "cpu", "dsp",
            "lk", "preloader", "modem",
            "boot", "init_boot", "vendor_boot", "dtbo", "vbmeta", "vbmeta_system",
            "vbmeta_vendor", "recovery", "super",
        };

        private static readonly Regex ExpectedProductPattern = new(@"^[A-Za-z0-9_\-]{1,64}$", RegexOptions.Compiled);

        private static string OugaPartitionBaseName(string partition) => PartitionBaseName(partition);

        /// <summary>
        /// Names of any product-bound partitions in the package (slot suffix stripped).
        /// </summary>
        internal static IReadOnlyList<string> OugaProductBoundTargets(IEnumerable<string> partitionNames) =>
            partitionNames
                .Where(name => OugaProductBoundPartitions.Contains(OugaPartitionBaseName(name)))
                .ToList();

        /// <summary>
        /// True when the package carries any boot-chain or system image that requires
        /// explicit device product binding; false only for pure user-data packages.
        /// </summary>
        internal static bool OugaPackageRequiresProductBinding(IEnumerable<string> partitionNames) =>
            OugaProductBoundTargets(partitionNames).Count > 0;

        /// <summary>
        /// Fail-closed gate for an empty device capacity table. When the device reports no
        /// partition sizes, image sizes cannot be verified: any boot-chain target is rejected
        /// outright. A pure data-only package may proceed only under an explicit waiver that
        /// the caller logs with the allowed scope; the package must never silently continue.
        /// </summary>
        internal static void ValidateOugaCapacityTable(IReadOnlyList<string> targetNames, IReadOnlyDictionary<string, ulong> capacities)
        {
            if (capacities.Count > 0) return;
            var boot = OugaProductBoundTargets(targetNames);
            if (boot.Count > 0)
                throw new InvalidOperationException(
                    $"设备未报告分区容量，无法校验镜像大小；含引导/系统分区 {string.Join(", ", boot)}，已拒绝刷写");
            var leakedProtected = targetNames.Where(WholeRomPolicy.IsNeverWrite).ToList();
            if (leakedProtected.Count > 0)
                throw new InvalidOperationException(
                    $"受保护分区未被策略跳过，已拒绝刷写: {string.Join(", ", leakedProtected)}");
        }

        /// <summary>
        /// Pre-device validation of the declared product for boot-chain packages: rejects a
        /// missing or malformed expectedProduct before any fastboot call is dispatched.
        /// </summary>
        internal static void ValidateOugaExpectedProduct(IReadOnlyList<string> partitionNames, string? expectedProduct)
        {
            if (!OugaPackageRequiresProductBinding(partitionNames)) return;
            var expected = expectedProduct?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(expected))
                throw new InvalidOperationException("含引导/系统分区的欧加整包必须提供 expectedProduct 机型代号，已拒绝刷写");
            if (!ExpectedProductPattern.IsMatch(expected))
                throw new InvalidOperationException($"expectedProduct 机型代号非法: {expected}");
        }

        /// <summary>
        /// Fail-closed device product check. Compares the declared product against the value
        /// returned by `fastboot getvar product`. A failed command, an empty/unknown product,
        /// or a mismatch rejects the whole package before any partition is flashed.
        /// </summary>
        internal static void VerifyOugaProductBinding(
            IReadOnlyList<string> partitionNames,
            string? expectedProduct,
            bool getvarSucceeded,
            string productRawOutput)
        {
            if (!OugaPackageRequiresProductBinding(partitionNames)) return;

            var expected = expectedProduct?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(expected) || !ExpectedProductPattern.IsMatch(expected))
                throw new InvalidOperationException("含引导/系统分区的欧加整包必须提供合法的 expectedProduct 机型代号，已拒绝刷写");

            if (!getvarSucceeded)
                throw new InvalidOperationException("fastboot getvar product 执行失败，无法核对机型，已拒绝刷写");

            var match = Regex.Match(productRawOutput ?? "", @"product:\s*(\S+)", RegexOptions.IgnoreCase);
            var deviceProduct = match.Success ? match.Groups[1].Value.Trim() : "";
            if (string.IsNullOrWhiteSpace(deviceProduct))
                throw new InvalidOperationException("设备未返回 product（未知机型），已拒绝刷写");
            if (!string.Equals(deviceProduct, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"机型不一致：声明 {expected}，设备 {deviceProduct}，已拒绝刷写");
        }

        // ── EDL whole-ROM product binding gate ────────────────────────────────
        // EDL firehose flashing has no fastboot getvar channel, so the device project code
        // is read from build.prop through an injected seam. A package carrying boot-chain
        // partitions must match a package-declared project code; pure data-only packages
        // are waived by design and the waiver reason is logged at the call site.

        /// <summary>Boot-chain partition names present in the EDL package (slot suffix stripped).</summary>
        internal static IReadOnlyList<string> EdlBootChainTargets(IEnumerable<string> partitionNames) =>
            OugaProductBoundTargets(partitionNames);

        /// <summary>True when the EDL package carries any boot-chain partition requiring device binding.</summary>
        internal static bool EdlPackageRequiresProductBinding(IEnumerable<string> partitionNames) =>
            EdlBootChainTargets(partitionNames).Count > 0;

        /// <summary>
        /// Fail-closed product binding for an EDL whole-ROM flash, with a rescue exit for
        /// bricked/blank super devices. Boot-chain packages are anchored by whatever source is
        /// readable: (A) package Projectconfig vs device build.prop are compared strongly when
        /// both exist; (B) when the device cannot be read, an explicit <paramref name="expectedProduct"/>
        /// declaration is required and checked against the package config when present;
        /// (C) no readable device and no declaration rejects the package. When the declaration
        /// is the only anchor, <paramref name="humanResponsible"/> is set so the caller records
        /// the human-responsible rescue path. Pure data-only packages are waived.
        /// </summary>
        internal static void VerifyEdlPackageProduct(
            IReadOnlyList<string> partitionNames,
            IReadOnlyCollection<string> packageProjectIds,
            bool deviceReadSucceeded,
            string? deviceProject,
            string? expectedProduct,
            out bool humanResponsible)
        {
            humanResponsible = false;
            if (!EdlPackageRequiresProductBinding(partitionNames)) return;

            var packageIds = (packageProjectIds ?? Array.Empty<string>())
                .Select(NormalizeProjectCode)
                .Where(code => code.Length > 0)
                .ToList();
            var deviceCode = NormalizeProjectCode(deviceProject);
            var expectedCode = NormalizeProjectCode(expectedProduct);
            var hasDevice = deviceReadSucceeded && deviceCode.Length > 0;
            var hasPackage = packageIds.Count > 0;
            var hasExpected = expectedCode.Length > 0;

            if (hasExpected)
            {
                var declared = expectedProduct?.Trim() ?? "";
                if (!ExpectedProductPattern.IsMatch(declared))
                    throw new InvalidOperationException($"expectedProduct 机型代号非法: {declared}");
            }

            // Tier A: both anchors report a project code; compare them strongly.
            if (hasDevice && hasPackage && !packageIds.Any(id => ProjectCodeMatches(id, deviceCode)))
                throw new InvalidOperationException(
                    $"机型/项目号不一致：包 {string.Join(", ", packageIds)}，设备 {deviceProject?.Trim()}，已拒绝刷写");

            // A generic package without Projectconfig carries no package-side anchor: an
            // explicit declaration is mandatory even when the device project code is readable.
            if (!hasPackage && !hasExpected)
                throw new InvalidOperationException("通用包缺少可核对项目号，必须显式指定机型代号（expectedProduct），已拒绝写入引导/系统分区");

            // The explicit declaration must agree with every anchor that is available.
            if (hasExpected)
            {
                if (hasPackage && !packageIds.Any(id => ProjectCodeMatches(id, expectedCode)))
                    throw new InvalidOperationException(
                        $"声明机型 {expectedProduct?.Trim()} 与包内项目号 {string.Join(", ", packageIds)} 不一致，已拒绝刷写");
                if (hasDevice && !ProjectCodeMatches(expectedCode, deviceCode))
                    throw new InvalidOperationException(
                        $"声明机型 {expectedProduct?.Trim()} 与设备机型 {deviceProject?.Trim()} 不一致，已拒绝刷写");
            }

            // Tier B/C: without a readable device anchor, an explicit declaration is mandatory.
            if (!hasDevice)
            {
                if (!hasExpected)
                    throw new InvalidOperationException("无法确认机型，请显式指定机型代号（expectedProduct），已拒绝写入引导/系统分区");
                // Rescue path: device super/build.prop could not be read (bricked/blank super);
                // the explicit declaration is the only anchor and the caller owns that decision.
                humanResponsible = true;
            }
        }

        private static string NormalizeProjectCode(string? code)
        {
            if (string.IsNullOrWhiteSpace(code)) return string.Empty;
            var chars = code.Trim().ToUpperInvariant().Where(char.IsAsciiLetterOrDigit);
            return new string(chars.ToArray());
        }

        private static bool ProjectCodeMatches(string packageCode, string deviceCode)
        {
            if (string.Equals(packageCode, deviceCode, StringComparison.Ordinal)) return true;
            // Device codes may carry a vendor letter prefix in front of the numeric project;
            // when the package code is purely numeric, match only a suffix that starts at a
            // non-digit boundary, so project 10 cannot match device 110.
            if (packageCode.All(char.IsAsciiDigit) && deviceCode.EndsWith(packageCode, StringComparison.Ordinal))
            {
                var prefixIndex = deviceCode.Length - packageCode.Length;
                if (prefixIndex == 0 || !char.IsAsciiDigit(deviceCode[prefixIndex - 1]))
                    return true;
            }
            return false;
        }

        // ── Xiaomi whole-ROM bootloader / anti-rollback gates ─────────────────
        // The Xiaomi fastboot path shares the boot-chain risk profile of the Ouga path:
        // boot-chain partitions carry model-specific firmware, and a package whose anti
        // index is older than the device bricks the device. Device state is read over
        // `fastboot getvar`; package anti metadata is parsed from the official
        // flash-all.bat / android-info.txt. Pure data-only packages are exempt from both
        // checks; the exemption reason and allowed scope are logged at the call site.

        /// <summary>
        /// Fail-closed bootloader state check. Only an explicit <c>unlocked: yes</c> response
        /// passes: a failed getvar command, an empty/unknown response, or any other state value
        /// rejects the flash before any partition is written.
        /// </summary>
        internal static void VerifyFastbootUnlocked(bool getvarSucceeded, string unlockedRawOutput)
        {
            if (!getvarSucceeded)
                throw new InvalidOperationException("fastboot getvar unlocked 执行失败，无法核对解锁状态，已拒绝刷写");
            var match = Regex.Match(unlockedRawOutput ?? "", @"unlocked:\s*(\S+)", RegexOptions.IgnoreCase);
            var state = match.Success ? match.Groups[1].Value.Trim().ToLowerInvariant() : "";
            if (!state.Equals("yes", StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"设备 Bootloader 未确认解锁（getvar unlocked 返回 {(string.IsNullOrEmpty(state) ?"空/未知" : state)}），已拒绝刷写");
        }

        /// <summary>
        /// Parses and validates the combined Xiaomi flash confirm word. The grammar is
        /// <c>XIAOMI-FLASH</c> plus the optional tokens <c>WIPE-DATA</c>, <c>BL-LOCK</c>
        /// and <c>SKIP-ARB-CHECK</c>. The base token is mandatory; <c>WIPE-DATA</c> must
        /// match the clear-data flag, <c>BL-LOCK</c> must match the relock flag; an
        /// unrecognized token rejects the request. The detected ARB override is returned
        /// via <paramref name="skipArbCheck"/> for audit logging.
        /// </summary>
        internal static void ValidateXiaomiFlashConfirm(string? confirmWord, bool clearData, bool lockBl, out bool skipArbCheck)
        {
            skipArbCheck = false;
            var tokens = (confirmWord ?? "").Trim()
                .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var allowedTokens = new HashSet<string> { "XIAOMI-FLASH", "WIPE-DATA", "BL-LOCK", "SKIP-ARB-CHECK" };
            if (tokens.Any(t => !allowedTokens.Contains(t, StringComparer.Ordinal)))
                throw new InvalidOperationException($"确认词含无法识别的令牌: {string.Join("+", tokens)}");
            if (!tokens.Contains("XIAOMI-FLASH", StringComparer.Ordinal))
                throw new InvalidOperationException("未通过破坏性操作确认：需要输入确认词「XIAOMI-FLASH」才能执行（已阻止）");
            var hasWipe = tokens.Any(t => t.Equals("WIPE-DATA", StringComparison.Ordinal));
            if (clearData != hasWipe)
                throw new InvalidOperationException(clearData
                    ? "清除数据刷机确认词必须包含「WIPE-DATA」，已阻止"
                    : "确认词包含「WIPE-DATA」但未申请清除数据，已阻止");
            var hasBlLock = tokens.Any(t => t.Equals("BL-LOCK", StringComparison.Ordinal));
            var hasArbOverride = tokens.Any(t => t.Equals("SKIP-ARB-CHECK", StringComparison.Ordinal));
            if (lockBl != hasBlLock)
                throw new InvalidOperationException(lockBl
                    ? "回锁操作确认词必须包含「BL-LOCK」，已阻止"
                    : "确认词包含「BL-LOCK」但未申请回锁，已阻止");
            skipArbCheck = hasArbOverride;
        }

        /// <summary>
        /// Reads the package anti version (<c>CURRENT_ANTI_VER</c>) from the official
        /// flash-all.bat / android-info.txt. Returns null when neither file declares it.
        /// </summary>
        internal static int? ParseXiaomiPackageAntiIndex(params string?[] packageTexts)
        {
            foreach (var text in packageTexts)
            {
                if (string.IsNullOrWhiteSpace(text)) continue;
                var match = Regex.Match(text, @"CURRENT_ANTI_VER\s*[=:]\s*(\d+)", RegexOptions.IgnoreCase);
                if (match.Success && int.TryParse(match.Groups[1].Value, out var index))
                    return index;
            }
            return null;
        }

        /// <summary>
        /// Fail-closed anti-rollback check for the Xiaomi fastboot path.
        /// <list type="bullet">
        /// <item>Both sides report an index: a package index lower than the device index rejects.</item>
        /// <item>Package has an index but the device reports none: boot-chain packages reject,
        /// because the comparison cannot be completed and the missing device field is not guessed.</item>
        /// <item>Package has no metadata: pure data-only packages are exempt; boot-chain packages
        /// reject by default and only proceed under the explicit SKIP-ARB-CHECK override, which
        /// <paramref name="arbOverrideApplied"/> flags for an audit log entry.</item>
        /// </list>
        /// </summary>
        internal static void VerifyXiaomiAntiRollback(
            IReadOnlyList<string> partitionNames,
            bool deviceAntiReadSucceeded,
            int? deviceAntiIndex,
            int? packageAntiIndex,
            bool skipArbCheck,
            out bool arbOverrideApplied)
        {
            arbOverrideApplied = false;
            var hasBoot = partitionNames.Any(name =>
                XiaomiAntiRollbackPartitions.Contains(OugaPartitionBaseName(name)));

            if (packageAntiIndex.HasValue)
            {
                if (!deviceAntiReadSucceeded || !deviceAntiIndex.HasValue)
                {
                    if (hasBoot)
                        throw new InvalidOperationException("设备未返回 anti 版本，无法核对防回滚等级，已拒绝刷写");
                    return;
                }
                if (packageAntiIndex.Value < deviceAntiIndex.Value)
                    throw new InvalidOperationException(
                        $"防回滚版本过低：包 anti={packageAntiIndex}，设备 anti={deviceAntiIndex}，已拒绝刷写");
                return;
            }

            if (!hasBoot) return; // No bootloader target: anti-rollback does not apply.

            if (!skipArbCheck)
                throw new InvalidOperationException(
                    "引导链分区包缺少 anti 版本元数据，默认拒绝；如需放行须显式提供 SKIP-ARB-CHECK 强确认");
            arbOverrideApplied = true;
        }
    }
}
