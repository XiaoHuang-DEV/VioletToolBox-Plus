using System.Collections.Generic;

namespace WpfApp1.MCP
{
    /// <summary>Definition of one MCP tool: name / description / input JSON schema / bridge method.</summary>
    public sealed record ToolDefinition(
        string Name,
        string Description,
        string BridgeMethod,
        string InputSchema,
        bool Destructive = false,
        bool Idempotent = false);

    /// <summary>
    /// Registry mapping VioletToolBox bridge-layer capabilities to MCP tools.
    /// Each tool maps directly to a method name on WebUIWindow.InvokeBridgeAsync (same implementation as the WebUI frontend).
    /// Long tasks keep the "return immediately + push events" semantics: progress/log events can be queried via violet.get_events,
    /// or subscribed to via client log notifications (notifications/message, data shaped like { method:"log", args:{...} }).
    /// </summary>
    public static class ToolRegistry
    {
        /// <summary>Shared JSON schema for one EDL partition entry. Keep in sync with ParsePartitionsArg.</summary>
        private const string PartitionItemJson =
            @"{""type"":""object"",""properties"":{""name"":{""type"":""string"",""description"":""分区名""},""lun"":{""type"":[""integer"",""string""],""description"":""物理 LUN，UFS 为 0..12，eMMC 仅 0""},""start"":{""type"":[""integer"",""string""],""description"":""起始 LBA""},""end"":{""type"":[""integer"",""string""],""description"":""结束 LBA""},""size"":{""type"":[""integer"",""string""],""description"":""分区字节数""},""file"":{""type"":""string"",""description"":""镜像路径（绝对路径或相对 imagesPath）""}},""required"":[""name"",""lun"",""start"",""end"",""size""],""additionalProperties"":false}";

        private const string PartitionItemWithFileJson =
            @"{""type"":""object"",""properties"":{""name"":{""type"":""string"",""description"":""分区名""},""lun"":{""type"":[""integer"",""string""],""description"":""物理 LUN，UFS 为 0..12，eMMC 仅 0""},""start"":{""type"":[""integer"",""string""],""description"":""起始 LBA""},""end"":{""type"":[""integer"",""string""],""description"":""结束 LBA""},""size"":{""type"":[""integer"",""string""],""description"":""分区字节数""},""file"":{""type"":""string"",""description"":""镜像路径（绝对路径或相对 imagesPath）""}},""required"":[""name"",""lun"",""start"",""end"",""size"",""file""],""additionalProperties"":false}";

        public static IReadOnlyList<ToolDefinition> Tools { get; } = BuildTools();

        private static List<ToolDefinition> BuildTools() => new()
        {
            // ═══════════════ Device / basics ═══════════════
            Def("device_status",
                "读取当前 ADB 设备的详细状态（连接类型、序列号、机型、Android 版本、解锁状态、存储/内存/电池/CPU 等信息）。无参数。",
                "device.refresh", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            Def("device_reboot",
                "重启设备。mode 取值：system（重启系统）、bootloader（进 fastboot）、recovery（恢复模式）、edl（进 EDL 刷机模式）。为兼容旧调用，也接受 reboot / reboot bootloader / reboot recovery / reboot edl 形式。",
                "device.reboot", @"{
                  ""type"":""object"",""properties"":{
                    ""mode"":{""type"":""string"",""enum"":[""system"",""bootloader"",""recovery"",""edl"",""reboot"",""reboot bootloader"",""reboot recovery"",""reboot edl""],""description"":""重启模式，推荐 system / bootloader / recovery / edl""}},
                  ""required"":[""mode""],""additionalProperties"":false}"),

            Def("device_list",
                "列出当前连接的 ADB 与 Fastboot 串口列表（只读，不执行任何设备操作）。无参数。返回 { adb: [...], fastboot: [...] }。",
                "device.list", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            Def("notice_fetch",
                "拉取主页公告条订阅内容（只读）。无参数。返回 { ok, items: [{ text, url }] }；拉取失败时 items 为空数组，不报错。",
                "notice.fetch", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            Def("tool_paths",
                "返回应用内置工具路径：adb.exe、fastboot.exe、EDL Tools 目录（内置 lsusb.exe，fh_loader.exe 与 QSaharaServer.exe 需自备）。无参数。",
                "tool.paths", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            Def("open_external_url",
                "用系统默认浏览器打开指定 URL（url 必填）。",
                "shell.openExternal", @"{
                  ""type"":""object"",""properties"":{
                    ""url"":{""type"":""string"",""description"":""要打开的网址""}},
                  ""required"":[""url""],""additionalProperties"":false}"),

            Def("downgrade_package_metadata",
                "读取云端降级包的 OTA metadata（机型/代号/安卓版本/版本号/补丁级别，只读，不下载不刷写）。url 必填，支持魅族固件链接的 Referer 与 302 解析；读取失败返回 ok=false 与 error，不阻塞调用方。",
                "downgrade.packageMetadata", @"{
                  ""type"":""object"",""properties"":{
                    ""url"":{""type"":""string"",""description"":""云端固件包或 OTA ZIP 的下载 URL""}},
                  ""required"":[""url""],""additionalProperties"":false}",
                Idempotent: true),

            Def("exec_command",
                "执行受限 allowlist 内的命令行工具（仅 adb / fastboot / taskkill / explorer）。cmd 传程序名，不接受任意系统程序；args 为参数数组，cwd 可选且必须位于程序目录内；confirm 为破坏性操作确认词。adb pull/push 会校验本地路径并拒绝覆盖已有文件；adb install 家族（install、install-multiple、install-multi-package、install-create、install-commit、install-abandon 及其它 install-* 变体）、adb uninstall、restore 一律拒绝，必须走专用入口；adb shell/exec-out 仅允许受限白名单，其中 adb shell pm uninstall 是唯一写路径，必须携带 ADB-UNINSTALL。返回 { code, out, err }。⚠️ 高危：参数会直接传给目标进程。",
                "cmd.exec", @"{
                  ""type"":""object"",""properties"":{
                    ""cmd"":{""type"":""string"",""description"":""allowlist 内的程序名：adb / fastboot / taskkill / explorer""},
                    ""args"":{""type"":""array"",""items"":{""type"":""string""},""description"":""命令行参数""},
                    ""cwd"":{""type"":""string"",""description"":""工作目录（可选，必须位于程序目录内）""},
                    ""confirm"":{""type"":""string"",""description"":""破坏性操作确认词：fastboot flash/flash:raw 为 FLASH-BOOT，erase 为 ERASE，解锁/回锁为 BL-UNLOCK/BL-LOCK，set_active 为 SWITCH-SLOT，wipe 为 WIPE-DATA，adb sideload 为 SIDELOAD，adb shell pm uninstall 为 ADB-UNINSTALL，其它破坏性 adb shell/exec-out 为 ADB-SHELL""}},
                  ""required"":[""cmd"",""args""],""additionalProperties"":false}",
                Destructive: true),

            // ═══════════════ ROM zone ═══════════════
            Def("rom_list_series",
                "查询 ROM 资源库的机型系列列表。packageType：full（正式包，默认）/ afterSales（售后包）；brand 为品牌（如 oppo / oneplus / realme），留空返回全部。",
                "rom.series", @"{
                  ""type"":""object"",""properties"":{
                    ""packageType"":{""type"":""string"",""description"":""full 或 afterSales，默认 full""},
                    ""brand"":{""type"":""string"",""description"":""品牌，如 oppo / oneplus / realme""}},
                  ""additionalProperties"":false}",
                Idempotent: true),

            Def("rom_list_devices",
                "查询指定品牌+系列下的设备型号列表。packageType 同 rom_list_series。",
                "rom.devices", @"{
                  ""type"":""object"",""properties"":{
                    ""packageType"":{""type"":""string"",""description"":""full 或 afterSales，默认 full""},
                    ""brand"":{""type"":""string""},
                    ""series"":{""type"":""string"",""description"":""机型系列""}},
                  ""additionalProperties"":false}",
                Idempotent: true),

            Def("rom_list_versions",
                "查询指定品牌+系列+设备可用的固件版本列表。",
                "rom.versions", @"{
                  ""type"":""object"",""properties"":{
                    ""packageType"":{""type"":""string"",""description"":""full 或 afterSales，默认 full""},
                    ""brand"":{""type"":""string""},
                    ""series"":{""type"":""string""},
                    ""device"":{""type"":""string"",""description"":""设备型号""}},
                  ""additionalProperties"":false}",
                Idempotent: true),

            Def("rom_get_download_link",
                "获取指定固件的下载链接，返回 { links, requestHeaders, resolveRoute, linkOptions }。",
                "rom.downloadLink", @"{
                  ""type"":""object"",""properties"":{
                    ""packageType"":{""type"":""string"",""description"":""full 或 afterSales，默认 full""},
                    ""brand"":{""type"":""string""},
                    ""series"":{""type"":""string""},
                    ""device"":{""type"":""string""},
                    ""version"":{""type"":""string"",""description"":""固件版本号""}},
                  ""required"":[""brand"",""series"",""device"",""version""],""additionalProperties"":false}",
                Idempotent: true),

            Def("rom_lenovo_query",
                "联想机型固件查询（sn 序列号 / mtm 型号二选一），返回 { ok, items:[{name,url,note}], machine, error }。",
                "rom.lenovoQuery", @"{
                  ""type"":""object"",""properties"":{
                    ""sn"":{""type"":""string"",""description"":""设备序列号""},
                    ""mtm"":{""type"":""string"",""description"":""机型型号""}},
                  ""additionalProperties"":false}",
                Idempotent: true),

            Def("rom_launch_downloader",
                "启动外置下载器（name：neko 或 ndm）接管固件下载。",
                "rom.launchDownloader", @"{
                  ""type"":""object"",""properties"":{
                    ""name"":{""type"":""string"",""enum"":[""neko"",""ndm""]}},
                  ""required"":[""name""],""additionalProperties"":false}"),

            Def("rom_lenovo_presets",
                "联想预设机型下拉表（Y700 二代/三代/四代/五代 -> MTM），返回 { presets:[{label,mtm}] }，选中后用 mtm 调用 rom_lenovo_query。",
                "rom.lenovoPresets", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            Def("rom_repair_network",
                "把本机所有已连接物理网卡的 DNS 改为 223.5.5.5 与 1.1.1.1 并清空解析缓存，需要管理员授权（系统会弹 UAC）；确认词 NETWORK-REPAIR 必填。返回 { ok, probe, error }，probe 为 violettool.top 的解析结果，null 表示解析仍失败。",
                "rom.repairNetwork", @"{
                  ""type"":""object"",""properties"":{
                    ""confirm"":{""type"":""string"",""enum"":[""NETWORK-REPAIR""],""description"":""确认词固定填写 NETWORK-REPAIR；缺省或填错时调用被拒绝。""}},
                  ""required"":[""confirm""],""additionalProperties"":false}"),

            // ═══════════════ Offline patch ═══════════════
            Def("repair_list_series",
                "查询脱机修补目录（云端售后包）的系列列表。brand 留空返回全部。",
                "repair.catalog.series", @"{
                  ""type"":""object"",""properties"":{
                    ""brand"":{""type"":""string""}},
                  ""additionalProperties"":false}",
                Idempotent: true),

            Def("repair_list_devices",
                "查询脱机修补目录指定品牌+系列下的设备列表。",
                "repair.catalog.devices", @"{
                  ""type"":""object"",""properties"":{
                    ""brand"":{""type"":""string""},
                    ""series"":{""type"":""string""}},
                  ""additionalProperties"":false}",
                Idempotent: true),

            Def("repair_run",
                "执行脱机修补：拉取云端售后包 → 生成空 super → 等待 fastboot 刷入。长任务：立即返回 {ok:true} 后后台执行，进度/完成见 log 事件（repair.done 表示完成，repair.confirm 表示需要确认）；需确认时调用 repair_confirm 应答。",
                "repair.run", @"{
                  ""type"":""object"",""properties"":{
                    ""brand"":{""type"":""string""},
                    ""series"":{""type"":""string""},
                    ""device"":{""type"":""string""},
                    ""outDir"":{""type"":""string"",""description"":""空 super 镜像的输出目录（可选，默认工作区 SuperFix；显式传入时拒绝覆盖已有文件）""},
                    ""confirm"":{""type"":""string"",""description"":""仅在 Super 容量不一致需要豁免时填写强确认词 SUPER-MISMATCH；正常容量匹配时留空。普通继续确认不能豁免容量闸门。""}},
                  ""required"":[""brand"",""series"",""device""],""additionalProperties"":false}",
                Destructive: true),

            Def("repair_stop",
                "停止正在执行的 repair.run（取消后台任务与刷写）。",
                "repair.stop", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Destructive: true),

            Def("repair_confirm",
                "应答 repair.run 抛出的确认请求（requestId 来自 repair.confirm 事件），allow=true 继续 / false 取消。",
                "repair.confirm.resolve", @"{
                  ""type"":""object"",""properties"":{
                    ""requestId"":{""type"":""number""},
                    ""allow"":{""type"":""boolean""}},
                  ""required"":[""requestId"",""allow""],""additionalProperties"":false}"),

            // ═══════════════ Root patch / auto-root (read-only planning) ═══════════════
            Def("patch_schemes",
                "枚举脱机修补 / 全自动 ROOT 可选方案及其配套管理器 APK（显示名、文件名、上游下载地址）。只读，不执行修补。",
                "patch.schemes", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            Def("patch_plan_offline",
                "只读规划脱机修补：sourceImage 为本地 boot.img/init_boot.img，scheme 为 Alpha / KernelSU LKM / SukiSU LKM / ReSukiSU LKM / APatch / FolkPatch，kmi 为 LKM 的 android{N}-{maj}.{min}。返回目标分区、配套管理器、资源完整性与缺失清单，不执行 PE、不写设备。",
                "patch.planOffline", @"{
                  ""type"":""object"",""properties"":{
                    ""sourceImage"":{""type"":""string"",""description"":""本地 boot.img / init_boot.img 绝对路径""},
                    ""scheme"":{""type"":""string"",""description"":""Alpha / KernelSU LKM / SukiSU LKM / ReSukiSU LKM / APatch / FolkPatch""},
                    ""kmi"":{""type"":""string"",""description"":""LKM 方案 KMI，如 android14-6.1""}},
                  ""required"":[""sourceImage"",""scheme""],""additionalProperties"":false}",
                Idempotent: true),

            Def("patch_auto_root_probe",
                "只读识别当前 ADB 设备：品牌、型号、系统版本、内核版本、解析出的目标分区与 Alpha 兜底标记。不刷写、不重启。",
                "patch.autoRootProbe", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            Def("root_detect_manager",
                "只读探测设备已安装的 ROOT 管理器（/data/adb/ksud、/data/adb/apd、/data/adb/magisk.db），返回识别列表与各自模块安装命令；多管理器并存时由调用方选择后传入 module.install 的 manager。",
                "root.detectManager", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            // ═══════════════ Resumable download / download zone ═══════════════
            Def("download_engine_status",
                "查询 aria2 下载引擎是否存在及其路径。无参数。",
                "download.engineStatus", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            Def("download_start",
                "用 aria2 断点续传引擎开始下载。url 下载地址；outputDir 保存目录；split 连接数；headers 附加请求头数组（如 [\"Referer: https://example.com/\"]）；sha256 预期 SHA-256（必填，完成即校验，失败删除文件）。",
                "download.start", @"{
                  ""type"":""object"",""properties"":{
                    ""url"":{""type"":""string""},
                    ""outputDir"":{""type"":""string"",""description"":""本地保存目录""},
                    ""split"":{""type"":""number"",""minimum"":1},
                    ""headers"":{""type"":""array"",""items"":{""type"":""string""}},
                    ""sha256"":{""type"":""string"",""description"":""下载文件的预期 SHA-256（64 位十六进制）""},
                    ""maxBytes"":{""type"":""number"",""description"":""允许的最大下载体积，默认 17179869184（16 GiB），硬上限 68719476736（64 GiB）""}},
                  ""required"":[""url"",""outputDir"",""sha256""],""additionalProperties"":false}"),

            Def("download_pause",
                "暂停当前 aria2 下载任务（保留进度可续传）。无参数。",
                "download.pause", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}"),

            Def("download_zone_list",
                "查询下载专区分类下的资源列表（category：如 neko / ndm / 其他资源）。",
                "downloadZone.fetchList", @"{
                  ""type"":""object"",""properties"":{
                    ""category"":{""type"":""string""}},
                  ""required"":[""category""],""additionalProperties"":false}",
                Idempotent: true),

            Def("download_zone_launch",
                "启动下载专区的外置下载器（name：neko 或 ndm）。",
                "downloadZone.launchExe", @"{
                  ""type"":""object"",""properties"":{
                    ""name"":{""type"":""string"",""enum"":[""neko"",""ndm""]}},
                  ""required"":[""name""],""additionalProperties"":false}"),

            // ═══════════════ Screen mirroring ═══════════════
            Def("mirror_start",
                "对指定 ADB 设备启动 scrcpy 投屏窗口。serial 设备序列号；bitrateMbps 码率（如 8）；maxFps 帧率；maxSize 画面最大边长；clipboardSync 剪贴板同步；stayAwake 保持唤醒；fullscreen 全屏；topmost 置顶；captureOrientation 旋转角度(0/90/180/270)；windowWidth/Height 可选窗口尺寸。",
                "mirror.start", @"{
                  ""type"":""object"",""properties"":{
                    ""serial"":{""type"":""string""},
                    ""bitrateMbps"":{""type"":""number"",""default"":8},
                    ""maxFps"":{""type"":""number"",""default"":30},
                    ""maxSize"":{""type"":""number"",""default"":0},
                    ""windowWidth"":{""type"":""number""},
                    ""windowHeight"":{""type"":""number""},
                    ""clipboardSync"":{""type"":""boolean""},
                    ""stayAwake"":{""type"":""boolean""},
                    ""fullscreen"":{""type"":""boolean""},
                    ""topmost"":{""type"":""boolean""},
                    ""captureOrientation"":{""type"":""number"",""default"":0}},
                  ""required"":[""serial""],""additionalProperties"":false}"),

            Def("mirror_stop",
                "停止当前 scrcpy 投屏进程并释放其后台任务令牌。无参数；未在投屏时调用也返回 ok。",
                "mirror.stop", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            Def("mirror_screenshot",
                "对指定 ADB 设备截屏一次，PNG 保存到本机「图片/VioletToolBox」，设备侧临时文件随后删除；返回 { ok, path, error }。",
                "mirror.screenshot", @"{
                  ""type"":""object"",""properties"":{
                    ""serial"":{""type"":""string""}},
                  ""required"":[""serial""],""additionalProperties"":false}"),

            // ═══════════════ EDL / visible flashing (core) ═══════════════
            Def("edl_detect",
                "检测设备是否处于高通 EDL 9008 模式，返回 { port: 串口号(COMx) 或 null, error }。无参数。",
                "edl.detect", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            Def("edl_enter_firehose",
                "向 EDL 设备发送编程器建立 Firehose 会话。port 串口号（来自 edl_detect）；devprg 编程器文件路径（fh_loader 配套 .mbn）；digest 摘要文件路径（必选）；sig 签名文件路径（欧加 Firehose 必选）。",
                "edl.enterFirehose", @"{
                  ""type"":""object"",""properties"":{
                    ""port"":{""type"":""string"",""description"":""如 COM3""},
                    ""devprg"":{""type"":""string"",""description"":""设备编程器 .mbn 文件路径""},
                    ""digest"":{""type"":""string"",""description"":""摘要文件路径（必选）""},
                    ""sig"":{""type"":""string"",""description"":""签名文件 Sig *.bin 路径（欧加 Firehose 必选）""},
                    ""storage"":{""type"":""string"",""enum"":[""ufs"",""emmc""],""default"":""ufs"",""description"":""存储类型，默认 ufs""},
                    ""requireDigest"":{""type"":""boolean"",""enum"":[true],""default"":true,""description"":""MCP 固定要求摘要与签名文件；该开关仅供 GUI 兼容，不接受 false""},
                    ""verify"":{""type"":""boolean"",""enum"":[true],""default"":true,""description"":""MCP 固定执行连接与 SHA256 校验；该开关仅供 GUI 兼容，不接受 false""}},
                  ""required"":[""port"",""devprg"",""digest"",""sig""],""additionalProperties"":false}"),

            Def("edl_parse_xml",
                "解析 rawprogram XML（file、path 或 paths，返回合并后的分区列表）。",
                "edl.parseXml", @"{
                  ""type"":""object"",""properties"":{
                    ""file"":{""type"":""string"",""description"":""rawprogram*.xml 路径""},
                    ""path"":{""type"":""string"",""description"":""file 的旧别名字段（兼容旧调用）""},
                    ""paths"":{""type"":""array"",""items"":{""type"":""string""},""description"":""同目录多个 rawprogram*.xml 路径""}},
                  ""required"":[],""anyOf"":[{""required"":[""file""]},{""required"":[""path""]},{""required"":[""paths""]}],""additionalProperties"":false}",
                Idempotent: true),

            Def("edl_read_partition_table",
                "读取 EDL 设备分区表（port 串口号），返回 { name, lun, start, end, size, file } 列表。",
                "edl.readTable", @"{
                  ""type"":""object"",""properties"":{
                    ""port"":{""type"":""string"",""description"":""如 COM3""},
                    ""storage"":{""type"":""string"",""enum"":[""ufs"",""emmc""],""default"":""ufs""}},
                  ""required"":[""port""],""additionalProperties"":false}",
                Idempotent: true),

            Def("edl_backup_partitions",
                "备份 EDL 设备分区到本地。port 串口号；partitions 分区列表（元素结构参考 edl_read_partition_table 输出，必须含 {name,lun,start,end,size}，可选 file）；destDir 备份目录；exportXml 可选：备份完成后导出 rawprogram_backup.xml 清单（含 SECTOR_SIZE/digest/num_partition_sectors）。长任务：完成事件 edl.done。",
                "edl.backupPartitions", @"{
                  ""type"":""object"",""properties"":{
                    ""port"":{""type"":""string""},
                    ""partitions"":{""type"":""array"",""items"":" + PartitionItemJson + @",""description"":""分区对象数组，必须含 name/lun/start/end/size""},
                    ""destDir"":{""type"":""string""},
                    ""exportXml"":{""type"":""boolean"",""description"":""备份后导出 rawprogram_backup.xml""},
                    ""storage"":{""type"":""string"",""enum"":[""ufs"",""emmc""],""default"":""ufs""}},
                  ""required"":[""port"",""partitions"",""destDir""],""additionalProperties"":false}",
                Destructive: false),

            Def("edl_flash_partitions",
                "向 EDL 设备刷入选定分区镜像。port 串口号（可选，缺省自动探测唯一 9008）；partitions 为 {name,lun,start,end,size,file} 分区对象数组（来自 edl_read_partition_table 或 vf_load_rom_*，name/lun/start/end/size 必填）；imagesPath 可选：相对 file 的镜像根目录；protectLun5 可选；autoReboot 可选。选定刷写仅允许 boot/recovery 等引导类分区，confirm 必须传「FLASH-BOOT」；关键分区一律拒绝。长任务：完成事件 edl.done。",
                "edl.flashSelected", @"{
                  ""type"":""object"",""properties"":{
                    ""port"":{""type"":""string"",""description"":""9008 端口，可选""},
                    ""partitions"":{""type"":""array"",""items"":" + PartitionItemWithFileJson + @",""description"":""分区对象数组，必须含 name/lun/start/end/size 和 file；file 为镜像绝对路径或相对 imagesPath 的路径""},
                    ""imagesPath"":{""type"":""string"",""description"":""相对镜像文件的根目录""},
                    ""protectLun5"":{""type"":""boolean"",""description"":""跳过 userdata 分区（保护数据）""},
                    ""autoReboot"":{""type"":""boolean"",""description"":""刷完自动复位设备""},
                    ""options"":{""type"":""object"",""description"":""兼容前端嵌套选项：protectLun5 / autoReboot / formatDataAfter（刷后格式化需 confirm 追加 ERASE）""},
                    ""storage"":{""type"":""string"",""enum"":[""ufs"",""emmc""],""default"":""ufs""},
                    ""confirm"":{""type"":""string"",""const"":""FLASH-BOOT"",""description"":""破坏性确认词，必须为 FLASH-BOOT""}},
                  ""required"":[""partitions"",""confirm""],""additionalProperties"":false}",
                Destructive: true),

            Def("edl_erase_partitions",
                "擦除 EDL 设备上的分区。⚠️ 高危：擦除后数据不可恢复；关键分区（super/system/vendor/GPT/引导/基带等）一律拒绝。partitions 为 {name,lun,start,end,size} 分区对象数组。confirm 必须传确认词「ERASE」。",
                "edl.erasePartitions", @"{
                  ""type"":""object"",""properties"":{
                    ""port"":{""type"":""string""},
                    ""partitions"":{""type"":""array"",""items"":" + PartitionItemJson + @",""description"":""分区对象数组，必须含 name/lun/start/end/size""},
                    ""confirm"":{""type"":""string"",""const"":""ERASE"",""description"":""破坏性确认词，必须为 ERASE""},
                    ""storage"":{""type"":""string"",""enum"":[""ufs"",""emmc""],""default"":""ufs""}},
                  ""required"":[""port"",""partitions"",""confirm""],""additionalProperties"":false}",
                Destructive: true),

            Def("edl_flash_rom",
                "整包刷写 ROM（firehose 全量刷写）。devprg 编程器路径；digest 摘要文件（必选）；sig 签名文件（欧加 Firehose 必选）；partitions 分区对象数组 {name,lun,start,end,size,file}（name/lun/start/end/size 必填）；port 可选（缺省自动探测 9008）；protectLun5 可选：跳过 userdata；skipPatch 可选：跳过 Patch XML 阶段；autoReboot 可选：刷完自动复位；xmls 可选：Patch XML 文件路径数组；imagesPath 可选：镜像目录（skipPatch=false 且提供 xmls 时用于应用 Patch）。长任务：进度/完成走 log 事件，可用 edl_stop 中断。",
                "edl.flashRom", @"{
                  ""type"":""object"",""properties"":{
                    ""devprg"":{""type"":""string""},
                    ""digest"":{""type"":""string"",""description"":""摘要文件路径（必选）""},
                    ""sig"":{""type"":""string"",""description"":""签名文件 Sig *.bin 路径（欧加 Firehose 必选）""},
                    ""port"":{""type"":""string"",""description"":""可选，缺省自动探测""},
                    ""partitions"":{""type"":""array"",""items"":" + PartitionItemWithFileJson + @",""description"":""分区对象数组，必须含 name/lun/start/end/size 和 file""},
                    ""protectLun5"":{""type"":""boolean"",""description"":""跳过 userdata 分区（保护数据）""},
                    ""skipPatch"":{""type"":""boolean"",""description"":""跳过 Patch XML 阶段""},
                    ""autoReboot"":{""type"":""boolean"",""description"":""刷完自动复位设备""},
                    ""requireDigest"":{""type"":""boolean"",""enum"":[true],""default"":true,""description"":""MCP 固定要求摘要文件；该开关仅供 GUI 兼容，不接受 false""},
                    ""verify"":{""type"":""boolean"",""enum"":[true],""default"":true,""description"":""MCP 固定执行连接与 SHA256 校验；该开关仅供 GUI 兼容，不接受 false""},
                    ""options"":{""type"":""object"",""description"":""兼容前端嵌套选项：protectLun5 / skipPatch / autoReboot""},
                    ""xmls"":{""type"":""array"",""items"":{""type"":""string""},""description"":""Patch XML 文件路径""},
                    ""imagesPath"":{""type"":""string"",""description"":""镜像目录，应用 Patch 用""},
                    ""expectedProduct"":{""type"":""string"",""description"":""含 boot/vbmeta/super 等引导/系统分区且设备项目号不可读时必填，用于与设备/包内项目号比对""},
                    ""storage"":{""type"":""string"",""enum"":[""ufs"",""emmc""],""default"":""ufs""},
                    ""confirm"":{""type"":""string"",""const"":""FLASH-ROM"",""description"":""破坏性确认词，必须为 FLASH-ROM""}},
                  ""required"":[""devprg"",""digest"",""sig"",""partitions"",""confirm""],""additionalProperties"":false}",
                Destructive: true),

            Def("edl_stop",
                "中断当前 EDL 长任务（刷写/备份/擦除）。无参数。",
                "edl.stop", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}"),

            Def("edl_factory_reset",
                "EDL 恢复出厂设置：擦除 userdata/metadata/frp 后复位设备。port 为 9008 端口（可选，缺省自动探测）；storage 为 ufs 或 emmc（可选，默认 ufs）。confirm 必须传确认词「RESET」。长任务：进度/日志走事件。",
                "edl.factoryReset", @"{
                  ""type"":""object"",""properties"":{
                    ""port"":{""type"":""string"",""description"":""9008 端口，可选""},
                    ""storage"":{""type"":""string"",""enum"":[""ufs"",""emmc""],""description"":""存储类型，默认 ufs""},
                    ""confirm"":{""type"":""string"",""const"":""RESET"",""description"":""破坏性确认词，必须为 RESET""}},
                  ""required"":[""confirm""],""additionalProperties"":false}",
                Destructive: true),

            Def("edl_backup_gpt",
                "EDL 备份 GPT 分区：读取分区表中所有 gpt 相关分区（gpt/gpt_both/gpt_main/gpt_backup）到 destDir 下 Violet_gpt_backup_<时间戳>/ 目录。storage 为 ufs 或 emmc（可选，默认 ufs）。长任务：进度/日志走事件。",
                "edl.backupGpt", @"{
                  ""type"":""object"",""properties"":{
                    ""port"":{""type"":""string"",""description"":""9008 端口，可选""},
                    ""storage"":{""type"":""string"",""enum"":[""ufs"",""emmc""],""description"":""存储类型，默认 ufs""},
                    ""destDir"":{""type"":""string"",""description"":""本地保存目录""}},
                  ""required"":[""destDir""],""additionalProperties"":false}",
                Idempotent: true),

            Def("edl_backup_modem_fingerprint",
                "EDL 备份基带指纹：读取 modemst1/modemst2（及 modem）分区到 destDir 下 Violet_Backup_Modem_backup_<时间戳>/ 目录。storage 为 ufs 或 emmc（可选，默认 ufs）。长任务：进度/日志走事件。",
                "edl.backupModemFingerprint", @"{
                  ""type"":""object"",""properties"":{
                    ""port"":{""type"":""string"",""description"":""9008 端口，可选""},
                    ""storage"":{""type"":""string"",""enum"":[""ufs"",""emmc""],""description"":""存储类型，默认 ufs""},
                    ""destDir"":{""type"":""string"",""description"":""本地保存目录""}},
                  ""required"":[""destDir""],""additionalProperties"":false}",
                Idempotent: true),

            Def("edl_force_oem",
                "EDL 强开 OEM 解锁：擦除 frp 分区。port 为 9008 端口（可选，缺省自动探测）；storage 为 ufs 或 emmc（可选，默认 ufs）。confirm 必须传确认词「CONFIRM-UNLOCK」。长任务：进度/日志走事件。",
                "edl.forceOem", @"{
                  ""type"":""object"",""properties"":{
                    ""port"":{""type"":""string"",""description"":""9008 端口，可选""},
                    ""storage"":{""type"":""string"",""enum"":[""ufs"",""emmc""],""description"":""存储类型，默认 ufs""},
                    ""confirm"":{""type"":""string"",""const"":""CONFIRM-UNLOCK"",""description"":""破坏性确认词，必须为 CONFIRM-UNLOCK""}},
                  ""required"":[""confirm""],""additionalProperties"":false}",
                Destructive: true),

            Def("edl_format_lun",
                "EDL 格式化指定 LUN：清零该 LUN 内分区头部并擦除主备 GPT。port 为 9008 端口（可选）；lun 为 LUN 编号；storage 为 ufs 或 emmc（可选，默认 ufs）。⚠️ 高危不可逆：confirm 必须传确认词「FORMAT-LUN<n>」（如 FORMAT-LUN0）。请提前备份。长任务：进度/日志走事件。",
                "edl.formatLun", @"{
                  ""type"":""object"",""properties"":{
                    ""port"":{""type"":""string"",""description"":""9008 端口，可选""},
                    ""storage"":{""type"":""string"",""enum"":[""ufs"",""emmc""],""description"":""存储类型，默认 ufs""},
                    ""lun"":{""type"":""string"",""description"":""要格式化的 LUN 编号，如 0""},
                    ""confirm"":{""type"":""string"",""description"":""破坏性确认词，必须为 FORMAT-LUN<编号>，如 FORMAT-LUN0""}},
                  ""required"":[""lun"",""confirm""],""additionalProperties"":false}",
                Destructive: true),

            Def("edl_ocdt_analyze",
                "本地离线分析 OPLUS TDCO/OCDT 镜像：校验魔数/长度/头偏移，解密 geyixue 配置，解析项目号、变体、文件类型、匹配机型与 OSIG 信息。不访问设备、不联网。input 为 OCDT 镜像文件路径。",
                "edl.ocdt.analyze", @"{
                  ""type"":""object"",""properties"":{
                    ""input"":{""type"":""string"",""description"":""OCDT/TDCO 镜像文件路径""},
                    ""file"":{""type"":""string"",""description"":""input 的旧别名字段（兼容旧调用）""}},
                  ""required"":[""input""],""additionalProperties"":false}",
                Idempotent: true),

            Def("edl_ocdt_generate",
                "本地离线生成 OCDT 镜像（不访问设备、不联网）：projId 数字项目号（1–65535）；size 为 8mb（MTK）或 128kb（高通，默认）；variant 为 standard/fill02/geyixue_fill/mixed_projid；strId 可选字符串项目号（命中内置 SPECIAL_CONFIG_DB 时使用模板配置）；osigFile 可选 OSIG 备份文件；destDir 输出目录（受路径白名单约束）。",
                "edl.ocdt.generate", @"{
                  ""type"":""object"",""properties"":{
                    ""projId"":{""type"":""integer"",""description"":""数字项目号 1–65535""},
                    ""size"":{""type"":""string"",""enum"":[""8mb"",""128kb""],""default"":""128kb"",""description"":""镜像规格：8mb MTK / 128kb 高通""},
                    ""variant"":{""type"":""string"",""enum"":[""standard"",""fill02"",""geyixue_fill"",""mixed_projid""],""default"":""standard""},
                    ""strId"":{""type"":""string"",""description"":""可选字符串项目号（如 LE2100），命中模板配置库""},
                    ""osigFile"":{""type"":""string"",""description"":""可选 OSIG 备份文件（8mb 旧款 MTK 用）""},
                    ""destDir"":{""type"":""string"",""description"":""输出目录（受路径白名单约束）""}},
                  ""required"":[""projId"",""destDir""],""additionalProperties"":false}",
                Idempotent: true),

            Def("edl_export_logs",
                "把本次会话的界面日志与底层通信日志本地打包为 zip（不上报、不联网）。destDir 为用户选择的保存目录（受路径白名单约束）；返回 zip 路径与行数统计。",
                "edl.exportLogs", @"{
                  ""type"":""object"",""properties"":{
                    ""destDir"":{""type"":""string"",""description"":""zip 保存目录（受路径白名单约束）""}},
                  ""required"":[""destDir""],""additionalProperties"":false}",
                Idempotent: true),

            Def("twrp_read_table",
                "TWRP Recovery 模式读取分区表：su 后枚举 /dev/block/by-name 与 bootdevice/by-name，返回分区名列表。无参数。",
                "twrp.readTable", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            Def("twrp_backup_partition",
                "TWRP 模式回读分区：partition 为分区名；destDir 为本地保存目录（输出 <partition>.img）。长任务：进度/日志走事件。",
                "twrp.backupPartition", @"{
                  ""type"":""object"",""properties"":{
                    ""partition"":{""type"":""string"",""description"":""分区名，如 boot / super""},
                    ""destDir"":{""type"":""string"",""description"":""本地保存目录""}},
                  ""required"":[""partition"",""destDir""],""additionalProperties"":false}",
                Idempotent: true),

            Def("twrp_write_partition",
                "TWRP 模式写入分区：partition 为分区名；file 为本地镜像文件路径。⚠️ 关键分区（super/system/vendor/GPT/引导/基带等）拒绝写入；boot/recovery 等可写分区 confirm 必须传「FLASH-BOOT」。长任务：进度/日志走事件。",
                "twrp.writePartition", @"{
                  ""type"":""object"",""properties"":{
                    ""partition"":{""type"":""string"",""description"":""分区名，如 boot""},
                    ""file"":{""type"":""string"",""description"":""本地镜像文件""},
                    ""confirm"":{""type"":""string"",""const"":""FLASH-BOOT"",""description"":""破坏性确认词，必须为 FLASH-BOOT""}},
                  ""required"":[""partition"",""file"",""confirm""],""additionalProperties"":false}",
                Destructive: true),

            Def("twrp_erase_partition",
                "TWRP 模式整分区擦除：partition 为分区名。整分区清零，不可恢复。⚠️ 关键/引导分区（boot/system/super/GPT 等）一律拒绝；userdata/metadata/frp/cache/misc/persist/ddr 等可擦分区 confirm 必须传分区名本身。长任务：进度/日志走事件。",
                "twrp.erasePartition", @"{
                  ""type"":""object"",""properties"":{
                    ""partition"":{""type"":""string"",""description"":""分区名，如 userdata""},
                    ""confirm"":{""type"":""string"",""description"":""破坏性确认词，必须与分区名一致，如 userdata""}},
                  ""required"":[""partition"",""confirm""],""additionalProperties"":false}",
                Destructive: true),

            // ═══════════════ Visible flashing ═══════════════
            Def("vf_load_rom_folder",
                "加载 ROM 解包目录（dir）：自动定位 images 目录并列出 rawprogram XML，返回 { romPath, imagesPath, isThirdParty, xmlFiles }。",
                "vf.loadRomFolder", @"{
                  ""type"":""object"",""properties"":{
                    ""dir"":{""type"":""string"",""description"":""ROM 目录""}},
                  ""required"":[""dir""],""additionalProperties"":false}",
                Idempotent: true),

            Def("vf_load_rom_file",
                "加载加密 ROM 文件并自动解密（file 为 .ofp 或 .ops），随后合并 super 分区、列出 XML，返回同 vf_load_rom_folder。长任务：进度走 log 事件。",
                "vf.loadRomFile", @"{
                  ""type"":""object"",""properties"":{
                    ""file"":{""type"":""string"",""description"":"".ofp / .ops 文件路径""}},
                  ""required"":[""file""],""additionalProperties"":false}",
                Destructive: false),

            Def("vf_parse_script",
                "解析小米 flash_all*.bat 线刷脚本（只读）：抽取 fastboot flash/erase/set_active 步骤，逐条标注分区名合法性、镜像存在性与受控闸门拒绝原因；slotA 为 true 时把 _ab 分区名映射为 _a。返回步骤清单与脚本信号，不执行任何设备命令。",
                "vf.parseScript", @"{
                  ""type"":""object"",""properties"":{
                    ""file"":{""type"":""string"",""description"":"".bat / .cmd 脚本绝对路径""},
                    ""slotA"":{""type"":""boolean"",""default"":false,""description"":""Slot A 精简模式：_ab 分区名映射为 _a""}},
                  ""required"":[""file""],""additionalProperties"":false}",
                Idempotent: true),

            // ═══════════════ Ouga fastboot flash ═══════════════
            Def("ouga_detect",
                "检测 ADB 设备（欧加线刷用），返回 { serials: string[] }。无参数。",
                "ouga.detect", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            Def("ouga_load_image_folder",
                "加载线刷镜像目录（dir），返回分区列表 [{ name, file, size, selected }]。",
                "ouga.loadImageFolder", @"{
                  ""type"":""object"",""properties"":{
                    ""dir"":{""type"":""string"",""description"":""镜像目录""}},
                  ""required"":[""dir""],""additionalProperties"":false}",
                Idempotent: true),

            Def("ouga_load_aftersales_folder",
                "加载售后线刷包目录（dir，含 payload.bin），返回分区列表。",
                "ouga.loadAfterSalesFolder", @"{
                  ""type"":""object"",""properties"":{
                    ""dir"":{""type"":""string""}},
                  ""required"":[""dir""],""additionalProperties"":false}",
                Idempotent: true),

            Def("ouga_unpack_payload",
                "解包欧加线刷 payload.bin（payload 为本地 payload.bin 路径）。解包输出固定到应用 images 目录。长任务：完成事件 ouga.done。",
                "ouga.unpackPayload", @"{
                  ""type"":""object"",""properties"":{
                    ""payload"":{""type"":""string"",""description"":""payload.bin 路径""},
                    ""scheme"":{""type"":""string"",""description"":""提取方案：all 或逗号分隔的分区名列表（可选，默认 all）""}},
                  ""required"":[""payload""],""additionalProperties"":false}"),

            Def("ouga_flash_start",
                "欧加/OPPO 设备 Fastboot 线刷整包。dir 线刷包目录（必填）；partitions 分区对象数组 [{name,file}]（必填）；mode 刷写模式：Normal 正常逐分区、Ab A/B双槽刷写、Force 强力线刷（修复Super：删除并重建 super 逻辑分区）、PureFastbootd 纯FBD（仅刷 FastbootD 可刷分区）；expectedProduct 期望机型代号：含 boot/init_boot/vendor_boot/dtbo/vbmeta/vbmeta_system/vbmeta_vendor/super，或 abl/xbl/tz/bootloader 等引导/系统分区的整包必填，须与 fastboot getvar product 一致，仅纯用户数据分区包（userdata/metadata/cache 等）可省略；fbdMode 先重启到 fastbootd；clearData 刷后清空数据；autoReboot 刷后自动重启；partitionTableValidation 刷前校验分区镜像完整性；autoBrickRecovery 售后包全自动救砖（强制 fastbootd + 自动重启）。⚠️ 整机刷写覆盖关键分区：confirm 必须传确认词「OUGA-FLASH」。长任务：完成事件 ouga.done。",
                "ouga.flashStart", @"{
                  ""type"":""object"",""properties"":{
                    ""mode"":{""type"":""string"",""enum"":[""Normal"",""Ab"",""Force"",""PureFastbootd""]},
                    ""dir"":{""type"":""string""},
                    ""expectedProduct"":{""type"":""string"",""pattern"":""^[A-Za-z0-9_-]{1,64}$"",""description"":""期望机型代号。含 boot/init_boot/vendor_boot/dtbo/vbmeta/super 或 abl/xbl/tz/bootloader 等引导/系统分区的整包必填，须与 fastboot getvar product 一致（大小写不敏感）；仅纯用户数据分区包（userdata/metadata/cache 等）可省略""},
                    ""clearData"":{""type"":""boolean"",""default"":false},
                    ""autoReboot"":{""type"":""boolean"",""default"":false},
                    ""fbdMode"":{""type"":""boolean"",""default"":false},
                    ""partitionTableValidation"":{""type"":""boolean"",""default"":false},
                    ""autoBrickRecovery"":{""type"":""boolean"",""default"":false},
                    ""aftersalesMode"":{""type"":""string"",""enum"":[""fb"",""fbd"",""brick""],""description"":""售后包显式三态：fb 普通 Fastboot、fbd FastbootD、brick 全自动救砖；与旧布尔开关互斥，后端按此分派""},
                    ""partitions"":{""type"":""array"",""items"":{""type"":""object""}},
                    ""confirm"":{""type"":""string"",""const"":""OUGA-FLASH"",""description"":""破坏性确认词，必须为 OUGA-FLASH""}},
                  ""required"":[""mode"",""dir"",""partitions"",""confirm""],""additionalProperties"":false}",
                Destructive: true),

            Def("ouga_cancel",
                "取消当前 ouga 长任务（解包 / 线刷 / 云解包）。无参数；无活动任务时返回 ok=false、cancelled=false，不抛异常。任务是否真正停止仍以 ouga.done 完成事件为准。",
                "ouga.cancel", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            Def("ouga_arb_check",
                "只读 ARB 熔断检测：mode=device 经 ADB root 回读 xbl_config 解析设备 ARB 索引；mode=image 解析本地 xbl_config 镜像文件（image 路径）。返回 deviceArb / firmwareArb / risk 与三行结论。只读，不写入任何 ARB 相关分区。",
                "ouga.arbCheck", @"{
                  ""type"":""object"",""properties"":{
                    ""mode"":{""type"":""string"",""enum"":[""device"",""image""],""default"":""device"",""description"":""device 回读当前设备，image 解析本地镜像""},
                    ""image"":{""type"":""string"",""description"":""本地 xbl_config 镜像路径（mode=image 时使用）""}},
                  ""additionalProperties"":false}",
                Idempotent: true),

            // ═══════════════ Downgrade assistant ═══════════════
            Def("downgrade_run",
                "执行系统降级流程。downloadDir 下载目录（必填，必须是安全的用户输出目录）；port 设备端口（默认 8500）；pkgIndex 降级包索引（默认 0）；queryOnly 仅查询；pushOnlyFile 仅推送指定文件；apkPath 可选降级 APK；installApkBeforeQuery 查询前先安装 APK（不能与 queryOnly=true 同时使用）。⚠️ 实际降级刷写时 confirm 必须传确认词「DOWNGRADE」（queryOnly 查询场景可传任意值）。长任务：进度/完成走 log 事件。",
                "downgrade.run", @"{
                  ""type"":""object"",""properties"":{
                    ""port"":{""type"":""number"",""default"":8500},
                    ""pkgIndex"":{""type"":""number"",""default"":0},
                    ""downloadDir"":{""type"":""string""},
                    ""queryOnly"":{""type"":""boolean"",""default"":false},
                    ""pushOnlyFile"":{""type"":""string""},
                    ""apkPath"":{""type"":""string""},
                    ""installApkBeforeQuery"":{""type"":""boolean"",""default"":false},
                    ""confirm"":{""type"":""string"",""const"":""DOWNGRADE"",""description"":""破坏性确认词，实际降级刷写时必须为 DOWNGRADE""}},
                  ""required"":[""downloadDir"",""confirm""],""additionalProperties"":false}",
                Destructive: true),

            Def("downgrade_cancel",
                "取消当前降级助手长任务。无参数；无活动任务时返回 ok=false、cancelled=false，不抛异常。任务是否真正停止仍以降级完成事件为准。",
                "downgrade.cancel", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            // ═══════════════ Payload offline patch ═══════════════
            Def("payload_parse",
                "解析 payload.bin 或通用 zip（input 路径），返回 { ok, isGenericZip, partitions, metadata, error }。",
                "payload.parse", @"{
                  ""type"":""object"",""properties"":{
                    ""input"":{""type"":""string"",""description"":""payload.bin / zip 路径""}},
                  ""required"":[""input""],""additionalProperties"":false}",
                Idempotent: true),

            Def("payload_extract",
                "从 payload.bin 解包指定分区镜像。input 输入文件；outDir 输出目录；names 分区名数组（如 [\"boot\",\"dtbo\"]）。长任务：完成事件 payload.done。",
                "payload.extract", @"{
                  ""type"":""object"",""properties"":{
                    ""input"":{""type"":""string""},
                    ""outDir"":{""type"":""string""},
                    ""names"":{""type"":""array"",""items"":{""type"":""string""}}},
                  ""required"":[""input"",""outDir"",""names""],""additionalProperties"":false}"),

            Def("payload_cancel",
                "取消进行中的 payload 解包/提取。无参数。",
                "payload.cancel", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}"),

            // ═══════════════ Module zone ═══════════════
            Def("module_hidden_root",
                "为设备构建隐藏 ROOT 环境：zipPath 为本地隐藏环境资源包（.7z 文件，必须已存在）；schemes 注入方案数组（如 sukiSu/magisk）；extraLsp 附加 LSPosed；rescueModule 生成救援模块。该操作会修改系统模块并重启设备，confirm 必须传「HIDDEN-ROOT」。长任务：完成事件 module.done。",
                "module.hiddenRoot", @"{
                  ""type"":""object"",""properties"":{
                    ""zipPath"":{""type"":""string"",""description"":""本地隐藏环境资源包 .7z 路径（必须存在）""},
                    ""schemes"":{""type"":""array"",""items"":{""type"":""string""}},
                    ""extraLsp"":{""type"":""boolean"",""default"":false},
                    ""extraSusfs"":{""type"":""boolean"",""default"":false},
                    ""rescueModule"":{""type"":""boolean"",""default"":false},
                    ""confirm"":{""type"":""string"",""const"":""HIDDEN-ROOT"",""description"":""破坏性确认词，必须为 HIDDEN-ROOT""}},
                  ""required"":[""zipPath"",""schemes"",""confirm""],""additionalProperties"":false}",
                Destructive: true),

            Def("module_download_package",
                "返回隐藏 ROOT 依赖资源包（蓝奏云分享页）的下载地址，无需参数，固定返回 V7.0 包链接。",
                "module.downloadPackage", @"{
                  ""type"":""object"",""properties"":{},
                  ""additionalProperties"":false}"),

            Def("module_install_detect_apps",
                "安装隐藏 ROOT 检测规避所需的应用（apps 为应用标识数组）。该操作会静默安装 APK，confirm 必须传「INSTALL-DETECT」。长任务：完成事件 module.done。",
                "module.installDetectApps", @"{
                  ""type"":""object"",""properties"":{
                    ""apps"":{""type"":""array"",""items"":{""type"":""string""}},
                    ""confirm"":{""type"":""string"",""const"":""INSTALL-DETECT"",""description"":""破坏性确认词，必须为 INSTALL-DETECT""}},
                  ""required"":[""apps"",""confirm""],""additionalProperties"":false}",
                Destructive: true),

            Def("module_install",
                "安装本地模块 zip 到设备（files 为 zip 路径数组）。自动探测 ROOT 管理器并分派 ksud/apd/magisk 命令；多管理器并存时传 manager 指定选择。install 会调用 su，confirm 必须传「MODULE-INSTALL」。长任务：完成事件 module.done。",
                "module.install", @"{
                  ""type"":""object"",""properties"":{
                    ""files"":{""type"":""array"",""items"":{""type"":""string""}},
                    ""manager"":{""type"":""string"",""description"":""多管理器并存时用户选择的管理器标签（KernelSU/SukiSU Ultra、APatch、Magisk）""},
                    ""confirm"":{""type"":""string"",""const"":""MODULE-INSTALL"",""description"":""破坏性确认词，必须为 MODULE-INSTALL""}},
                  ""required"":[""files"",""confirm""],""additionalProperties"":false}",
                Destructive: true),

            Def("module_cancel",
                "取消当前模块专区长任务（隐藏 ROOT / 检测应用安装 / 模块安装）。无参数；无活动任务时返回 ok=false、cancelled=false，不抛异常。任务是否真正停止仍以 module.done 完成事件为准。",
                "module.cancel", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            // ═══════════════ Backup / transfer / app management ═══════════════
            Def("contacts_export_vcf",
                "导出设备通讯录到本地 VCF 文件（savePath 输出路径，不能覆盖已有文件），返回 { ok, count, error }。confirm 必须传「CONTACTS-EXPORT」。",
                "contacts.exportVcf", @"{
                  ""type"":""object"",""properties"":{
                    ""savePath"":{""type"":""string""},
                    ""confirm"":{""type"":""string"",""const"":""CONTACTS-EXPORT"",""description"":""确认词，必须为 CONTACTS-EXPORT""}},
                  ""required"":[""savePath"",""confirm""],""additionalProperties"":false}",
                Destructive: true),

            Def("transfer_push",
                "ADB 推送本地文件到设备。local 本地路径；remote 设备目标路径（如 /sdcard/Download/x.zip）。confirm 必须传「ADB-TRANSFER」。长任务：完成事件 transfer.done。",
                "transfer.push", @"{
                  ""type"":""object"",""properties"":{
                    ""local"":{""type"":""string""},
                    ""remote"":{""type"":""string""},
                    ""confirm"":{""type"":""string"",""const"":""ADB-TRANSFER"",""description"":""确认词，必须为 ADB-TRANSFER""}},
                  ""required"":[""local"",""remote"",""confirm""],""additionalProperties"":false}",
                Destructive: true),

            Def("transfer_pull",
                "ADB 从设备拉取文件到本地目录。remote 设备路径；destDir 本地目标目录。长任务：完成事件 transfer.done。",
                "transfer.pull", @"{
                  ""type"":""object"",""properties"":{
                    ""remote"":{""type"":""string""},
                    ""destDir"":{""type"":""string""}},
                  ""required"":[""remote"",""destDir""],""additionalProperties"":false}"),

            Def("fs_root_probe",
                "探测当前 ADB 设备是否授予 ROOT（su -c id，识别 uid=0(root)）。探测失败降级为非 root，不抛异常。返回 { ok, root, detail }。",
                "fs.rootProbe", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            Def("fs_list",
                "列出设备指定目录下的一级条目（目录优先，含名称/路径/是否目录/修改时间/模式/扩展名/是否可预览）。path 为绝对设备路径；root 为 true 时经 su 浏览根目录，未授权时返回 reason=no-root。",
                "fs.list", @"{
                  ""type"":""object"",""properties"":{
                    ""path"":{""type"":""string""},
                    ""root"":{""type"":""boolean"",""default"":false}},
                  ""required"":[""path""],""additionalProperties"":false}",
                Idempotent: true),

            Def("fs_create",
                "在设备指定目录下新建文件或文件夹。parent 父目录；name 单段名称（后端二次校验，拒绝 . .. 路径分隔符与 shell 元字符）；kind 为 file 或 dir；root 为 true 时经 su 创建。confirm 必须传「ADB-TRANSFER」。",
                "fs.create", @"{
                  ""type"":""object"",""properties"":{
                    ""parent"":{""type"":""string""},
                    ""name"":{""type"":""string""},
                    ""kind"":{""type"":""string"",""enum"":[""file"",""dir""]},
                    ""root"":{""type"":""boolean"",""default"":false},
                    ""confirm"":{""type"":""string"",""const"":""ADB-TRANSFER"",""description"":""确认词，必须为 ADB-TRANSFER""}},
                  ""required"":[""parent"",""name"",""kind"",""confirm""],""additionalProperties"":false}",
                Destructive: true),

            Def("fs_delete",
                "删除设备上的单个文件或目录。parent 父目录；name 单段名称；recursive 为 true 时允许递归删除目录（文件忽略该参数）；root 为 true 时经 su 删除。受保护系统路径（/、/system、/data/adb、/vendor 等）一律拒绝。confirm 必须传「FS-DELETE」。",
                "fs.delete", @"{
                  ""type"":""object"",""properties"":{
                    ""parent"":{""type"":""string""},
                    ""name"":{""type"":""string""},
                    ""recursive"":{""type"":""boolean"",""default"":false},
                    ""root"":{""type"":""boolean"",""default"":false},
                    ""confirm"":{""type"":""string"",""const"":""FS-DELETE"",""description"":""确认词，必须为 FS-DELETE""}},
                  ""required"":[""parent"",""name"",""confirm""],""additionalProperties"":false}",
                Destructive: true),

            Def("fs_preview",
                "预览设备上的图片文件（jpg/jpeg/png/bmp/gif）。先 stat 大小，超过 4 MiB 直接拒绝并提示改用拉取到本地；小图经 exec-out cat 读取后以 base64 JSON 返回。path 为绝对设备路径。",
                "fs.preview", @"{
                  ""type"":""object"",""properties"":{
                    ""path"":{""type"":""string""}},
                  ""required"":[""path""],""additionalProperties"":false}",
                Idempotent: true),

            Def("app_resolve_names",
                "解析设备上已安装应用包名 → 应用名与版本，返回 [{ pkg, appName, version }]。",
                "app.resolveNames", @"{
                  ""type"":""object"",""properties"":{
                    ""packages"":{""type"":""array"",""items"":{""type"":""string""}}},
                  ""required"":[""packages""],""additionalProperties"":false}",
                Idempotent: true),

            Def("app_root_install",
                "以 root 权限静默安装 APK 到设备（apk 为本地 APK 路径）。confirm 必须传「INSTALL-ROOT」。同步执行：等待安装完成后返回 { ok:true }（无事件推送，可能耗时较长）。",
                "app.rootInstall", @"{
                  ""type"":""object"",""properties"":{
                    ""apk"":{""type"":""string""},
                    ""confirm"":{""type"":""string"",""const"":""INSTALL-ROOT"",""description"":""确认词，必须为 INSTALL-ROOT""}},
                  ""required"":[""apk"",""confirm""],""additionalProperties"":false}",
                Destructive: true),

            // ═══════════════ Basic flashing (ADB root maintenance / read-back / GPT backup / Xiaomi flash) ═══════════════
            Def("basic_adb_exec",
                "在 ADB 设备上执行 shell 命令并同步返回输出。只读白名单：getprop、ls、cat、id、whoami、uname、df、dumpsys、stat、content query；settings 仅 get/list；wm 仅 size/density；service 仅 list；pm 仅 list/path/dump/uninstall（uninstall 需一个合法包名，是本工具唯一的设备写入路径）。command 中出现 ; & | $ 反引号 < > 换行/回车或反斜杠会被拒绝。root 为 true 时优先 su 再退化为 adb root（失败报错）。返回 { ok, out }。",
                "basic.adbExec", @"{
                  ""type"":""object"",""properties"":{
                    ""command"":{""type"":""string"",""description"":""shell 命令，如 getprop ro.product.model""},
                    ""root"":{""type"":""boolean"",""default"":false,""description"":""是否以 root 权限执行""},
                    ""confirm"":{""type"":""string"",""description"":""执行 pm uninstall 卸载应用时传 ADB-UNINSTALL；只读查询可留空""}},
                  ""required"":[""command""],""additionalProperties"":false}",
                Destructive: true),

            Def("basic_fix_adb",
                "重启 ADB 服务（kill-server → start-server）并重新枚举设备，用于修复 ADB 异常/掉线。无参数，返回 { ok, out }。",
                "basic.fixAdb", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            Def("basic_switch_mtp",
                "将设备 USB 配置切换为 MTP+ADB（需 root），用于修复文件传输模式。confirm 必须传「BASIC-USB-CONFIG」。返回 { ok, out }。",
                "basic.switchMtp", @"{
                  ""type"":""object"",""properties"":{
                    ""confirm"":{""type"":""string"",""const"":""BASIC-USB-CONFIG"",""description"":""破坏性确认词，必须为 BASIC-USB-CONFIG""}},
                  ""additionalProperties"":false}",
                Destructive: true),

            Def("basic_force_usb_settings",
                "强制开启设备 USB 相关安全设置（小米 USB 安全设置等）：development_settings_enabled=1、usb_mi_debug=0、MTP+ADB（需 root）。confirm 必须传「BASIC-USB-CONFIG」。返回 { ok, out }。",
                "basic.forceUsbSettings", @"{
                  ""type"":""object"",""properties"":{
                    ""confirm"":{""type"":""string"",""const"":""BASIC-USB-CONFIG"",""description"":""破坏性确认词，必须为 BASIC-USB-CONFIG""}},
                  ""additionalProperties"":false}",
                Destructive: true),

            Def("basic_read_ddr",
                "读取设备 DDR 版本/类型信息（一加等机型，探测 getprop / proc / dmesg 多个来源，需 root）。无参数，返回 { ok, out }。",
                "basic.readDdr", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            Def("basic_read_partition",
                "ADB root 回读指定分区到本地（dd → pull）。partition 分区名（如 boot）；destDir 本地保存目录。长任务：进度走 progress 事件。",
                "basic.readPartition", @"{
                  ""type"":""object"",""properties"":{
                    ""partition"":{""type"":""string"",""description"":""分区名，如 boot / system / vendor""},
                    ""destDir"":{""type"":""string"",""description"":""本地保存目录""}},
                  ""required"":[""partition"",""destDir""],""additionalProperties"":false}"),

            Def("basic_backup_gpt",
                "ADB root 备份设备 GPT 分区表到本地（优先 by-name/gpt；无 gpt 分区时读取主 GPT 和磁盘末尾备份 GPT，输出 gpt.bin / gpt_backup.bin）。destDir 本地保存目录。长任务：进度走 progress 事件。",
                "basic.backupGpt", @"{
                  ""type"":""object"",""properties"":{
                    ""destDir"":{""type"":""string"",""description"":""本地保存目录（输出 gpt.bin）""}},
                  ""required"":[""destDir""],""additionalProperties"":false}"),

            Def("basic_xiaomi_flash",
                "小米官方线刷：dir 为刷机包目录（含 images/ 子目录的 *.img 镜像）；expectedProduct 为期望机型代号（必填，刷写前与设备 getvar product 强制比对）；clearData 是否清除数据（默认 false，保留数据时跳过 userdata/metadata/frp 镜像；clearData=true 时确认词必须含 WIPE-DATA）；lockBl 是否回锁 Bootloader（默认 false；lockBl=true 时确认词必须含 BL-LOCK）。confirm 语法：基础词 XIAOMI-FLASH，清除数据追加 WIPE-DATA，回锁追加 BL-LOCK（XIAOMI-FLASH+WIPE-DATA+BL-LOCK），显式跳过 anti 核对追加 SKIP-ARB-CHECK（XIAOMI-FLASH+SKIP-ARB-CHECK，人工担责并留审计日志）。需设备处于 fastboot 且 Bootloader 已解锁。同步返回仅表示任务已启动，最终成败由 basic.done 事件返回。",
                "basic.xiaomiFlash", @"{
                  ""type"":""object"",""properties"":{
                    ""dir"":{""type"":""string"",""description"":""刷机包目录，含 images/*.img""},
                    ""expectedProduct"":{""type"":""string"",""description"":""期望机型代号（如 casablanca），必填""},
                    ""clearData"":{""type"":""boolean"",""default"":false},
                    ""lockBl"":{""type"":""boolean"",""default"":false},
                    ""confirm"":{""type"":""string"",""description"":""破坏性确认词，可组合：基础词 XIAOMI-FLASH；清除数据追加 +WIPE-DATA；回锁追加 +BL-LOCK；显式跳过 anti 防回滚核对追加 +SKIP-ARB-CHECK（人工担责，审计留痕）""}},
                  ""required"":[""dir"",""expectedProduct"",""confirm""],""additionalProperties"":false}",
                Destructive: true),

            Def("basic_enable_diag_port",
                "强开基带调试端口：ADB root 后写入 diag,adb 相关 setprop。切换后需重插 USB。confirm 必须传「BASIC-USB-CONFIG」。",
                "basic.enableDiagPort", @"{
                  ""type"":""object"",""properties"":{
                    ""confirm"":{""type"":""string"",""const"":""BASIC-USB-CONFIG"",""description"":""破坏性确认词，必须为 BASIC-USB-CONFIG""}},
                  ""additionalProperties"":false}",
                Destructive: true),

            Def("basic_stop",
                "取消当前基础长任务（分区回读、GPT 备份、小米线刷及 TWRP 分区操作）。无参数；无活动任务时返回 ok=false，不抛异常。任务是否真正停止仍以对应 *.done 完成事件为准。",
                "basic.stop", @"{
                  ""type"":""object"",""properties"":{},""additionalProperties"":false}",
                Idempotent: true),

            // ═══════════════ Ouga cloud unpack ═══════════════
            Def("ouga_extract_partition",
                "欧加全量包云解包：source 为 http(s) 链接或本地 payload 路径；outDir 输出目录（默认 OugaWebUiImages）；scheme 为提取方案（all 全部分区，或逗号分隔的分区名列表，如 boot,init_boot）。长任务：进度走 progress 事件，完成事件 ouga.done。",
                "ouga.extractPartition", @"{
                  ""type"":""object"",""properties"":{
                    ""source"":{""type"":""string"",""description"":""全量包下载链接或本地 payload 路径""},
                    ""outDir"":{""type"":""string"",""description"":""输出目录（可选）""},
                    ""scheme"":{""type"":""string"",""description"":""提取方案：all 或 boot,init_boot 等分区名列表（可选）""},
                    ""sha256"":{""type"":""string"",""description"":""可选，64 位十六进制 SHA-256；传入时解包前校验，不传则结果带 warning""}},
                  ""required"":[""source""],""additionalProperties"":false}"),

            // ═══════════════ AVB read-only analysis ═══════════════
            // avb.sign (destructive offline re-sign) is deliberately NOT registered:
            // it requires the AVB-SIGN confirm word and runs only from the WebUI entry.
            Def("avb_analyze",
                "本地只读分析 vbmeta.img：解析 AVB0 头部与描述符区，返回主公钥位数与 SHA-256 指纹、链式分区公钥指纹、算法名、rollback index、flags，并给出旧方案 / 需改回 AOSP 签名的判定提示。不修改文件、不访问设备、不联网。",
                "avb.analyze", @"{
                  ""type"":""object"",""properties"":{
                    ""input"":{""type"":""string"",""description"":""vbmeta.img 文件路径""},
                    ""file"":{""type"":""string"",""description"":""input 的旧别名字段（兼容旧调用）""},
                    ""vbmetaPath"":{""type"":""string"",""description"":""input 的别名字段（兼容旧调用）""}},
                  ""required"":[""input""],""additionalProperties"":false}",
                Idempotent: true),
        };

        private static ToolDefinition Def(string name, string desc, string bridge, string schema,
            bool Destructive = false, bool Idempotent = false)
            => new(name, desc, bridge, schema, Destructive, Idempotent);
    }
}
