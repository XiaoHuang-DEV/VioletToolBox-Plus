# VioletToolBox MCP 工具参数速查

本文件覆盖当前全部 148 个设备与固件工具，另有 1 个事件查询工具 `violet_get_events`，合计 149 个可调用工具

使用前先阅读 [SKILL.md](../SKILL.md) 中的安全红线、刷机路径选择与事件轮询；完整场景示例见 [workflows.md](workflows.md)，确认词与错误处理见 [confirm-words.md](confirm-words.md)

约定：

- 调用时使用本表工具名（下划线形式）
- 顶层 Schema 均为 `additionalProperties: false`；未声明的参数会被丢弃或拒绝，不要依赖未列出的字段
- 带「破坏性」标记的工具必须先取得用户针对当前设备与操作的明确确认，并按 [confirm-words.md](confirm-words.md) 传入 `confirm`
- 长任务工具返回 `operationId` 后用 `violet_get_events` 轮询对应完成事件，不能仅凭调用返回成功判断刷机完成

## 工具总览

| 工具 | 说明 | 标记 |
| --- | --- | --- |
| `device_status` | 读取当前 ADB 设备的详细状态（连接类型、序列号、机型、Android 版本、解锁状态、存储/内存/电池/CPU 等信息） | 幂等/只读 |
| `device_reboot` | 重启设备；mode 取值：system（重启系统）、bootloader（进 fastboot）、recovery（恢复模式）、edl（进 EDL 刷机模式） | 破坏性 |
| `device_list` | 列出当前连接的 ADB 与 Fastboot 串口列表（只读，不执行任何设备操作）；无参数；返回 { adb: [...], fastboot: [...] } | 幂等/只读 |
| `device_select` | 选择多设备环境下后续操作使用的设备序列号；transport 区分设备池，adb（默认）或 fastboot；serial 传空字符串清除当前选择；返回 { ok, serial } | 幂等/只读 |
| `device_extra_reboot` | 发送额外的重启指令（白名单）：sideload 重启到 Sideload 模式（无需确认词）、oem-edl 通过 Fastboot 进入 EDL（confirm 必须为 OEM-EDL）、poweroff 关机（confirm 必须为 POWEROFF） | 破坏性、含确认词 |
| `device_switch_slot` | 切换 Fastboot 设备的活动 A/B 槽位：先读取 current-slot，再对相反槽位执行 set_active | 破坏性、含确认词 |
| `device_wireless_connect` | 把已通过 USB 授权调试的单台 ADB 设备切换为无线调试：执行 adb tcpip <port> 后连接 <ip>:<port> | 普通 |
| `notice_fetch` | 拉取主页公告条订阅内容（只读）；无参数；返回 { ok, items: [{ text, url }] }；拉取失败时 items 为空数组，不报错 | 幂等/只读 |
| `tool_paths` | 返回应用随包工具路径：adb.exe、fastboot.exe、EDL Tools 目录（含 lsusb.exe，fh_loader.exe 与 QSaharaServer.exe 需自备） | 幂等/只读 |
| `tool_statuses` | 返回各运行时工具（adb、fastboot、scrcpy、kptools、ksud、magiskboot）的可用性、已解析路径、来源、缺失原因与修复指引 | 幂等/只读 |
| `tool_install` | 下载并安装运行时工具（name 取 adb / fastboot / scrcpy / kptools / ksud / magiskboot）；仅 MacOS 可下载，Windows、已可用工具与无 MacOS 产物的 kptools / magiskboot 直接拒绝；返回 { ok, name, operationId, fromCache, installDirectory, resolvedPaths } | 普通 |
| `tool_install_cancel` | 取消正在进行的 tool_install 下载；无参数；无活动任务时返回 { ok: false, cancelled: false } | 幂等/只读 |
| `open_external_url` | 用系统默认浏览器打开指定 URL（url 必填） | 普通 |
| `downgrade_package_metadata` | 读取云端降级包的 OTA metadata（机型/代号/安卓版本/版本号/补丁级别，只读，不下载不刷写）；url 必填，支持魅族固件链接的 Referer 与 302 解析 | 幂等/只读 |
| `exec_command` | 执行受限 allowlist 内的命令行工具（仅 adb / fastboot / taskkill / explorer） | 破坏性、含确认词 |
| `rom_list_series` | 查询 ROM 资源库的机型系列列表；packageType：full（正式包，默认）/ afterSales（售后包） | 幂等/只读 |
| `rom_list_devices` | 查询指定品牌+系列下的设备型号列表；packageType 同 rom_list_series | 幂等/只读 |
| `rom_list_versions` | 查询指定品牌+系列+设备可用的固件版本列表 | 幂等/只读 |
| `rom_get_download_link` | 获取指定固件的下载链接，返回 { links, requestHeaders, resolveRoute, linkOptions } | 幂等/只读 |
| `rom_lenovo_query` | 联想机型固件查询（sn 序列号 / mtm 型号二选一），返回 { ok, items:[{name,url,note}], machine, error } | 幂等/只读 |
| `rom_launch_downloader` | 启动外置下载器（name：neko 或 ndm）接管固件下载 | 普通 |
| `rom_lenovo_presets` | 联想预设机型下拉表（Y700 二代/三代/四代/五代 -> MTM），返回 { presets:[{label,mtm}] }，选中后用 mtm 调用 rom_lenovo_query | 幂等/只读 |
| `rom_extract_partition` | 从云端固件包远程提取单个分区镜像到本地目录；packageType 为 full（默认）或 afterSales | 普通 |
| `rom_extract_cancel` | 取消当前 ROM 远程分区提取任务；无参数；无活动任务时也返回 ok=true；任务是否真正停止以 romExtract.done 为准 | 幂等/只读 |
| `rom_repair_network` | 把本机所有已连接物理网卡的 DNS 改为 223.5.5.5 与 1.1.1.1 并清空解析缓存，需要管理员授权（系统会弹 UAC） | 破坏性、含确认词 |
| `repair_list_series` | 查询脱机修补目录（云端售后包）的系列列表；brand 留空返回全部 | 幂等/只读 |
| `repair_list_devices` | 查询脱机修补目录指定品牌+系列下的设备列表 | 幂等/只读 |
| `repair_run` | 执行脱机修补：拉取云端售后包 → 生成空 super → 等待 fastboot 刷入；长任务：立即返回 {ok:true} 后异步执行，进度/完成见 log 事件（repair.done 表示完成，repair.confirm 表示需要确认） | 破坏性、含确认词 |
| `repair_stop` | 停止正在执行的 repair.run（取消异步任务与刷写） | 破坏性 |
| `repair_confirm` | 应答 repair.run 抛出的确认请求（requestId 来自 repair.confirm 事件），allow=true 继续 / false 取消 | 破坏性 |
| `patch_schemes` | 枚举脱机修补 / 自动 ROOT 可选方案及其配套管理器 APK（显示名、文件名、上游下载地址）；只读，不执行修补 | 幂等/只读 |
| `patch_plan_offline` | 只读规划脱机修补：sourceImage 为本地 boot.img/init_boot.img，scheme 为 Alpha / KernelSU LKM / SukiSU LKM / ReSukiSU LKM / APatch / FolkPatch，kmi 为 LKM 的 android{N}-{maj}.{min} | 幂等/只读 |
| `patch_auto_root_probe` | 只读识别当前 ADB 设备：品牌、型号、系统版本、内核版本、解析出的目标分区与 Alpha 兜底标记；不刷写、不重启 | 幂等/只读 |
| `patch_offline_run` | 执行离线修补（本地生成修补后的镜像，不写设备）：sourceImage 为本地 boot.img/init_boot.img | 普通 |
| `patch_auto_root_run` | 执行自动 ROOT 流程（仅 OnePlus 设备）；scheme 为修补方案；confirm 必须传「AUTOROOT」 | 破坏性、含确认词 |
| `patch_gki_build` | 调用随包 magiskboot 制作 GKI 内核镜像（本地文件操作，不访问设备）：bootImage 必填，kernel 可选，outputDir 必填，patchDtb 默认 true，wantInitramfs 默认 false | 普通 |
| `patch_flash_patched_image` | 把修补后的镜像刷入设备 boot 或 init_boot 分区（仅允许这两个分区；需已解锁 Bootloader 并进入 Fastboot） | 破坏性、含确认词 |
| `root_detect_manager` | 只读探测设备已安装的 ROOT 管理器（/data/adb/ksud、/data/adb/apd、/data/adb/magisk.db），返回识别列表与各自模块安装命令 | 幂等/只读 |
| `download_engine_status` | 查询 aria2 下载引擎是否存在及其路径；无参数 | 幂等/只读 |
| `download_start` | 用 aria2 断点续传引擎开始下载；url 下载地址；outputDir 保存目录，或 outputPath 指定完整保存路径（二选一） | 普通 |
| `download_pause` | 暂停当前 aria2 下载任务（保留进度可续传）；无参数 | 普通 |
| `download_zone_list` | 查询下载专区分类下的资源列表（category：如 neko / ndm / 其他资源） | 幂等/只读 |
| `download_zone_launch` | 启动下载专区的外置下载器（name：neko 或 ndm） | 普通 |
| `mirror_start` | 对指定 ADB 设备启动 scrcpy 投屏窗口；serial 设备序列号；bitrateMbps 码率（如 8） | 普通 |
| `mirror_stop` | 停止当前 scrcpy 投屏会话并释放任务令牌；无参数；未在投屏时调用也返回 ok | 幂等/只读 |
| `mirror_screenshot` | 对指定 ADB 设备截屏一次，PNG 保存到本机「图片/VioletToolBox」，设备侧暂存文件随后删除；返回 { ok, path, error } | 普通 |
| `mirror_key_event` | 向当前 ADB 设备发送受控虚拟导航按键；keycode 仅允许 3（主页）、4（返回）、187（多任务） | 普通 |
| `mirror_auto_reconnect` | 开启或关闭投屏自动重连：投屏会话结束后按已保存参数重新启动；enabled 必填；params 可选，字段同 mirror_start | 普通 |
| `mirror_auto_mirror` | 开启或关闭自动投屏：定时检查已连接且当前无投屏会话的设备并自动启动投屏；enabled 必填；params 可选，字段同 mirror_start | 普通 |
| `edl_detect` | 检测设备是否处于高通 EDL 9008 模式，返回 { port: 串口号(COMx) 或 null, error } | 幂等/只读 |
| `edl_enter_firehose` | 向 EDL 设备发送编程器建立 Firehose 会话；port 串口号（来自 edl_detect）；devprg 编程器文件路径（fh_loader 配套 .mbn） | 破坏性 |
| `edl_parse_xml` | 解析 rawprogram XML（file、path 或 paths，返回合并后的分区列表） | 幂等/只读 |
| `edl_read_partition_table` | 读取 EDL 设备分区表（port 串口号），返回 { name, lun, start, end, size, file } 列表 | 幂等/只读 |
| `edl_read_version_info` | 读取 EDL 设备分区内的 build.prop 版本信息（只读）；port 串口号；storage 为 ufs 或 emmc（默认 ufs） | 幂等/只读 |
| `edl_slot_read` | 读取 EDL 设备当前活动 A/B 槽位（只读，经 GPT 槽位元数据）；port 串口号；storage 为 ufs 或 emmc（默认 ufs） | 幂等/只读 |
| `edl_backup_partitions` | 备份 EDL 设备分区到本地；port 串口号；partitions 分区列表（元素结构参考 edl_read_partition_table 输出，必须含 {name,lun,start,end,size}，可选 file） | 普通 |
| `edl_flash_preflight` | 刷机前只读静态检查（不访问设备、不写文件、无副作用）：按 edl_flash_partitions 相同参数校验分区写入守卫、确认词语法（formatDataAfter 时需 ERASE）、分区镜像是否存在/为空/超容量/扇区对齐、固件清单完整性及 protectLun5 跳过 userdata 的提示 | 幂等/只读 |
| `edl_flash_partitions` | 向 EDL 设备刷入选定分区镜像；port 串口号（可选，缺省自动探测唯一 9008）；partitions 为 {name,lun,start,end,size,file} 分区对象数组（来自 edl_read_partition_table 或 vf_load_rom_*，name/lun/start/end/size 必填） | 破坏性、含确认词 |
| `edl_erase_partitions` | 擦除 EDL 设备上的分区；⚠️ 高危：擦除后数据不可恢复；关键分区（super/system/vendor/GPT/引导/基带等）一律拒绝 | 破坏性、含确认词 |
| `edl_flash_rom` | 整包刷写 ROM（firehose 全量刷写）；devprg 编程器路径；digest 摘要文件（必选）；sig 签名文件（欧加 Firehose 必选） | 破坏性、含确认词 |
| `edl_write_gpt` | 写入 EDL 设备 GPT（仅写主备 GPT 条目）；port 串口号；xmls 为 rawprogram XML 列表（每项可为路径字符串或 {path} 对象） | 破坏性、含确认词 |
| `edl_slot_switch` | 切换 EDL 设备的活动 A/B 槽位（修改 GPT 槽位元数据）；port 串口号；target 为 a 或 b | 破坏性、含确认词 |
| `edl_stop` | 中断当前 EDL 长任务（刷写/备份/擦除）；无参数 | 普通 |
| `edl_factory_reset` | EDL 恢复出厂设置：擦除 userdata/metadata/frp 后复位设备；port 为 9008 端口（可选，缺省自动探测） | 破坏性、含确认词 |
| `edl_backup_gpt` | EDL 备份 GPT 分区：读取分区表中所有 gpt 相关分区（gpt/gpt_both/gpt_main/gpt_backup）到 destDir 下 Violet_gpt_backup_<时间戳>/ 目录 | 幂等/只读 |
| `edl_backup_modem_fingerprint` | EDL 备份基带指纹：读取 modemst1/modemst2（及 modem）分区到 destDir 下 Violet_Backup_Modem_backup_<时间戳>/ 目录 | 幂等/只读 |
| `edl_force_oem` | EDL 强开 OEM 解锁：擦除 frp 分区；port 为 9008 端口（可选，缺省自动探测）；storage 为 ufs 或 emmc（可选，默认 ufs） | 破坏性、含确认词 |
| `edl_format_lun` | EDL 格式化指定 LUN：清零该 LUN 内分区头部并擦除主备 GPT；port 为 9008 端口（可选） | 破坏性、含确认词 |
| `edl_reboot_to_edl` | 向 EDL 设备发送 power reset 命令，使其重启后重新进入 EDL；port 串口号；storage 为 ufs 或 emmc | 普通 |
| `edl_reboot_to_recovery` | 经 ADB root 向 misc 写入固定 2048 字节恢复命令镜像并重启到 Recovery（写入前备份原 misc、写入后回读校验，不一致回滚） | 破坏性、含确认词 |
| `edl_reboot_to_fastbootd` | 经 ADB root 向 misc 写入固定 2048 字节 FastbootD 命令镜像并重启到 FastbootD（写入前备份原 misc、写入后回读校验，不一致回滚） | 破坏性、含确认词 |
| `edl_cloud_loaders` | 获取高通 Firehose 云端编程器引导目录（只读联网）；无参数；返回 { ok, loaders }，条目含 displayName / brandName / folderName / downloadUrl / requiresOplusPackage / sortOrder / loaderType / firehoseProfile / authType | 幂等/只读 |
| `edl_cloud_download` | 下载并缓存 edl_cloud_loaders 返回的云端引导包，解析出编程器、摘要与签名文件路径；downloadUrl 必填 | 幂等/只读 |
| `edl_ocdt_analyze` | 本地离线分析 OPLUS TDCO/OCDT 镜像：校验魔数/长度/头偏移，解密 geyixue 配置，解析项目号、变体、文件类型、匹配机型与 OSIG 信息 | 幂等/只读 |
| `edl_ocdt_generate` | 本地离线生成 OCDT 镜像（不访问设备、不联网）：projId 数字项目号（1–65535）；size 为 8mb（MTK）或 128kb（高通，默认） | 幂等/只读 |
| `edl_export_logs` | 把本次会话的界面日志与底层通信日志本地打包为 zip（不上报、不联网）；destDir 为用户选择的保存目录（受路径白名单约束） | 幂等/只读 |
| `twrp_read_table` | TWRP Recovery 模式读取分区表：su 后枚举 /dev/block/by-name 与 bootdevice/by-name，返回分区名列表 | 幂等/只读 |
| `twrp_backup_partition` | TWRP 模式回读分区：partition 为分区名；destDir 为本地保存目录（输出 <partition>.img） | 幂等/只读 |
| `twrp_write_partition` | TWRP 模式写入分区：partition 为分区名；file 为本地镜像文件路径；⚠️ 关键分区（super/system/vendor/GPT/引导/基带等）拒绝写入 | 破坏性、含确认词 |
| `twrp_erase_partition` | TWRP 模式整分区擦除：partition 为分区名；整分区清零，不可恢复；⚠️ 关键分区及引导、校准、安全分区（boot/system/super/GPT/persist/sns/secdata 等）一律拒绝擦除 | 破坏性、含确认词 |
| `vf_load_rom_folder` | 加载 ROM 解包目录（dir）：自动定位 images 目录并列出 rawprogram XML，返回 { romPath, imagesPath, isThirdParty, xmlFiles } | 幂等/只读 |
| `vf_load_rom_file` | 加载加密 ROM 文件并自动解密（file 为 .ofp 或 .ops），随后合并 super 分区、列出 XML，返回同 vf_load_rom_folder | 普通 |
| `vf_parse_script` | 解析小米 flash_all*.bat 线刷脚本（只读）：抽取 fastboot flash/erase/set_active 步骤，逐条标注分区名合法性、镜像存在性与受控闸门拒绝原因 | 幂等/只读 |
| `vf_detect` | 检测当前连接的 ADB 或 Fastboot 设备（只读，不执行设备命令）；无参数；返回 mode（adb / fastboot / none）、serial、product、model、槽位与解锁状态 | 幂等/只读 |
| `vf_read_table` | 读取当前设备的分区表（只读）；mode：auto 自动探测（默认），adb 读取物理 GPT（需 root），fastboot 读取 getvar all 中的分区容量 | 幂等/只读 |
| `vf_read_partitions` | ADB root 回读选定分区到本地（dd → pull，只读设备，不写分区）；destDir 输出目录（必填，须在安全输出目录内） | 幂等/只读 |
| `vf_backup_gpt` | ADB root 备份设备物理 GPT 到本地（只读设备）；destDir 必填输出目录；输出到 destDir 下 GPT_Backup_<时间戳>/ 目录，包含 gpt_main{lun}.bin 与 gpt_backup{lun}.bin | 幂等/只读 |
| `vf_write_selected` | 可视刷写向选定分区写入镜像（ADB 或 Fastboot）；mode 必填 adb 或 fastboot（不接受 auto） | 破坏性、含确认词 |
| `vf_erase_selected` | 可视刷写擦除选定分区（ADB 或 Fastboot）；mode 必填 adb 或 fastboot；partitions 必填，每项需 name 与完整几何字段（取自 vf_read_table，异步会再次核对设备 GPT） | 破坏性、含确认词 |
| `vf_replay_script` | 受控回放小米 flash_all*.bat/.cmd 脚本的勾选步骤（仅 Fastboot 模式）；file 必填，脚本绝对路径（.bat/.cmd，镜像位于脚本目录或 images/ 下） | 破坏性、含确认词 |
| `vf_backup_batch` | ADB root 只读批量备份分区到本地（dd → pull，不写设备）；destDir 必填输出目录；不传 partitions 时备份完整 GPT 表（跳过 userdata） | 幂等/只读 |
| `vf_stop` | 停止当前可视刷写长任务（回读/备份/写入/擦除/脚本回放）；无参数；无活动任务时返回 ok=false、cancelled=false，不抛异常 | 幂等/只读 |
| `ouga_detect` | 检测 ADB 设备（欧加线刷用），返回 { serials: string[] }；无参数 | 幂等/只读 |
| `ouga_load_image_folder` | 加载线刷镜像目录（dir），返回分区列表 [{ name, file, size, selected }] | 幂等/只读 |
| `ouga_load_aftersales_folder` | 加载售后线刷包目录（dir，含 payload.bin），返回分区列表 | 幂等/只读 |
| `ouga_unpack_payload` | 解包欧加线刷 payload.bin（payload 为本地 payload.bin 路径）；解包输出固定到应用 images 目录 | 普通 |
| `ouga_flash_start` | 欧加/OPPO 设备 Fastboot 线刷整包；dir 线刷包目录（必填）；partitions 分区对象数组 [{name,file}]（必填，文件须位于 dir 内） | 破坏性、含确认词 |
| `ouga_cancel` | 取消当前 ouga 长任务（解包 / 线刷 / 云解包）；无参数；无活动任务时返回 ok=false、cancelled=false，不抛异常 | 幂等/只读 |
| `ouga_arb_check` | 只读 ARB 熔断检测：mode=device 经 ADB root 回读 xbl_config 解析设备 ARB 索引 | 幂等/只读 |
| `ouga_fix_fastbootd` | 修复欧加设备 FastbootD 引导链：从同版本全量包目录（dir）或显式 images 列表 [{name,file}] 解析关键分区并刷入 | 破坏性、含确认词 |
| `ouga_auto_brick` | 欧加售后包自动恢复：按 brand/series/device 查询云端最新售后包 → 下载 → 解包 → 进入 FastbootD 线刷 | 破坏性、含确认词 |
| `downgrade_run` | 执行系统降级流程；downloadDir 下载目录（必填，必须是安全的用户输出目录）；port 设备端口（默认 8500） | 破坏性、含确认词 |
| `downgrade_cancel` | 取消当前降级助手长任务；无参数；无活动任务时返回 ok=false、cancelled=false，不抛异常；任务是否真正停止仍以降级完成事件为准 | 幂等/只读 |
| `payload_parse` | 解析 payload.bin 或通用 zip（input 路径），返回 { ok, isGenericZip, partitions, metadata, error } | 幂等/只读 |
| `payload_extract` | 从 payload.bin 解包指定分区镜像；input 输入文件；outDir 输出目录；names 分区名数组（如 ["boot","dtbo"]） | 普通 |
| `payload_cancel` | 取消进行中的 payload 解包/提取；无参数 | 普通 |
| `module_hidden_root` | 为设备构建隐藏 ROOT 环境：zipPath 为本地隐藏环境资源包（.7z 文件，必须已存在）；schemes 注入方案数组（如 sukiSu/magisk） | 破坏性、含确认词 |
| `module_download_package` | 返回隐藏 ROOT 依赖资源包（蓝奏云分享页）的下载地址，无需参数，固定返回 V7.0 包链接 | 普通 |
| `module_install_detect_apps` | 安装隐藏 ROOT 检测规避所需的应用（apps 为应用标识数组）；该操作会静默安装 APK，confirm 必须传「INSTALL-DETECT」 | 破坏性、含确认词 |
| `module_install` | 安装本地模块 zip 到设备（files 为 zip 路径数组）；自动探测 ROOT 管理器并分派 ksud/apd/magisk 命令 | 破坏性、含确认词 |
| `module_cancel` | 取消当前模块专区长任务（隐藏 ROOT / 检测应用安装 / 模块安装）；无参数；无活动任务时返回 ok=false、cancelled=false，不抛异常 | 幂等/只读 |
| `contacts_export_vcf` | 导出设备通讯录到本地 VCF 文件（savePath 输出路径，不能覆盖已有文件），返回 { ok, count, error } | 破坏性、含确认词 |
| `transfer_push` | ADB 推送本地文件到设备；local 本地路径；remote 设备目标路径（如 /sdcard/Download/x.zip） | 破坏性、含确认词 |
| `transfer_pull` | ADB 从设备拉取文件到本地目录；remote 设备路径；destDir 本地目标目录；长任务：完成事件 transfer.done | 普通 |
| `transfer_push_many` | 批量 ADB 推送本地文件到设备目录；files 必填，元素可为本地路径字符串或 {local, remote} 对象 | 破坏性、含确认词 |
| `transfer_pull_many` | 批量 ADB 从设备拉取文件到本地目录；remotes 必填（设备文件路径数组）；destDir 必填（本地目标目录） | 普通 |
| `transfer_cancel` | 取消当前 ADB 传输任务；无参数；返回 { ok, cancelled, message }；任务是否真正停止以 transfer.done 为准 | 幂等/只读 |
| `fs_root_probe` | 探测当前 ADB 设备是否授予 ROOT（su -c id，识别 uid=0(root)）；探测失败降级为非 root，不抛异常 | 幂等/只读 |
| `fs_list` | 列出设备指定目录下的一级条目（目录优先，含名称/路径/是否目录/修改时间/模式/扩展名/是否可预览）；path 为绝对设备路径 | 幂等/只读 |
| `fs_create` | 在设备指定目录下新建文件或文件夹；parent 父目录；name 单段名称（执行前二次校验，拒绝 . .. 路径分隔符与 shell 元字符） | 破坏性、含确认词 |
| `fs_delete` | 删除设备上的单个文件或目录；parent 父目录；name 单段名称；recursive 为 true 时允许递归删除目录（文件忽略该参数） | 破坏性、含确认词 |
| `fs_preview` | 预览设备上的图片文件（jpg/jpeg/png/bmp/gif）；先 stat 大小，超过 4 MiB 直接拒绝并提示改用拉取到本地 | 幂等/只读 |
| `app_resolve_names` | 解析设备上已安装应用包名 → 应用名与版本，返回 [{ pkg, appName, version }] | 幂等/只读 |
| `app_root_install` | 以 root 权限静默安装 APK 到设备（apk 为本地 APK 路径）；confirm 必须传「INSTALL-ROOT」 | 破坏性、含确认词 |
| `app_install_apks` | 批量安装本地 APK 到设备（root 可用时静默安装，否则普通 adb install）；files 为 APK 路径数组（仅支持 .apk / .apk.数字） | 破坏性、含确认词 |
| `app_freeze` | 冻结（禁用）设备上的指定应用包；packages 为包名数组；confirm 必须传「APP-FREEZE」；同步返回批量结果 | 破坏性、含确认词 |
| `app_unfreeze` | 解冻（重新启用）设备上的指定应用包；packages 为包名数组；confirm 必须传「APP-UNFREEZE」 | 破坏性、含确认词 |
| `app_clear_data` | 清除设备上指定应用的数据（不可恢复）；packages 为包名数组；confirm 必须传「APP-CLEAR-DATA」 | 破坏性、含确认词 |
| `app_freeze_miui_updater` | 冻结小米系统更新应用（com.android.updater）；confirm 必须传「MIUI-UPDATER-FREEZE」 | 破坏性、含确认词 |
| `app_restore_miui_updater` | 恢复小米系统更新应用（com.android.updater）；confirm 必须传「MIUI-UPDATER-RESTORE」 | 破坏性、含确认词 |
| `basic_adb_exec` | 在 ADB 设备上执行 shell 命令并同步返回输出；只读白名单：getprop、ls、cat、id、whoami、uname、df、dumpsys、stat、content query | 破坏性、含确认词 |
| `basic_fix_adb` | 重启 ADB 服务（kill-server → start-server）并重新枚举设备，用于修复 ADB 异常/掉线 | 幂等/只读 |
| `basic_switch_mtp` | 将设备 USB 配置切换为 MTP+ADB（需 root），用于修复文件传输模式；confirm 必须传「BASIC-USB-CONFIG」 | 破坏性、含确认词 |
| `basic_force_usb_settings` | 强制开启设备 USB 相关安全设置（小米 USB 安全设置等）：development_settings_enabled=1、usb_mi_debug=0、MTP+ADB（需 root） | 破坏性、含确认词 |
| `basic_read_ddr` | 读取设备 DDR 版本/类型信息（一加等机型，探测 getprop / proc / dmesg 多个来源，需 root） | 幂等/只读 |
| `basic_read_partition` | ADB root 回读指定分区到本地（dd → pull）；partition 分区名（如 boot）；destDir 本地保存目录 | 普通 |
| `basic_backup_gpt` | ADB root 备份设备 GPT 分区表到本地（优先 by-name/gpt；无 gpt 分区时读取主 GPT 和磁盘末尾备份 GPT，输出 gpt.bin / gpt_backup.bin） | 普通 |
| `basic_xiaomi_flash` | 小米官方线刷：dir 为刷机包目录（含 images/ 子目录的 *.img 镜像）；expectedProduct 为期望机型代号（必填，刷写前与设备 getvar product 强制比对） | 破坏性、含确认词 |
| `basic_enable_diag_port` | 强开基带调试端口：ADB root 后写入 diag,adb 相关 setprop；切换后需重插 USB；confirm 必须传「BASIC-USB-CONFIG」 | 破坏性、含确认词 |
| `basic_stop` | 取消当前基础长任务（分区回读、GPT 备份、小米线刷及 TWRP 分区操作）；无参数；无活动任务时返回 ok=false，不抛异常 | 幂等/只读 |
| `ouga_extract_partition` | 欧加全量包云解包：source 为 http(s) 链接或本地 payload 路径；outDir 输出目录（默认 OugaWebUiImages） | 普通 |
| `tools_super_merge` | 合并散包目录中的分区镜像为 super.img（本地文件操作）；imagesDir 必填；superDef 可选（缺省自动查找 super_def*.json） | 普通 |
| `tools_ofp_extract` | 解包 OFP 固件包到本地目录（本地文件操作）；file 必填；outputDir 可选；返回 { ok, outputDir, keyTier, files, count } | 普通 |
| `tools_ops_extract` | 解包 OPS 固件包到本地目录（本地文件操作）；file 必填；outputDir 可选；返回 { ok, outputDir, mbox, files, count } | 普通 |
| `tools_ofp_super_merge` | 合并 OFP 分段 Super 镜像为完整镜像（本地文件操作）；directory 为分段目录（必填）；output 为输出文件路径（必填） | 普通 |
| `tools_flash_script` | 根据分区镜像列表生成 fastboot flash.bat 脚本（仅本地文件操作，不执行刷写）；outputDir 必填 | 普通 |
| `avb_analyze` | 本地只读分析 vbmeta.img：解析 AVB0 头部与描述符区，返回主公钥位数与 SHA-256 指纹、链式分区公钥指纹、算法名、rollback index、flags，并给出旧方案 / 需改回 AOSP 签名的判定提示 | 幂等/只读 |
| `avb_sign` | 离线重签 AVB 镜像（本地文件操作，不写设备）：mode 为 nonChained / chained / aosp | 破坏性、含确认词 |
| `violet_get_events` | 查询 VioletToolBox 事件流，用于轮询长任务的日志、进度与完成事件（含 log、progress、basic.done、edl.done、ouga.done、vf.done、twrp.done、payload.done、patch.done、repair.done、repair.confirm、module.done、transfer.done、avb.done、downgrade.done、romExtract.done 等）；afterSeq 传上次返回的 lastSeq 只取新增事件，不填返回全部事件（最多 2000 条） | 幂等/只读 |

## 逐工具参数

### 设备与基础

#### `device_status`

- 标记：幂等/只读

读取当前 ADB 设备的详细状态（连接类型、序列号、机型、Android 版本、解锁状态、存储/内存/电池/CPU 等信息）；无参数

参数：无

#### `device_reboot`

- 标记：破坏性

重启设备；mode 取值：system（重启系统）、bootloader（进 fastboot）、recovery（恢复模式）、edl（进 EDL 刷机模式）；为兼容旧调用，也接受 reboot / reboot bootloader / reboot recovery / reboot edl 形式

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `mode` | string | 是 | 可选值：`system`、`bootloader`、`recovery`、`edl`、`reboot`、`reboot bootloader`、`reboot recovery`、`reboot edl`；重启模式，推荐 system / bootloader / recovery / edl |

#### `device_list`

- 标记：幂等/只读

列出当前连接的 ADB 与 Fastboot 串口列表（只读，不执行任何设备操作）；无参数；返回 { adb: [...], fastboot: [...] }

参数：无

#### `device_select`

- 标记：幂等/只读

选择多设备环境下后续操作使用的设备序列号；transport 区分设备池，adb（默认）或 fastboot；serial 传空字符串清除当前选择；返回 { ok, serial }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `serial` | string | 是 | 设备序列号；空字符串清除当前选择 |
| `transport` | string | 否 | 设备池：`adb`（默认）或 `fastboot` |

#### `device_extra_reboot`

- 标记：破坏性、含确认词

发送额外的重启指令（白名单）：sideload 重启到 Sideload 模式（无需确认词）、oem-edl 通过 Fastboot 进入 EDL（confirm 必须为 OEM-EDL）、poweroff 关机（confirm 必须为 POWEROFF）；返回 { ok, mode }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `mode` | string | 是 | 可选值：`sideload`、`oem-edl`、`poweroff`；额外重启指令 |
| `confirm` | string | 否 | 确认词：oem-edl 为 OEM-EDL，poweroff 为 POWEROFF，sideload 无需确认词 |

#### `device_switch_slot`

- 标记：破坏性、含确认词

切换 Fastboot 设备的活动 A/B 槽位：先读取 current-slot，再对相反槽位执行 set_active；confirm 必须传「SWITCH-SLOT」；返回 { ok, previous, target }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `confirm` | string | 是 | 固定值 `SWITCH-SLOT`；破坏性确认词，必须为 SWITCH-SLOT |

#### `device_wireless_connect`

- 标记：普通

把已通过 USB 授权调试的单台 ADB 设备切换为无线调试：执行 adb tcpip <port> 后连接 <ip>:<port>；endpoint 格式为 IPv4:端口（如 192.168.1.20:5555）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `endpoint` | string | 是 | 目标地址 IPv4:端口，如 192.168.1.20:5555 |

#### `notice_fetch`

- 标记：幂等/只读

拉取主页公告条订阅内容（只读）；无参数；返回 { ok, items: [{ text, url }] }；拉取失败时 items 为空数组，不报错

参数：无

#### `tool_paths`

- 标记：幂等/只读

返回应用随包工具路径：adb.exe、fastboot.exe、EDL Tools 目录（含 lsusb.exe，fh_loader.exe 与 QSaharaServer.exe 需自备）；无参数

参数：无

#### `tool_statuses`

- 标记：幂等/只读

读取各运行时工具（adb、fastboot、scrcpy、kptools、ksud、magiskboot）的可用性状态：已解析路径、来源、缺失原因与修复指引；无参数；返回 { tools: [{ name, available, resolvedPath, source, missingReason, hint, provisionable }], platform }，platform 为 windows / macos / linux

参数：无

#### `tool_install`

- 标记：普通

下载并安装运行时工具到用户级工具目录：name 必填，取值 adb / fastboot / scrcpy / kptools / ksud / magiskboot；仅支持 MacOS 运行时下载，Windows 版本的工具随安装包提供；已可用、上游无 MacOS 产物（kptools、magiskboot）与未登记名称会直接拒绝并给出原因；下载仅走 HTTPS 并校验摘要，完成后返回 { ok, name, operationId, fromCache, installDirectory, resolvedPaths }；进度事件 toolInstall.progress，可用 tool_install_cancel 中断

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `name` | string | 是 | 可选值：`adb`、`fastboot`、`scrcpy`、`kptools`、`ksud`、`magiskboot`；要安装的逻辑工具名 |

#### `tool_install_cancel`

- 标记：幂等/只读

取消正在进行的 tool_install 下载任务；无参数；无活动任务时返回 { ok: false, cancelled: false }，不抛异常

参数：无

#### `open_external_url`

- 标记：普通

用系统默认浏览器打开指定 URL（url 必填）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `url` | string | 是 | 要打开的网址 |

#### `downgrade_package_metadata`

- 标记：幂等/只读

读取云端降级包的 OTA metadata（机型/代号/安卓版本/版本号/补丁级别，只读，不下载不刷写）；url 必填，支持魅族固件链接的 Referer 与 302 解析；读取失败返回 ok=false 与 error，不阻塞调用方

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `url` | string | 是 | 云端固件包或 OTA ZIP 的下载 URL |

#### `exec_command`

- 标记：破坏性、含确认词

执行受限 allowlist 内的命令行工具（仅 adb / fastboot / taskkill / explorer）；cmd 传程序名，不接受任意系统程序；args 为参数数组，cwd 可选且必须位于程序目录内；confirm 为破坏性操作确认词；adb pull/push 会校验本地路径并拒绝覆盖已有文件；adb install 家族（install、install-multiple、install-multi-package、install-create、install-commit、install-abandon 及其它 install-* 变体）、adb uninstall、restore 一律拒绝，必须走专用入口；adb shell/exec-out 仅允许受限白名单，其中 adb shell pm uninstall 是唯一写路径，必须携带 ADB-UNINSTALL；返回 { code, out, err }；⚠️ 高危：参数会直接传给目标会话

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `cmd` | string | 是 | allowlist 内的程序名：adb / fastboot / taskkill / explorer |
| `args` | array | 是 | 命令行参数 |
| `cwd` | string | 否 | 工作目录（可选，必须位于程序目录内） |
| `confirm` | string | 否 | 破坏性操作确认词：fastboot flash/flash:raw 为 FLASH-BOOT，erase 为 ERASE，解锁/回锁为 BL-UNLOCK/BL-LOCK，set_active 为 SWITCH-SLOT，wipe 为 WIPE-DATA，adb sideload 为 SIDELOAD，adb shell pm uninstall 为 ADB-UNINSTALL，其它破坏性 adb shell/exec-out 为 ADB-SHELL |

### ROM 查询与下载链接

#### `rom_list_series`

- 标记：幂等/只读

查询 ROM 资源库的机型系列列表；packageType：full（正式包，默认）/ afterSales（售后包）；brand 为品牌（如 oppo / oneplus / realme），留空返回全部

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `packageType` | string | 否 | full 或 afterSales，默认 full |
| `brand` | string | 否 | 品牌，如 oppo / oneplus / realme |

#### `rom_list_devices`

- 标记：幂等/只读

查询指定品牌+系列下的设备型号列表；packageType 同 rom_list_series

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `packageType` | string | 否 | full 或 afterSales，默认 full |
| `brand` | string | 否 | — |
| `series` | string | 否 | 机型系列 |

#### `rom_list_versions`

- 标记：幂等/只读

查询指定品牌+系列+设备可用的固件版本列表

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `packageType` | string | 否 | full 或 afterSales，默认 full |
| `brand` | string | 否 | — |
| `series` | string | 否 | — |
| `device` | string | 否 | 设备型号 |

#### `rom_get_download_link`

- 标记：幂等/只读

获取指定固件的下载链接，返回 { links, requestHeaders, resolveRoute, linkOptions }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `packageType` | string | 否 | full 或 afterSales，默认 full |
| `brand` | string | 是 | — |
| `series` | string | 是 | — |
| `device` | string | 是 | — |
| `version` | string | 是 | 固件版本号 |

#### `rom_lenovo_query`

- 标记：幂等/只读

联想机型固件查询（sn 序列号 / mtm 型号二选一），返回 { ok, items:[{name,url,note}], machine, error }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `sn` | string | 否 | 设备序列号 |
| `mtm` | string | 否 | 机型型号 |

#### `rom_launch_downloader`

- 标记：普通

启动外置下载器（name：neko 或 ndm）接管固件下载

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `name` | string | 是 | 可选值：`neko`、`ndm` |

#### `rom_lenovo_presets`

- 标记：幂等/只读

联想预设机型下拉表（Y700 二代/三代/四代/五代 -> MTM），返回 { presets:[{label,mtm}] }，选中后用 mtm 调用 rom_lenovo_query

参数：无

#### `rom_extract_partition`

- 标记：普通

从云端固件包远程提取单个分区镜像到本地目录；packageType 为 full（默认）或 afterSales；brand/series/device/version 必填；partition 仅支持 boot、init_boot、dtbo、recovery、vendor_boot；saveDir 为本地保存目录；长任务：返回 operationId，进度事件 romExtract.progress，完成事件 romExtract.done，可用 rom_extract_cancel 中断

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `packageType` | string | 否 | full 或 afterSales，默认 full |
| `brand` | string | 是 | — |
| `series` | string | 是 | — |
| `device` | string | 是 | — |
| `version` | string | 是 | — |
| `partition` | string | 是 | 可选值：`boot`、`init_boot`、`dtbo`、`recovery`、`vendor_boot` |
| `saveDir` | string | 是 | 本地保存目录 |

#### `rom_extract_cancel`

- 标记：幂等/只读

取消当前 ROM 远程分区提取任务；无参数；无活动任务时也返回 ok=true；任务是否真正停止以 romExtract.done 为准

参数：无

#### `rom_repair_network`

- 标记：破坏性、含确认词

把本机所有已连接物理网卡的 DNS 改为 223.5.5.5 与 1.1.1.1 并清空解析缓存，需要管理员授权（系统会弹 UAC）；确认词 NETWORK-REPAIR 必填；返回 { ok, probe, error }，probe 为 violettool.top 的解析结果，null 表示解析仍失败

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `confirm` | string | 是 | 可选值：`NETWORK-REPAIR`；确认词固定填写 NETWORK-REPAIR；缺省或填错时调用被拒绝 |

### 脱机修补只读规划

#### `repair_list_series`

- 标记：幂等/只读

查询脱机修补目录（云端售后包）的系列列表；brand 留空返回全部

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `brand` | string | 否 | — |

#### `repair_list_devices`

- 标记：幂等/只读

查询脱机修补目录指定品牌+系列下的设备列表

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `brand` | string | 否 | — |
| `series` | string | 否 | — |

#### `repair_run`

- 标记：破坏性、含确认词

执行脱机修补：拉取云端售后包 → 生成空 super → 等待 fastboot 刷入；长任务：立即返回 {ok:true} 后异步执行，进度/完成见 log 事件（repair.done 表示完成，repair.confirm 表示需要确认）；需确认时调用 repair_confirm 应答

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `brand` | string | 是 | — |
| `series` | string | 是 | — |
| `device` | string | 是 | — |
| `outDir` | string | 否 | 空 super 镜像的输出目录（可选，默认工作区 SuperFix；显式传入时拒绝覆盖已有文件） |
| `confirm` | string | 否 | 仅在 Super 容量不一致需要豁免时填写强确认词 SUPER-MISMATCH；正常容量匹配时留空；普通继续确认不能豁免容量闸门 |

#### `repair_stop`

- 标记：破坏性

停止正在执行的 repair.run（取消异步任务与刷写）

参数：无

#### `repair_confirm`

- 标记：破坏性

应答 repair.run 抛出的确认请求（requestId 来自 repair.confirm 事件），allow=true 继续 / false 取消

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `requestId` | number | 是 | — |
| `allow` | boolean | 是 | — |

### Root / 自动 Root 只读规划

#### `patch_schemes`

- 标记：幂等/只读

枚举脱机修补 / 自动 ROOT 可选方案及其配套管理器 APK（显示名、文件名、上游下载地址）；只读，不执行修补

参数：无

#### `patch_plan_offline`

- 标记：幂等/只读

只读规划脱机修补：sourceImage 为本地 boot.img/init_boot.img，scheme 为 Alpha / KernelSU LKM / SukiSU LKM / ReSukiSU LKM / APatch / FolkPatch，kmi 为 LKM 的 android{N}-{maj}.{min}；返回目标分区、配套管理器、资源完整性与缺失清单，不执行 PE、不写设备

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `sourceImage` | string | 是 | 本地 boot.img / init_boot.img 绝对路径 |
| `scheme` | string | 是 | Alpha / KernelSU LKM / SukiSU LKM / ReSukiSU LKM / APatch / FolkPatch |
| `kmi` | string | 否 | LKM 方案 KMI，如 android14-6.1 |

#### `patch_auto_root_probe`

- 标记：幂等/只读

只读识别当前 ADB 设备：品牌、型号、系统版本、内核版本、解析出的目标分区与 Alpha 兜底标记；不刷写、不重启

参数：无

#### `patch_offline_run`

- 标记：普通

执行离线修补（本地生成修补后的镜像，不写设备）：sourceImage 为本地 boot.img/init_boot.img；scheme 为 Alpha / KernelSU LKM / SukiSU LKM / ReSukiSU LKM / APatch / FolkPatch；LKM 方案需 kmi（如 android14-6.1）；长任务：返回 operationId，完成事件 patch.done（subOperation=offline-patch，成功带 outputImage）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `sourceImage` | string | 是 | 本地 boot.img / init_boot.img 绝对路径 |
| `scheme` | string | 是 | Alpha / KernelSU LKM / SukiSU LKM / ReSukiSU LKM / APatch / FolkPatch |
| `kmi` | string | 否 | LKM 方案 KMI，如 android14-6.1 |

#### `patch_auto_root_run`

- 标记：破坏性、含确认词

执行自动 ROOT 流程（仅 OnePlus 设备）；scheme 为修补方案；confirm 必须传「AUTOROOT」；长任务：返回 operationId，完成事件 patch.done（subOperation=auto-root）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `scheme` | string | 是 | 修补方案 |
| `confirm` | string | 是 | 固定值 `AUTOROOT`；破坏性确认词，必须为 AUTOROOT |

#### `patch_gki_build`

- 标记：普通

调用随包 magiskboot 制作 GKI 内核镜像（本地文件操作，不访问设备）：bootImage 必填，kernel 可选，outputDir 必填，patchDtb 默认 true，wantInitramfs 默认 false；需要程序目录存在 magiskboot，缺失时返回明确原因；返回 { ok, outputPath }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `bootImage` | string | 是 | Boot 镜像路径 |
| `kernel` | string | 否 | 可选内核文件路径 |
| `outputDir` | string | 是 | 输出目录 |
| `patchDtb` | boolean | 否 | 默认 `true` |
| `wantInitramfs` | boolean | 否 | 默认 `false` |

#### `patch_flash_patched_image`

- 标记：破坏性、含确认词

把修补后的镜像刷入设备 boot 或 init_boot 分区（仅允许这两个分区；需已解锁 Bootloader 并进入 Fastboot）；patchedImage 为本地镜像；partition 为 boot 或 init_boot；confirm 必须传「FLASH-BOOT」；长任务：返回 operationId，完成事件 patch.done（subOperation=flash-patched）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `patchedImage` | string | 是 | 本地修补镜像路径 |
| `partition` | string | 是 | 可选值：`boot`、`init_boot`；目标分区 |
| `confirm` | string | 是 | 固定值 `FLASH-BOOT`；破坏性确认词，必须为 FLASH-BOOT |

#### `root_detect_manager`

- 标记：幂等/只读

只读探测设备已安装的 ROOT 管理器（/data/adb/ksud、/data/adb/apd、/data/adb/magisk.db），返回识别列表与各自模块安装命令；多管理器并存时由调用方选择后传入 module.install 的 manager

参数：无

### 下载引擎与下载专区

#### `download_engine_status`

- 标记：幂等/只读

查询 aria2 下载引擎是否存在及其路径；无参数

参数：无

#### `download_start`

- 标记：普通

用 aria2 断点续传引擎开始下载；url 下载地址；outputDir 保存目录，或 outputPath 指定完整保存路径（二选一）；split 连接数；headers 附加请求头数组（如 ["Referer: https://example.com/"]）；sha256 预期 SHA-256（必填，完成即校验，失败删除文件）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `url` | string | 是 | — |
| `outputDir` | string | 否 | 本地保存目录（与 outputPath 二选一） |
| `outputPath` | string | 否 | 显式保存文件路径或目录（与 outputDir 二选一） |
| `split` | number | 否 | — |
| `headers` | array | 否 | — |
| `sha256` | string | 是 | 下载文件的预期 SHA-256（64 位十六进制） |
| `maxBytes` | number | 否 | 允许的最大下载体积，默认 17179869184（16 GiB），硬上限 68719476736（64 GiB） |

#### `download_pause`

- 标记：普通

暂停当前 aria2 下载任务（保留进度可续传）；无参数

参数：无

#### `download_zone_list`

- 标记：幂等/只读

查询下载专区分类下的资源列表（category：如 neko / ndm / 其他资源）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `category` | string | 是 | — |

#### `download_zone_launch`

- 标记：普通

启动下载专区的外置下载器（name：neko 或 ndm）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `name` | string | 是 | 可选值：`neko`、`ndm` |

### 投屏与截屏

#### `mirror_start`

- 标记：普通

对指定 ADB 设备启动 scrcpy 投屏窗口；serial 设备序列号；bitrateMbps 码率（如 8）；maxFps 帧率；maxSize 画面最大边长；clipboardSync 剪贴板同步；stayAwake 保持唤醒；fullscreen 全屏；topmost 置顶；captureOrientation 旋转角度(0/90/180/270)；windowWidth/Height 可选窗口尺寸

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `serial` | string | 是 | — |
| `bitrateMbps` | number | 否 | 默认 `8` |
| `maxFps` | number | 否 | 默认 `30` |
| `maxSize` | number | 否 | 默认 `0` |
| `windowWidth` | number | 否 | — |
| `windowHeight` | number | 否 | — |
| `clipboardSync` | boolean | 否 | — |
| `stayAwake` | boolean | 否 | — |
| `fullscreen` | boolean | 否 | — |
| `topmost` | boolean | 否 | — |
| `captureOrientation` | number | 否 | 默认 `0` |

#### `mirror_stop`

- 标记：幂等/只读

停止当前 scrcpy 投屏会话并释放任务令牌；无参数；未在投屏时调用也返回 ok

参数：无

#### `mirror_screenshot`

- 标记：普通

对指定 ADB 设备截屏一次，PNG 保存到本机「图片/VioletToolBox」，设备侧暂存文件随后删除；返回 { ok, path, error }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `serial` | string | 是 | — |

#### `mirror_key_event`

- 标记：普通

向当前 ADB 设备发送受控虚拟导航按键；keycode 仅允许 3（主页）、4（返回）、187（多任务）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `keycode` | integer | 是 | 可选值：`3`、`4`、`187`；3 主页 / 4 返回 / 187 多任务 |

#### `mirror_auto_reconnect`

- 标记：普通

开启或关闭投屏自动重连：投屏会话结束后按已保存参数重新启动；enabled 必填；params 可选，字段同 mirror_start

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `enabled` | boolean | 是 | — |
| `params` | object | 否 | 可选投屏参数对象，字段同 mirror_start |

#### `mirror_auto_mirror`

- 标记：普通

开启或关闭自动投屏：定时检查已连接且当前无投屏会话的设备并自动启动投屏；enabled 必填；params 可选，字段同 mirror_start

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `enabled` | boolean | 是 | — |
| `params` | object | 否 | 可选投屏参数对象，字段同 mirror_start |

### 高通 EDL 核心工具

#### `edl_detect`

- 标记：幂等/只读

检测设备是否处于高通 EDL 9008 模式，返回 { port: 串口号(COMx) 或 null, error }；无参数

参数：无

#### `edl_enter_firehose`

- 标记：破坏性

向 EDL 设备发送编程器建立 Firehose 会话；port 串口号（来自 edl_detect）；devprg 编程器文件路径（fh_loader 配套 .mbn）；digest 摘要文件路径（必选）；sig 签名文件路径（欧加 Firehose 必选）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `port` | string | 是 | 如 COM3 |
| `devprg` | string | 是 | 设备编程器 .mbn 文件路径 |
| `digest` | string | 是 | 摘要文件路径（必选） |
| `sig` | string | 是 | 签名文件 Sig *.bin 路径（欧加 Firehose 必选） |
| `storage` | string | 否 | 可选值：`ufs`、`emmc`；默认 `"ufs"`；存储类型，默认 ufs |
| `requireDigest` | boolean | 否 | 可选值：`True`；默认 `true`；MCP 固定要求摘要与签名文件；该开关仅供 GUI 兼容，不接受 false |
| `verify` | boolean | 否 | 可选值：`True`；默认 `true`；MCP 固定执行连接与 SHA256 校验；该开关仅供 GUI 兼容，不接受 false |

#### `edl_parse_xml`

- 标记：幂等/只读

解析 rawprogram XML（file、path 或 paths，返回合并后的分区列表）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `file` | string | 否 | rawprogram*.xml 路径 |
| `path` | string | 否 | file 的旧别名字段（兼容旧调用） |
| `paths` | array | 否 | 同目录多个 rawprogram*.xml 路径 |

#### `edl_read_partition_table`

- 标记：幂等/只读

读取 EDL 设备分区表（port 串口号），返回 { name, lun, start, end, size, file } 列表

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `port` | string | 是 | 如 COM3 |
| `storage` | string | 否 | 可选值：`ufs`、`emmc`；默认 `"ufs"` |

#### `edl_read_version_info`

- 标记：幂等/只读

读取 EDL 设备分区内的 build.prop 版本信息（只读）；port 串口号；storage 为 ufs 或 emmc（默认 ufs）；长任务：返回 operationId，结果走日志与 edl.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `port` | string | 是 | 如 COM3 |
| `storage` | string | 否 | 可选值：`ufs`、`emmc`；默认 `"ufs"` |

#### `edl_slot_read`

- 标记：幂等/只读

读取 EDL 设备当前活动 A/B 槽位（只读，经 GPT 槽位元数据）；port 串口号；storage 为 ufs 或 emmc（默认 ufs）；长任务：返回 operationId，结果走日志与 edl.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `port` | string | 是 | 如 COM3 |
| `storage` | string | 否 | 可选值：`ufs`、`emmc`；默认 `"ufs"` |

#### `edl_backup_partitions`

- 标记：普通

备份 EDL 设备分区到本地；port 串口号；partitions 分区列表（元素结构参考 edl_read_partition_table 输出，必须含 {name,lun,start,end,size}，可选 file）；destDir 备份目录；exportXml 可选：备份完成后导出 rawprogram_backup.xml 清单（含 SECTOR_SIZE/digest/num_partition_sectors）；长任务：完成事件 edl.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `port` | string | 是 | — |
| `partitions` | array | 是 | 分区对象数组，必须含 name/lun/start/end/size |
| `destDir` | string | 是 | — |
| `exportXml` | boolean | 否 | 备份后导出 rawprogram_backup.xml |
| `storage` | string | 否 | 可选值：`ufs`、`emmc`；默认 `"ufs"` |

#### `edl_flash_preflight`

- 标记：幂等/只读

刷机前只读静态检查（不访问设备、不写文件、无副作用）：按 edl_flash_partitions 相同参数校验分区写入守卫、确认词语法（formatDataAfter 时需 ERASE）、分区镜像是否存在/为空/超容量/扇区对齐、固件清单完整性及 protectLun5 跳过 userdata 的提示；返回 { ok, ready, errors, warnings, partitions:[{name,ok,reason}] }；confirm 不正确只写入 errors，不会阻止检查

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `port` | string | 否 | 9008 端口（兼容参数，preflight 不访问设备） |
| `partitions` | array | 是 | 分区对象数组，必须含 name/lun/start/end/size 和 file |
| `imagesPath` | string | 否 | 相对镜像文件的根目录 |
| `protectLun5` | boolean | 否 | 跳过 userdata 分区（保护数据） |
| `autoReboot` | boolean | 否 | 刷完自动复位设备（兼容参数，preflight 不执行） |
| `options` | object | 否 | 兼容界面传入的嵌套选项：protectLun5 / autoReboot / formatDataAfter（刷后格式化需 confirm 追加 ERASE） |
| `storage` | string | 否 | 可选值：`ufs`、`emmc`；默认 `"ufs"`；存储类型，默认 ufs |
| `confirm` | string | 否 | 待检查的确认词：FLASH-BOOT，formatDataAfter 时追加 +ERASE；preflight 只校验语法，不要求其有效 |

#### `edl_flash_partitions`

- 标记：破坏性、含确认词

向 EDL 设备刷入选定分区镜像；port 串口号（可选，缺省自动探测唯一 9008）；partitions 为 {name,lun,start,end,size,file} 分区对象数组（来自 edl_read_partition_table 或 vf_load_rom_*，name/lun/start/end/size 必填）；imagesPath 可选：相对 file 的镜像根目录；protectLun5 可选：跳过 userdata；autoReboot 可选：刷完复位；options 可选：兼容界面嵌套的 protectLun5 / autoReboot / formatDataAfter，其中 formatDataAfter=true 时刷后擦除 userdata/metadata/frp；expectedProduct 可选：含 boot/init_boot/vendor_boot/dtbo/vbmeta/super 或 abl/xbl/tz/bootloader 等引导/系统分区且设备项目号不可读时必填，用于与设备/包内项目号比对（大小写不敏感）；选定刷写仅允许 boot/recovery 等引导类分区，关键分区一律拒绝；confirm 普通为「FLASH-BOOT」，开启 options.formatDataAfter 时必须为「FLASH-BOOT+ERASE」；建议先调用 edl_flash_preflight 做只读检查；长任务：完成事件 edl.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `port` | string | 否 | 9008 端口，可选 |
| `partitions` | array | 是 | 分区对象数组，必须含 name/lun/start/end/size 和 file；file 为镜像绝对路径或相对 imagesPath 的路径 |
| `imagesPath` | string | 否 | 相对镜像文件的根目录 |
| `protectLun5` | boolean | 否 | 跳过 userdata 分区（保护数据） |
| `autoReboot` | boolean | 否 | 刷完自动复位设备 |
| `options` | object | 否 | 兼容界面传入的嵌套选项：protectLun5 / autoReboot / formatDataAfter（formatDataAfter=true 时刷后格式化 userdata/metadata/frp，confirm 必须为 FLASH-BOOT+ERASE） |
| `expectedProduct` | string | 否 | 正则 `^[A-Za-z0-9_-]{1,64}$`；期望机型/项目号代号；含 boot/init_boot/vendor_boot/dtbo/vbmeta/super 或 abl/xbl/tz/bootloader 等引导/系统分区且设备项目号不可读时必填，须与包内/设备项目号一致（大小写不敏感） |
| `storage` | string | 否 | 可选值：`ufs`、`emmc`；默认 `"ufs"` |
| `confirm` | string | 是 | 可选值：`FLASH-BOOT`、`FLASH-BOOT+ERASE`；默认 `"FLASH-BOOT"`；破坏性确认词：普通为 FLASH-BOOT；options.formatDataAfter=true 时必须为 FLASH-BOOT+ERASE |

#### `edl_erase_partitions`

- 标记：破坏性、含确认词

擦除 EDL 设备上的分区；⚠️ 高危：擦除后数据不可恢复；关键分区（super/system/vendor/GPT/引导/基带等）一律拒绝；partitions 为 {name,lun,start,end,size} 分区对象数组；confirm 必须传确认词「ERASE」

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `port` | string | 是 | — |
| `partitions` | array | 是 | 分区对象数组，必须含 name/lun/start/end/size |
| `confirm` | string | 是 | 固定值 `ERASE`；破坏性确认词，必须为 ERASE |
| `storage` | string | 否 | 可选值：`ufs`、`emmc`；默认 `"ufs"` |

#### `edl_flash_rom`

- 标记：破坏性、含确认词

整包刷写 ROM（firehose 全量刷写）；devprg 编程器路径；digest 摘要文件（必选）；sig 签名文件（欧加 Firehose 必选）；partitions 分区对象数组 {name,lun,start,end,size,file}（name/lun/start/end/size 必填）；port 可选（缺省自动探测 9008）；protectLun5 可选：跳过 userdata；skipPatch 可选：跳过 Patch XML 阶段；autoReboot 可选：刷完自动复位；xmls 可选：Patch XML 列表，每项可为 XML 路径字符串或 {path} 对象；imagesPath 可选：镜像目录（skipPatch=false 且提供 xmls 时用于应用 Patch）；expectedProduct 可选：含 boot/vbmeta/super 等引导/系统分区且设备项目号不可读时必填；长任务：进度/完成走 log 与 edl.done 事件，可用 edl_stop 中断

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `devprg` | string | 是 | — |
| `digest` | string | 是 | 摘要文件路径（必选） |
| `sig` | string | 是 | 签名文件 Sig *.bin 路径（欧加 Firehose 必选） |
| `port` | string | 否 | 可选，缺省自动探测 |
| `partitions` | array | 是 | 分区对象数组，必须含 name/lun/start/end/size 和 file |
| `protectLun5` | boolean | 否 | 跳过 userdata 分区（保护数据） |
| `skipPatch` | boolean | 否 | 跳过 Patch XML 阶段 |
| `autoReboot` | boolean | 否 | 刷完自动复位设备 |
| `requireDigest` | boolean | 否 | 可选值：`True`；默认 `true`；MCP 固定要求摘要文件；该开关仅供 GUI 兼容，不接受 false |
| `verify` | boolean | 否 | 可选值：`True`；默认 `true`；MCP 固定执行连接与 SHA256 校验；该开关仅供 GUI 兼容，不接受 false |
| `options` | object | 否 | 兼容界面传入的嵌套选项：protectLun5 / skipPatch / autoReboot |
| `xmls` | array | 否 | Patch XML 列表：每项可为 XML 路径字符串，或含 path 字段的对象 |
| `xmls[].path` | string | 是 | XML 文件路径 |
| `imagesPath` | string | 否 | 镜像目录，应用 Patch 用 |
| `expectedProduct` | string | 否 | 正则 `^[A-Za-z0-9_-]{1,64}$`；含 boot/vbmeta/super 等引导/系统分区且设备项目号不可读时必填，用于与设备/包内项目号比对 |
| `storage` | string | 否 | 可选值：`ufs`、`emmc`；默认 `"ufs"` |
| `confirm` | string | 是 | 固定值 `FLASH-ROM`；破坏性确认词，必须为 FLASH-ROM |

#### `edl_write_gpt`

- 标记：破坏性、含确认词

写入 EDL 设备 GPT（仅写主备 GPT 条目）；port 串口号；xmls 为 rawprogram XML 列表（每项可为路径字符串或 {path} 对象）；imagesPath 为镜像目录；storage 为 ufs 或 emmc；写入前会把候选 GPT 与设备实时分区表逐项比对，不一致即拒绝；confirm 必须传「WRITE-GPT」；长任务：返回 operationId，完成事件 edl.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `port` | string | 否 | 9008 端口，可选 |
| `xmls` | array | 是 | rawprogram XML 列表：路径字符串或 {path} 对象 |
| `xmls[].path` | string | 是 | XML 文件路径 |
| `imagesPath` | string | 是 | GPT 镜像所在目录 |
| `storage` | string | 否 | 可选值：`ufs`、`emmc`；默认 `"ufs"` |
| `confirm` | string | 是 | 固定值 `WRITE-GPT`；破坏性确认词，必须为 WRITE-GPT |

#### `edl_slot_switch`

- 标记：破坏性、含确认词

切换 EDL 设备的活动 A/B 槽位（修改 GPT 槽位元数据）；port 串口号；target 为 a 或 b；storage 为 ufs 或 emmc；confirm 必须传「SWITCH-SLOT」；长任务：返回 operationId，完成事件 edl.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `port` | string | 是 | 如 COM3 |
| `target` | string | 是 | 可选值：`a`、`b`；目标槽位 |
| `storage` | string | 否 | 可选值：`ufs`、`emmc`；默认 `"ufs"` |
| `confirm` | string | 是 | 固定值 `SWITCH-SLOT`；破坏性确认词，必须为 SWITCH-SLOT |

#### `edl_stop`

- 标记：普通

中断当前 EDL 长任务（刷写/备份/擦除）；无参数

参数：无

#### `edl_factory_reset`

- 标记：破坏性、含确认词

EDL 恢复出厂设置：擦除 userdata/metadata/frp 后复位设备；port 为 9008 端口（可选，缺省自动探测）；storage 为 ufs 或 emmc（可选，默认 ufs）；confirm 必须传确认词「RESET」；长任务：进度/日志走事件

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `port` | string | 否 | 9008 端口，可选 |
| `storage` | string | 否 | 可选值：`ufs`、`emmc`；存储类型，默认 ufs |
| `confirm` | string | 是 | 固定值 `RESET`；破坏性确认词，必须为 RESET |

#### `edl_backup_gpt`

- 标记：幂等/只读

EDL 备份 GPT 分区：读取分区表中所有 gpt 相关分区（gpt/gpt_both/gpt_main/gpt_backup）到 destDir 下 Violet_gpt_backup_<时间戳>/ 目录；storage 为 ufs 或 emmc（可选，默认 ufs）；长任务：进度/日志走事件

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `port` | string | 否 | 9008 端口，可选 |
| `storage` | string | 否 | 可选值：`ufs`、`emmc`；存储类型，默认 ufs |
| `destDir` | string | 是 | 本地保存目录 |

#### `edl_backup_modem_fingerprint`

- 标记：幂等/只读

EDL 备份基带指纹：读取 modemst1/modemst2（及 modem）分区到 destDir 下 Violet_Backup_Modem_backup_<时间戳>/ 目录；storage 为 ufs 或 emmc（可选，默认 ufs）；长任务：进度/日志走事件

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `port` | string | 否 | 9008 端口，可选 |
| `storage` | string | 否 | 可选值：`ufs`、`emmc`；存储类型，默认 ufs |
| `destDir` | string | 是 | 本地保存目录 |

#### `edl_force_oem`

- 标记：破坏性、含确认词

EDL 强开 OEM 解锁：擦除 frp 分区；port 为 9008 端口（可选，缺省自动探测）；storage 为 ufs 或 emmc（可选，默认 ufs）；confirm 必须传确认词「CONFIRM-UNLOCK」；长任务：进度/日志走事件

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `port` | string | 否 | 9008 端口，可选 |
| `storage` | string | 否 | 可选值：`ufs`、`emmc`；存储类型，默认 ufs |
| `confirm` | string | 是 | 固定值 `CONFIRM-UNLOCK`；破坏性确认词，必须为 CONFIRM-UNLOCK |

#### `edl_format_lun`

- 标记：破坏性、含确认词

EDL 格式化指定 LUN：清零该 LUN 内分区头部并擦除主备 GPT；port 为 9008 端口（可选）；lun 为 LUN 编号；storage 为 ufs 或 emmc（可选，默认 ufs）；⚠️ 高危不可逆：confirm 必须传确认词「FORMAT-LUN<n>」（如 FORMAT-LUN0）；请提前备份；长任务：进度/日志走事件

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `port` | string | 否 | 9008 端口，可选 |
| `storage` | string | 否 | 可选值：`ufs`、`emmc`；存储类型，默认 ufs |
| `lun` | string | 是 | 要格式化的 LUN 编号，如 0 |
| `confirm` | string | 是 | 破坏性确认词，必须为 FORMAT-LUN<编号>，如 FORMAT-LUN0 |

#### `edl_reboot_to_edl`

- 标记：普通

向 EDL 设备发送 power reset 命令，使其重启后重新进入 EDL；port 串口号；storage 为 ufs 或 emmc；长任务：返回 operationId，完成事件 edl.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `port` | string | 是 | 如 COM3 |
| `storage` | string | 否 | 可选值：`ufs`、`emmc`；默认 `"ufs"` |

#### `edl_reboot_to_recovery`

- 标记：破坏性、含确认词

经 ADB root 向 misc 写入固定 2048 字节恢复命令镜像并重启到 Recovery（写入前备份原 misc、写入后回读校验，不一致回滚）；需 ADB + root；confirm 必须传「MISC-REBOOT」

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `confirm` | string | 是 | 固定值 `MISC-REBOOT`；破坏性确认词，必须为 MISC-REBOOT |

#### `edl_reboot_to_fastbootd`

- 标记：破坏性、含确认词

经 ADB root 向 misc 写入固定 2048 字节 FastbootD 命令镜像并重启到 FastbootD（写入前备份原 misc、写入后回读校验，不一致回滚）；需 ADB + root；confirm 必须传「MISC-REBOOT」

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `confirm` | string | 是 | 固定值 `MISC-REBOOT`；破坏性确认词，必须为 MISC-REBOOT |

#### `edl_cloud_loaders`

- 标记：幂等/只读

获取高通 Firehose 云端编程器引导目录（只读联网）；无参数；返回 { ok, loaders }，条目含 displayName / brandName / folderName / downloadUrl / requiresOplusPackage / sortOrder / loaderType / firehoseProfile / authType

参数：无

#### `edl_cloud_download`

- 标记：幂等/只读

下载并缓存 edl_cloud_loaders 返回的云端引导包，解析出编程器、摘要与签名文件路径；downloadUrl 必填；其余字段取自目录条目；返回 { ok, programmer, digest, sig, cacheDir, fromCache }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `displayName` | string | 否 | — |
| `brandName` | string | 否 | — |
| `folderName` | string | 否 | — |
| `downloadUrl` | string | 是 | 引导包下载地址 |
| `requiresOplusPackage` | boolean | 否 | 默认 `false` |
| `sortOrder` | integer | 否 | 默认 `0` |
| `loaderType` | string | 否 | — |
| `firehoseProfile` | string | 否 | — |
| `authType` | string | 否 | — |

#### `edl_ocdt_analyze`

- 标记：幂等/只读

本地离线分析 OPLUS TDCO/OCDT 镜像：校验魔数/长度/头偏移，解密 geyixue 配置，解析项目号、变体、文件类型、匹配机型与 OSIG 信息；不访问设备、不联网；input 为 OCDT 镜像文件路径

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `input` | string | 是 | OCDT/TDCO 镜像文件路径 |
| `file` | string | 否 | input 的旧别名字段（兼容旧调用） |

#### `edl_ocdt_generate`

- 标记：幂等/只读

本地离线生成 OCDT 镜像（不访问设备、不联网）：projId 数字项目号（1–65535）；size 为 8mb（MTK）或 128kb（高通，默认）；variant 为 standard/fill02/geyixue_fill/mixed_projid；strId 可选字符串项目号（命中随包配置库时使用模板配置）；osigFile 可选 OSIG 备份文件；destDir 输出目录（受路径白名单约束）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `projId` | integer | 是 | 数字项目号 1–65535 |
| `size` | string | 否 | 可选值：`8mb`、`128kb`；默认 `"128kb"`；镜像规格：8mb MTK / 128kb 高通 |
| `variant` | string | 否 | 可选值：`standard`、`fill02`、`geyixue_fill`、`mixed_projid`；默认 `"standard"` |
| `strId` | string | 否 | 可选字符串项目号（如 LE2100），命中模板配置库 |
| `osigFile` | string | 否 | 可选 OSIG 备份文件（8mb 旧款 MTK 用） |
| `destDir` | string | 是 | 输出目录（受路径白名单约束） |

#### `edl_export_logs`

- 标记：幂等/只读

把本次会话的界面日志与底层通信日志本地打包为 zip（不上报、不联网）；destDir 为用户选择的保存目录（受路径白名单约束）；返回 zip 路径与行数统计

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `destDir` | string | 是 | zip 保存目录（受路径白名单约束） |

#### `twrp_read_table`

- 标记：幂等/只读

TWRP Recovery 模式读取分区表：su 后枚举 /dev/block/by-name 与 bootdevice/by-name，返回分区名列表；无参数

参数：无

#### `twrp_backup_partition`

- 标记：幂等/只读

TWRP 模式回读分区：partition 为分区名；destDir 为本地保存目录（输出 <partition>.img）；长任务：进度/日志走事件

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `partition` | string | 是 | 分区名，如 boot / super |
| `destDir` | string | 是 | 本地保存目录 |

#### `twrp_write_partition`

- 标记：破坏性、含确认词

TWRP 模式写入分区：partition 为分区名；file 为本地镜像文件路径；⚠️ 关键分区（super/system/vendor/GPT/引导/基带等）拒绝写入；boot/recovery 等可写分区 confirm 必须传「FLASH-BOOT」；长任务：进度/日志走事件

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `partition` | string | 是 | 分区名，如 boot |
| `file` | string | 是 | 本地镜像文件 |
| `confirm` | string | 是 | 固定值 `FLASH-BOOT`；破坏性确认词，必须为 FLASH-BOOT |

#### `twrp_erase_partition`

- 标记：破坏性、含确认词

TWRP 模式整分区擦除：partition 为分区名；整分区清零，不可恢复；⚠️ 关键分区及引导、校准、安全分区（boot/system/super/GPT/persist/sns/secdata 等）一律拒绝擦除；userdata/metadata/frp/cache/misc 等数据/状态分区可擦，confirm 必须传分区名本身；长任务：进度/日志走事件

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `partition` | string | 是 | 分区名，如 userdata |
| `confirm` | string | 是 | 破坏性确认词，必须与分区名一致，如 userdata |

### 可视刷写（vf_*）

#### `vf_load_rom_folder`

- 标记：幂等/只读

加载 ROM 解包目录（dir）：自动定位 images 目录并列出 rawprogram XML，返回 { romPath, imagesPath, isThirdParty, xmlFiles }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `dir` | string | 是 | ROM 目录 |

#### `vf_load_rom_file`

- 标记：普通

加载加密 ROM 文件并自动解密（file 为 .ofp 或 .ops），随后合并 super 分区、列出 XML，返回同 vf_load_rom_folder；长任务：进度走 log 事件

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `file` | string | 是 | .ofp / .ops 文件路径 |

#### `vf_parse_script`

- 标记：幂等/只读

解析小米 flash_all*.bat 线刷脚本（只读）：抽取 fastboot flash/erase/set_active 步骤，逐条标注分区名合法性、镜像存在性与受控闸门拒绝原因；slotA 为 true 时把 _ab 分区名映射为 _a；返回步骤清单与脚本信号，不执行任何设备命令

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `file` | string | 是 | .bat / .cmd 脚本绝对路径 |
| `slotA` | boolean | 否 | 默认 `false`；Slot A 精简模式：_ab 分区名映射为 _a |

#### `vf_detect`

- 标记：幂等/只读

检测当前连接的 ADB 或 Fastboot 设备（只读，不执行设备命令）；无参数；返回 mode（adb / fastboot / none）、serial、product、model、槽位与解锁状态

参数：无

#### `vf_read_table`

- 标记：幂等/只读

读取当前设备的分区表（只读）；mode：auto 自动探测（默认），adb 读取物理 GPT（需 root），fastboot 读取 getvar all 中的分区容量；返回 mode、serial、product 与 partitions 数组（含 name/lun/firstLba/lastLba/sizeBytes/sectorSize）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `mode` | string | 否 | 可选值：`auto`、`adb`、`fastboot`；默认 `"auto"`；读取模式：auto / adb / fastboot，默认 auto |

#### `vf_read_partitions`

- 标记：幂等/只读

ADB root 回读选定分区到本地（dd → pull，只读设备，不写分区）；destDir 输出目录（必填，须在安全输出目录内）；partitions 必填，每项需 name、lun、firstLba、lastLba、sizeBytes、sectorSize 且须与设备 GPT 完全一致（取自 vf_read_table）；extension 回读格式 img 或 bin（默认 img）；exportXml 是否生成 rawprogram XML（默认 false）；serial 可选，绑定分区表所属设备序列号；长任务：返回 operationId，进度事件 progress（带 operationId），完成事件 vf.done（subOperation=read，含 outputDir/files/xmlFiles）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `destDir` | string | 是 | 本地输出目录（必填） |
| `partitions` | array | 是 | 待回读分区数组，几何字段必须取自当前设备 vf_read_table |
| `extension` | string | 否 | 可选值：`img`、`bin`；默认 `"img"`；回读文件扩展名 img 或 bin，默认 img |
| `exportXml` | boolean | 否 | 默认 `false`；是否导出 rawprogram XML，默认 false |
| `serial` | string | 否 | 设备序列号（可选），异步会核对当前设备一致 |

#### `vf_backup_gpt`

- 标记：幂等/只读

ADB root 备份设备物理 GPT 到本地（只读设备）；destDir 必填输出目录；输出到 destDir 下 GPT_Backup_<时间戳>/ 目录，包含 gpt_main{lun}.bin 与 gpt_backup{lun}.bin；exportXml=true 时同时生成 rawprogram XML；serial 可选绑定设备；长任务：返回 operationId，进度事件 progress（带 operationId），完成事件 vf.done（subOperation=backup-gpt）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `destDir` | string | 是 | 本地输出根目录（必填） |
| `exportXml` | boolean | 否 | 默认 `false`；是否同步生成 rawprogram XML，默认 false |
| `serial` | string | 否 | 设备序列号（可选） |

#### `vf_write_selected`

- 标记：破坏性、含确认词

可视刷写向选定分区写入镜像（ADB 或 Fastboot）；mode 必填 adb 或 fastboot（不接受 auto）；partitions 必填，每项需 name、file 与完整几何字段（取自 vf_read_table，异步会再次核对设备 GPT）；reboot 写入完成后重启（默认 false）；serial 可选绑定设备；⚠️ 受 GuardPartitionWrite 限制：super/system/vendor/GPT/引导/基带等关键分区与只读分区一律拒绝；confirm 必须为「FLASH-BOOT」；长任务：返回 operationId，进度事件 progress（带 operationId），完成事件 vf.done（subOperation=write）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `mode` | string | 是 | 可选值：`adb`、`fastboot`；写入模式：adb 或 fastboot（必填） |
| `partitions` | array | 是 | 待写入分区数组，每项含 name/lun/firstLba/lastLba/sizeBytes/sectorSize 与本地 file |
| `reboot` | boolean | 否 | 默认 `false`；全部写入成功后重启设备，默认 false |
| `serial` | string | 否 | 设备序列号（可选） |
| `confirm` | string | 是 | 固定值 `FLASH-BOOT`；破坏性确认词，必须为 FLASH-BOOT |

#### `vf_erase_selected`

- 标记：破坏性、含确认词

可视刷写擦除选定分区（ADB 或 Fastboot）；mode 必填 adb 或 fastboot；partitions 必填，每项需 name 与完整几何字段（取自 vf_read_table，异步会再次核对设备 GPT）；serial 可选绑定设备；⚠️ 受 GuardPartitionErase 限制：关键/引导分区拒绝擦除，仅数据/状态分区可擦；confirm 必须为「ERASE」；长任务：返回 operationId，进度事件 progress（带 operationId），完成事件 vf.done（subOperation=erase）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `mode` | string | 是 | 可选值：`adb`、`fastboot`；擦除模式：adb 或 fastboot（必填） |
| `partitions` | array | 是 | 待擦除分区数组，几何字段必须取自当前设备 vf_read_table |
| `serial` | string | 否 | 设备序列号（可选） |
| `confirm` | string | 是 | 固定值 `ERASE`；破坏性确认词，必须为 ERASE |

#### `vf_replay_script`

- 标记：破坏性、含确认词

受控回放小米 flash_all*.bat/.cmd 脚本的勾选步骤（仅 Fastboot 模式）；file 必填，脚本绝对路径（.bat/.cmd，镜像位于脚本目录或 images/ 下）；selected 必填，勾选步骤索引数组（取自 vf_parse_script 的 index，从 0 开始）；slotA=true 时把 _ab 分区名映射为 _a；skipCrc/wipeData/lockBl/switchSlotA/autoReboot 为顶层布尔开关（默认 false）；serial 可选绑定设备；确认词按勾选步骤与后置选项动态组合：flash 需 FLASH-BOOT、erase 需 ERASE、set_active 或 switchSlotA 需 SWITCH-SLOT、wipeData 需 WIPE-DATA、lockBl 需 BL-LOCK，多个令牌用 + 连接（如 FLASH-BOOT+WIPE-DATA+BL-LOCK），未知令牌拒绝；⚠️ 每条命令执行前与执行中都会复核 GuardFastbootArguments 与分区门禁，被拒绝的步骤不可回放；长任务：返回 operationId，进度事件 progress（带 operationId），完成事件 vf.done（subOperation=script-replay）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `file` | string | 是 | flash_all*.bat/.cmd 脚本绝对路径 |
| `slotA` | boolean | 否 | 默认 `false`；Slot A 精简模式：_ab 分区名映射为 _a |
| `selected` | array | 是 | 勾选步骤索引数组（vf_parse_script 的 index，从 0 开始） |
| `skipCrc` | boolean | 否 | 默认 `false`；跳过 CRC 列表镜像校验（不勾选 CRC 步骤） |
| `wipeData` | boolean | 否 | 默认 `false`；回放结束后执行清除数据（需要 WIPE-DATA 确认词） |
| `lockBl` | boolean | 否 | 默认 `false`；回放结束后回锁 Bootloader（需要 BL-LOCK 确认词） |
| `switchSlotA` | boolean | 否 | 默认 `false`；回放结束后切换活动槽位到 A（需要 SWITCH-SLOT 确认词） |
| `autoReboot` | boolean | 否 | 默认 `false`；回放结束后自动重启 |
| `serial` | string | 否 | 设备序列号（可选） |
| `confirm` | string | 是 | 动态确认词：按勾选步骤与后置选项组合，flash 需 FLASH-BOOT、erase 需 ERASE、set_active/switchSlotA 需 SWITCH-SLOT、wipeData 需 WIPE-DATA、lockBl 需 BL-LOCK，多个令牌用 + 连接（如 FLASH-BOOT+WIPE-DATA+BL-LOCK），未知令牌拒绝 |

#### `vf_backup_batch`

- 标记：幂等/只读

ADB root 只读批量备份分区到本地（dd → pull，不写设备）；destDir 必填输出目录；不传 partitions 时备份完整 GPT 表（跳过 userdata）；传 partitions 时按显式选择回读（每项需 name 与完整几何字段，取自 vf_read_table）；includeFingerprint 默认 true，全表备份时是否包含 modemst1/modemst2/modem 基带指纹（false 跳过）；extension 回读格式 img 或 bin（默认 img）；exportXml 是否生成 rawprogram XML；serial 可选绑定设备；长任务：返回 operationId，进度事件 progress（带 operationId），完成事件 vf.done（subOperation=backup-batch）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `destDir` | string | 是 | 本地输出目录（必填） |
| `partitions` | array | 否 | 可选；显式待备份分区数组，省略时备份完整 GPT 表（跳过 userdata） |
| `extension` | string | 否 | 可选值：`img`、`bin`；默认 `"img"`；备份文件扩展名 img 或 bin，默认 img |
| `exportXml` | boolean | 否 | 默认 `false`；是否生成 rawprogram XML，默认 false |
| `includeFingerprint` | boolean | 否 | 默认 `true`；全表备份时是否包含基带指纹 modemst1/modemst2/modem，默认 true（包含） |
| `serial` | string | 否 | 设备序列号（可选） |

#### `vf_stop`

- 标记：幂等/只读

停止当前可视刷写长任务（回读/备份/写入/擦除/脚本回放）；无参数；无活动任务时返回 ok=false、cancelled=false，不抛异常；任务是否真正停止仍以对应 vf.done 完成事件为准

参数：无

### 欧加 Fastboot 线刷

#### `ouga_detect`

- 标记：幂等/只读

检测 ADB 设备（欧加线刷用），返回 { serials: string[] }；无参数

参数：无

#### `ouga_load_image_folder`

- 标记：幂等/只读

加载线刷镜像目录（dir），返回分区列表 [{ name, file, size, selected }]

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `dir` | string | 是 | 镜像目录 |

#### `ouga_load_aftersales_folder`

- 标记：幂等/只读

加载售后线刷包目录（dir，含 payload.bin），返回分区列表

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `dir` | string | 是 | — |

#### `ouga_unpack_payload`

- 标记：普通

解包欧加线刷 payload.bin（payload 为本地 payload.bin 路径）；解包输出固定到应用 images 目录；长任务：完成事件 ouga.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `payload` | string | 是 | payload.bin 路径 |
| `scheme` | string | 否 | 提取方案：all 或逗号分隔的分区名列表（可选，默认 all） |

#### `ouga_flash_start`

- 标记：破坏性、含确认词

欧加/OPPO 设备 Fastboot 线刷整包；dir 线刷包目录（必填）；partitions 分区对象数组 [{name,file}]（必填，文件须位于 dir 内）；mode 刷写模式：Normal 正常逐分区、Ab A/B 双槽刷写、Force 强制线刷（修复 Super：删除并重建 super 逻辑分区）、PureFastbootd 纯 FastbootD（仅刷 FastbootD 可刷分区）；abTargetSlot 为 mode=Ab 时的目标活动槽位（a 或 b，必填）；expectedProduct 期望机型代号：含 boot/init_boot/vendor_boot/dtbo/vbmeta/vbmeta_system/vbmeta_vendor/super，或 abl/xbl/tz/bootloader 等引导/系统分区的整包必填，须与 fastboot getvar product 一致，仅纯用户数据分区包（userdata/metadata/cache 等）可省略；fbdMode 先重启到 FastbootD；clearData 刷后清空数据；autoReboot 刷后自动重启；partitionTableValidation 刷前校验分区镜像完整性；aftersalesMode 显式售后三态（fb 普通 Fastboot、fbd FastbootD、brick 自动恢复），与 fbdMode/autoBrickRecovery 同时传入时必须一致，旧布尔开关仅在未传 aftersalesMode 时生效；autoBrickRecovery 售后包自动恢复（强制 fastbootd + 自动重启）；⚠️ 整机刷写覆盖关键分区：confirm 必须传确认词「OUGA-FLASH」；长任务：完成事件 ouga.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `mode` | string | 是 | 可选值：`Normal`、`Ab`、`Force`、`PureFastbootd` |
| `dir` | string | 是 | — |
| `expectedProduct` | string | 否 | 正则 `^[A-Za-z0-9_-]{1,64}$`；期望机型代号；含 boot/init_boot/vendor_boot/dtbo/vbmeta/super 或 abl/xbl/tz/bootloader 等引导/系统分区的整包必填，须与 fastboot getvar product 一致（大小写不敏感）；仅纯用户数据分区包（userdata/metadata/cache 等）可省略 |
| `clearData` | boolean | 否 | 默认 `false` |
| `autoReboot` | boolean | 否 | 默认 `false` |
| `fbdMode` | boolean | 否 | 默认 `false` |
| `partitionTableValidation` | boolean | 否 | 默认 `false` |
| `autoBrickRecovery` | boolean | 否 | 默认 `false` |
| `aftersalesMode` | string | 否 | 可选值：`fb`、`fbd`、`brick`；售后包显式三态：fb 普通 Fastboot、fbd FastbootD、brick 自动恢复；与旧布尔开关同时传入时必须一致，冲突会被程序拒绝；未传时旧布尔开关按原逻辑生效 |
| `abTargetSlot` | string | 否 | 可选值：`a`、`b`；mode=Ab 时的目标活动槽位（a 或 b，A/B 通刷必填） |
| `partitions` | array | 是 | — |
| `confirm` | string | 是 | 固定值 `OUGA-FLASH`；破坏性确认词，必须为 OUGA-FLASH |

#### `ouga_cancel`

- 标记：幂等/只读

取消当前 ouga 长任务（解包 / 线刷 / 云解包）；无参数；无活动任务时返回 ok=false、cancelled=false，不抛异常；任务是否真正停止仍以 ouga.done 完成事件为准

参数：无

#### `ouga_arb_check`

- 标记：幂等/只读

只读 ARB 熔断检测：mode=device 经 ADB root 回读 xbl_config 解析设备 ARB 索引；mode=image 解析本地 xbl_config 镜像文件（image 路径）；返回 deviceArb / firmwareArb / risk 与三行结论；只读，不写入任何 ARB 相关分区

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `mode` | string | 否 | 可选值：`device`、`image`；默认 `"device"`；device 回读当前设备，image 解析本地镜像 |
| `image` | string | 否 | 本地 xbl_config 镜像路径（mode=image 时使用） |

#### `ouga_fix_fastbootd`

- 标记：破坏性、含确认词

修复欧加设备 FastbootD 引导链：从同版本全量包目录（dir）或显式 images 列表 [{name,file}] 解析关键分区并刷入；expectedProduct 必填，先与 fastboot getvar product 比对并校验解锁状态；confirm 必须传「OUGA-FBD-FIX」；长任务：返回 operationId，完成事件 ouga.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `dir` | string | 否 | 同版本全量包目录（与 images 至少提供一项） |
| `images` | array | 否 | 显式关键分区镜像列表 |
| `images[].name` | string | 是 | — |
| `images[].file` | string | 是 | — |
| `expectedProduct` | string | 是 | 正则 `^[A-Za-z0-9_-]{1,64}$`；期望机型代号（必填） |
| `confirm` | string | 是 | 固定值 `OUGA-FBD-FIX`；破坏性确认词，必须为 OUGA-FBD-FIX |

#### `ouga_auto_brick`

- 标记：破坏性、含确认词

欧加售后包自动恢复：按 brand/series/device 查询云端最新售后包 → 下载 → 解包 → 进入 FastbootD 线刷；confirm 必须传「OUGA-BRICK」；长任务：返回 operationId，完成事件 ouga.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `brand` | string | 是 | — |
| `series` | string | 是 | — |
| `device` | string | 是 | — |
| `confirm` | string | 是 | 固定值 `OUGA-BRICK`；破坏性确认词，必须为 OUGA-BRICK |

### 系统降级助手

#### `downgrade_run`

- 标记：破坏性、含确认词

执行系统降级流程；downloadDir 下载目录（必填，必须是安全的用户输出目录）；port 设备端口（默认 8500）；pkgIndex 降级包索引（默认 0）；queryOnly 仅查询；pushOnlyFile 仅推送指定文件；apkPath 可选降级 APK；installApkBeforeQuery 查询前先安装 APK（不能与 queryOnly=true 同时使用）；⚠️ 实际降级刷写时 confirm 必须传确认词「DOWNGRADE」（queryOnly 查询场景可传任意值）；长任务：进度/完成走 log 事件

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `port` | number | 否 | 默认 `8500` |
| `pkgIndex` | number | 否 | 默认 `0` |
| `downloadDir` | string | 是 | — |
| `queryOnly` | boolean | 否 | 默认 `false` |
| `pushOnlyFile` | string | 否 | — |
| `apkPath` | string | 否 | — |
| `installApkBeforeQuery` | boolean | 否 | 默认 `false` |
| `confirm` | string | 是 | 固定值 `DOWNGRADE`；破坏性确认词，实际降级刷写时必须为 DOWNGRADE |

#### `downgrade_cancel`

- 标记：幂等/只读

取消当前降级助手长任务；无参数；无活动任务时返回 ok=false、cancelled=false，不抛异常；任务是否真正停止仍以降级完成事件为准

参数：无

### Payload 解析与解包

#### `payload_parse`

- 标记：幂等/只读

解析 payload.bin 或通用 zip（input 路径），返回 { ok, isGenericZip, partitions, metadata, error }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `input` | string | 是 | payload.bin / zip 路径 |

#### `payload_extract`

- 标记：普通

从 payload.bin 解包指定分区镜像；input 输入文件；outDir 输出目录；names 分区名数组（如 ["boot","dtbo"]）；长任务：完成事件 payload.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `input` | string | 是 | — |
| `outDir` | string | 是 | — |
| `names` | array | 是 | — |

#### `payload_cancel`

- 标记：普通

取消进行中的 payload 解包/提取；无参数

参数：无

### 模块专区

#### `module_hidden_root`

- 标记：破坏性、含确认词

为设备构建隐藏 ROOT 环境：zipPath 为本地隐藏环境资源包（.7z 文件，必须已存在）；schemes 注入方案数组（如 sukiSu/magisk）；extraLsp 附加 LSPosed；rescueModule 生成救援模块；该操作会修改系统模块并重启设备，confirm 必须传「HIDDEN-ROOT」；长任务：完成事件 module.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `zipPath` | string | 是 | 本地隐藏环境资源包 .7z 路径（必须存在） |
| `schemes` | array | 是 | — |
| `extraLsp` | boolean | 否 | 默认 `false` |
| `extraSusfs` | boolean | 否 | 默认 `false` |
| `rescueModule` | boolean | 否 | 默认 `false` |
| `confirm` | string | 是 | 固定值 `HIDDEN-ROOT`；破坏性确认词，必须为 HIDDEN-ROOT |

#### `module_download_package`

- 标记：普通

返回隐藏 ROOT 依赖资源包（蓝奏云分享页）的下载地址，无需参数，固定返回 V7.0 包链接

参数：无

#### `module_install_detect_apps`

- 标记：破坏性、含确认词

安装隐藏 ROOT 检测规避所需的应用（apps 为应用标识数组）；该操作会静默安装 APK，confirm 必须传「INSTALL-DETECT」；长任务：完成事件 module.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `apps` | array | 是 | — |
| `confirm` | string | 是 | 固定值 `INSTALL-DETECT`；破坏性确认词，必须为 INSTALL-DETECT |

#### `module_install`

- 标记：破坏性、含确认词

安装本地模块 zip 到设备（files 为 zip 路径数组）；自动探测 ROOT 管理器并分派 ksud/apd/magisk 命令；多管理器并存时传 manager 指定选择；install 会调用 su，confirm 必须传「MODULE-INSTALL」；长任务：完成事件 module.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `files` | array | 是 | — |
| `manager` | string | 否 | 多管理器并存时用户选择的管理器标签（KernelSU/SukiSU Ultra、APatch、Magisk） |
| `confirm` | string | 是 | 固定值 `MODULE-INSTALL`；破坏性确认词，必须为 MODULE-INSTALL |

#### `module_cancel`

- 标记：幂等/只读

取消当前模块专区长任务（隐藏 ROOT / 检测应用安装 / 模块安装）；无参数；无活动任务时返回 ok=false、cancelled=false，不抛异常；任务是否真正停止仍以 module.done 完成事件为准

参数：无

### 传输、文件、应用与备份管理

#### `contacts_export_vcf`

- 标记：破坏性、含确认词

导出设备通讯录到本地 VCF 文件（savePath 输出路径，不能覆盖已有文件），返回 { ok, count, error }；confirm 必须传「CONTACTS-EXPORT」

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `savePath` | string | 是 | — |
| `confirm` | string | 是 | 固定值 `CONTACTS-EXPORT`；确认词，必须为 CONTACTS-EXPORT |

#### `transfer_push`

- 标记：破坏性、含确认词

ADB 推送本地文件到设备；local 本地路径；remote 设备目标路径（如 /sdcard/Download/x.zip）；confirm 必须传「ADB-TRANSFER」；长任务：完成事件 transfer.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `local` | string | 是 | — |
| `remote` | string | 是 | — |
| `confirm` | string | 是 | 固定值 `ADB-TRANSFER`；确认词，必须为 ADB-TRANSFER |

#### `transfer_pull`

- 标记：普通

ADB 从设备拉取文件到本地目录；remote 设备路径；destDir 本地目标目录；长任务：完成事件 transfer.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `remote` | string | 是 | — |
| `destDir` | string | 是 | — |

#### `transfer_push_many`

- 标记：破坏性、含确认词

批量 ADB 推送本地文件到设备目录；files 必填，元素可为本地路径字符串或 {local, remote} 对象；remoteDir 必填（设备目标目录）；confirm 必须传「ADB-TRANSFER」；长任务：完成事件 transfer.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `files` | array | 是 | — |
| `files[].local` | string | 是 | — |
| `files[].remote` | string | 否 | — |
| `remoteDir` | string | 是 | 设备目标目录，如 /sdcard/Download/ |
| `confirm` | string | 是 | 固定值 `ADB-TRANSFER`；确认词，必须为 ADB-TRANSFER |

#### `transfer_pull_many`

- 标记：普通

批量 ADB 从设备拉取文件到本地目录；remotes 必填（设备文件路径数组）；destDir 必填（本地目标目录）；长任务：完成事件 transfer.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `remotes` | array | 是 | — |
| `destDir` | string | 是 | — |

#### `transfer_cancel`

- 标记：幂等/只读

取消当前 ADB 传输任务；无参数；返回 { ok, cancelled, message }；任务是否真正停止以 transfer.done 为准

参数：无

#### `fs_root_probe`

- 标记：幂等/只读

探测当前 ADB 设备是否授予 ROOT（su -c id，识别 uid=0(root)）；探测失败降级为非 root，不抛异常；返回 { ok, root, detail }

参数：无

#### `fs_list`

- 标记：幂等/只读

列出设备指定目录下的一级条目（目录优先，含名称/路径/是否目录/修改时间/模式/扩展名/是否可预览）；path 为绝对设备路径；root 为 true 时经 su 浏览根目录，未授权时返回 reason=no-root

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `path` | string | 是 | — |
| `root` | boolean | 否 | 默认 `false` |

#### `fs_create`

- 标记：破坏性、含确认词

在设备指定目录下新建文件或文件夹；parent 父目录；name 单段名称（执行前二次校验，拒绝 . .. 路径分隔符与 shell 元字符）；kind 为 file 或 dir；root 为 true 时经 su 创建；confirm 必须传「ADB-TRANSFER」

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `parent` | string | 是 | — |
| `name` | string | 是 | — |
| `kind` | string | 是 | 可选值：`file`、`dir` |
| `root` | boolean | 否 | 默认 `false` |
| `confirm` | string | 是 | 固定值 `ADB-TRANSFER`；确认词，必须为 ADB-TRANSFER |

#### `fs_delete`

- 标记：破坏性、含确认词

删除设备上的单个文件或目录；parent 父目录；name 单段名称；recursive 为 true 时允许递归删除目录（文件忽略该参数）；root 为 true 时经 su 删除；受保护系统路径（/、/system、/data/adb、/vendor 等）一律拒绝；confirm 必须传「FS-DELETE」

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `parent` | string | 是 | — |
| `name` | string | 是 | — |
| `recursive` | boolean | 否 | 默认 `false` |
| `root` | boolean | 否 | 默认 `false` |
| `confirm` | string | 是 | 固定值 `FS-DELETE`；确认词，必须为 FS-DELETE |

#### `fs_preview`

- 标记：幂等/只读

预览设备上的图片文件（jpg/jpeg/png/bmp/gif）；先 stat 大小，超过 4 MiB 直接拒绝并提示改用拉取到本地；小图经 exec-out cat 读取后以 base64 JSON 返回；path 为绝对设备路径

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `path` | string | 是 | — |

#### `app_resolve_names`

- 标记：幂等/只读

解析设备上已安装应用包名 → 应用名与版本，返回 [{ pkg, appName, version }]

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `packages` | array | 是 | — |

#### `app_root_install`

- 标记：破坏性、含确认词

以 root 权限静默安装 APK 到设备（apk 为本地 APK 路径）；confirm 必须传「INSTALL-ROOT」；同步执行：等待安装完成后返回 { ok:true }（无事件推送，可能耗时较长）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `apk` | string | 是 | — |
| `confirm` | string | 是 | 固定值 `INSTALL-ROOT`；确认词，必须为 INSTALL-ROOT |

#### `app_install_apks`

- 标记：破坏性、含确认词

批量安装本地 APK 到设备（root 可用时静默安装，否则普通 adb install）；files 为 APK 路径数组（仅支持 .apk / .apk.数字）；confirm 必须传「INSTALL-ROOT」；同步返回批量结果

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `files` | array | 是 | — |
| `confirm` | string | 是 | 固定值 `INSTALL-ROOT`；确认词，必须为 INSTALL-ROOT |

#### `app_freeze`

- 标记：破坏性、含确认词

冻结（禁用）设备上的指定应用包；packages 为包名数组；confirm 必须传「APP-FREEZE」；同步返回批量结果

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `packages` | array | 是 | — |
| `confirm` | string | 是 | 固定值 `APP-FREEZE`；确认词，必须为 APP-FREEZE |

#### `app_unfreeze`

- 标记：破坏性、含确认词

解冻（重新启用）设备上的指定应用包；packages 为包名数组；confirm 必须传「APP-UNFREEZE」；同步返回批量结果

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `packages` | array | 是 | — |
| `confirm` | string | 是 | 固定值 `APP-UNFREEZE`；确认词，必须为 APP-UNFREEZE |

#### `app_clear_data`

- 标记：破坏性、含确认词

清除设备上指定应用的数据（不可恢复）；packages 为包名数组；confirm 必须传「APP-CLEAR-DATA」；同步返回批量结果

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `packages` | array | 是 | — |
| `confirm` | string | 是 | 固定值 `APP-CLEAR-DATA`；破坏性确认词，必须为 APP-CLEAR-DATA |

#### `app_freeze_miui_updater`

- 标记：破坏性、含确认词

冻结小米系统更新应用（com.android.updater）；confirm 必须传「MIUI-UPDATER-FREEZE」；返回 { ok, detail }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `confirm` | string | 是 | 固定值 `MIUI-UPDATER-FREEZE`；确认词，必须为 MIUI-UPDATER-FREEZE |

#### `app_restore_miui_updater`

- 标记：破坏性、含确认词

恢复小米系统更新应用（com.android.updater）；confirm 必须传「MIUI-UPDATER-RESTORE」；返回 { ok, detail }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `confirm` | string | 是 | 固定值 `MIUI-UPDATER-RESTORE`；确认词，必须为 MIUI-UPDATER-RESTORE |

### 基础维护、回读、GPT 备份与小米线刷

#### `basic_adb_exec`

- 标记：破坏性、含确认词

在 ADB 设备上执行 shell 命令并同步返回输出；只读白名单：getprop、ls、cat、id、whoami、uname、df、dumpsys、stat、content query；settings 仅 get/list；wm 仅 size/density；service 仅 list；pm 仅 list/path/dump/uninstall（uninstall 需一个合法包名，是本工具唯一的设备写入路径）；command 中出现 ; & | $ 反引号 < > 换行/回车或反斜杠会被拒绝；root 为 true 时优先 su 再退化为 adb root（失败报错）；返回 { ok, out }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `command` | string | 是 | shell 命令，如 getprop ro.product.model |
| `root` | boolean | 否 | 默认 `false`；是否以 root 权限执行 |
| `confirm` | string | 否 | 执行 pm uninstall 卸载应用时传 ADB-UNINSTALL；只读查询可留空 |

#### `basic_fix_adb`

- 标记：幂等/只读

重启 ADB 服务（kill-server → start-server）并重新枚举设备，用于修复 ADB 异常/掉线；无参数，返回 { ok, out }

参数：无

#### `basic_switch_mtp`

- 标记：破坏性、含确认词

将设备 USB 配置切换为 MTP+ADB（需 root），用于修复文件传输模式；confirm 必须传「BASIC-USB-CONFIG」；返回 { ok, out }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `confirm` | string | 否 | 固定值 `BASIC-USB-CONFIG`；破坏性确认词，必须为 BASIC-USB-CONFIG |

#### `basic_force_usb_settings`

- 标记：破坏性、含确认词

强制开启设备 USB 相关安全设置（小米 USB 安全设置等）：development_settings_enabled=1、usb_mi_debug=0、MTP+ADB（需 root）；confirm 必须传「BASIC-USB-CONFIG」；返回 { ok, out }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `confirm` | string | 否 | 固定值 `BASIC-USB-CONFIG`；破坏性确认词，必须为 BASIC-USB-CONFIG |

#### `basic_read_ddr`

- 标记：幂等/只读

读取设备 DDR 版本/类型信息（一加等机型，探测 getprop / proc / dmesg 多个来源，需 root）；无参数，返回 { ok, out }

参数：无

#### `basic_read_partition`

- 标记：普通

ADB root 回读指定分区到本地（dd → pull）；partition 分区名（如 boot）；destDir 本地保存目录；长任务：进度走 progress 事件

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `partition` | string | 是 | 分区名，如 boot / system / vendor |
| `destDir` | string | 是 | 本地保存目录 |

#### `basic_backup_gpt`

- 标记：普通

ADB root 备份设备 GPT 分区表到本地（优先 by-name/gpt；无 gpt 分区时读取主 GPT 和磁盘末尾备份 GPT，输出 gpt.bin / gpt_backup.bin）；destDir 本地保存目录；长任务：进度走 progress 事件

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `destDir` | string | 是 | 本地保存目录（输出 gpt.bin） |

#### `basic_xiaomi_flash`

- 标记：破坏性、含确认词

小米官方线刷：dir 为刷机包目录（含 images/ 子目录的 *.img 镜像）；expectedProduct 为期望机型代号（必填，刷写前与设备 getvar product 强制比对）；clearData 是否清除数据（默认 false，保留数据时跳过 userdata/metadata/frp 镜像；clearData=true 时确认词必须含 WIPE-DATA）；lockBl 是否回锁 Bootloader（默认 false；lockBl=true 时确认词必须含 BL-LOCK）；confirm 语法：基础词 XIAOMI-FLASH，清除数据追加 WIPE-DATA，回锁追加 BL-LOCK（XIAOMI-FLASH+WIPE-DATA+BL-LOCK），显式跳过 anti 核对追加 SKIP-ARB-CHECK（XIAOMI-FLASH+SKIP-ARB-CHECK，人工担责并留审计日志）；需设备处于 fastboot 且 Bootloader 已解锁；同步返回仅表示任务已启动，最终成败由 basic.done 事件返回

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `dir` | string | 是 | 刷机包目录，含 images/*.img |
| `expectedProduct` | string | 是 | 期望机型代号（如 casablanca），必填 |
| `clearData` | boolean | 否 | 默认 `false` |
| `lockBl` | boolean | 否 | 默认 `false` |
| `confirm` | string | 是 | 破坏性确认词，可组合：基础词 XIAOMI-FLASH；清除数据追加 +WIPE-DATA；回锁追加 +BL-LOCK；显式跳过 anti 防回滚核对追加 +SKIP-ARB-CHECK（人工担责，审计留痕） |

#### `basic_enable_diag_port`

- 标记：破坏性、含确认词

强开基带调试端口：ADB root 后写入 diag,adb 相关 setprop；切换后需重插 USB；confirm 必须传「BASIC-USB-CONFIG」

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `confirm` | string | 否 | 固定值 `BASIC-USB-CONFIG`；破坏性确认词，必须为 BASIC-USB-CONFIG |

#### `basic_stop`

- 标记：幂等/只读

取消当前基础长任务（分区回读、GPT 备份、小米线刷及 TWRP 分区操作）；无参数；无活动任务时返回 ok=false，不抛异常；任务是否真正停止仍以对应 *.done 完成事件为准

参数：无

### 独立固件包与脚本工具

#### `tools_super_merge`

- 标记：普通

合并散包目录中的分区镜像为 super.img（本地文件操作）；imagesDir 必填；superDef 可选（缺省自动查找 super_def*.json）；outputDir 可选（默认输出到 imagesDir）

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `imagesDir` | string | 是 | 散包目录 |
| `superDef` | string | 否 | super_def*.json 路径（可选） |
| `outputDir` | string | 否 | 输出目录（可选） |

#### `tools_ofp_extract`

- 标记：普通

解包 OFP 固件包到本地目录（本地文件操作）；file 必填；outputDir 可选；返回 { ok, outputDir, keyTier, files, count }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `file` | string | 是 | OFP 文件路径 |
| `outputDir` | string | 否 | 输出目录（可选） |

#### `tools_ops_extract`

- 标记：普通

解包 OPS 固件包到本地目录（本地文件操作）；file 必填；outputDir 可选；返回 { ok, outputDir, mbox, files, count }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `file` | string | 是 | OPS 文件路径 |
| `outputDir` | string | 否 | 输出目录（可选） |

#### `tools_ofp_super_merge`

- 标记：普通

合并 OFP 分段 Super 镜像为完整镜像（本地文件操作）；directory 为分段目录（必填）；output 为输出文件路径（必填）；segments 可选，显式指定分段文件列表

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `directory` | string | 是 | 分段目录 |
| `output` | string | 是 | 输出文件路径 |
| `segments` | array | 否 | 可选，显式分段文件列表 |

#### `tools_flash_script`

- 标记：普通

根据分区镜像列表生成 fastboot flash.bat 脚本（仅本地文件操作，不执行刷写）；outputDir 必填；partitions 必填，每项含 name、file，可选 slot；setActiveSlot 可选（a 或 b）；返回 { ok, scriptPath, partitions }

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `outputDir` | string | 是 | 脚本输出目录 |
| `setActiveSlot` | string | 否 | 可选，生成 set_active 槽位命令（a 或 b） |
| `partitions` | array | 是 | — |
| `partitions[].name` | string | 是 | — |
| `partitions[].file` | string | 是 | — |
| `partitions[].slot` | string | 否 | — |

### 欧加云解包

#### `ouga_extract_partition`

- 标记：普通

欧加全量包云解包：source 为 http(s) 链接或本地 payload 路径；outDir 输出目录（默认 OugaWebUiImages）；scheme 为提取方案（all 全部分区，或逗号分隔的分区名列表，如 boot,init_boot）；长任务：进度走 progress 事件，完成事件 ouga.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `source` | string | 是 | 全量包下载链接或本地 payload 路径 |
| `outDir` | string | 否 | 输出目录（可选） |
| `scheme` | string | 否 | 提取方案：all 或 boot,init_boot 等分区名列表（可选） |
| `sha256` | string | 否 | 可选，64 位十六进制 SHA-256；传入时解包前校验，不传则结果带 warning |

### AVB 分析与离线重签

#### `avb_analyze`

- 标记：幂等/只读

本地只读分析 vbmeta.img：解析 AVB0 头部与描述符区，返回主公钥位数与 SHA-256 指纹、链式分区公钥指纹、算法名、rollback index、flags，并给出旧方案 / 需改回 AOSP 签名的判定提示；不修改文件、不访问设备、不联网

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `input` | string | 是 | vbmeta.img 文件路径 |
| `file` | string | 否 | input 的旧别名字段（兼容旧调用） |
| `vbmetaPath` | string | 否 | input 的别名字段（兼容旧调用） |

#### `avb_sign`

- 标记：破坏性、含确认词

离线重签 AVB 镜像（本地文件操作，不写设备）：mode 为 nonChained / chained / aosp；images 为分区名到镜像路径的映射（仅允许 vbmeta、vbmeta_system、boot、init_boot），也可用同名顶层字段；outputDir 输出目录（可选，默认在首个镜像同目录生成 VioletAVB_<时间戳>）；useOriginalSalt 默认 false；keySelection 为 0 自动 / 1 RSA4096 / 2 RSA2048；keyFile 可选签名私钥（.pem/.pk8）；写入前备份原镜像，写后回读校验；confirm 必须传「AVB-SIGN」；长任务：返回 operationId，完成事件 avb.done

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `mode` | string | 是 | 可选值：`nonChained`、`chained`、`aosp`；默认 `"nonChained"`；重签方案 |
| `images` | object | 否 | 分区名到镜像路径的映射，键仅允许 vbmeta / vbmeta_system / boot / init_boot |
| `vbmeta` | string | 否 | vbmeta.img 路径（images.vbmeta 的顶层写法） |
| `vbmeta_system` | string | 否 | vbmeta_system.img 路径 |
| `boot` | string | 否 | boot.img 路径 |
| `init_boot` | string | 否 | init_boot.img 路径 |
| `useOriginalSalt` | boolean | 否 | 默认 `false` |
| `keySelection` | integer | 否 | 可选值：`0`、`1`、`2`；默认 `0`；0 按算法自动 / 1 RSA4096 / 2 RSA2048 |
| `keyFile` | string | 否 | 可选签名私钥文件 .pem/.pk8 |
| `outputDir` | string | 否 | 输出根目录（可选） |
| `destDir` | string | 否 | outputDir 的别名字段 |
| `confirm` | string | 是 | 固定值 `AVB-SIGN`；破坏性确认词，必须为 AVB-SIGN |

### 事件查询

#### `violet_get_events`

- 标记：幂等/只读

查询 VioletToolBox 事件流，用于轮询长任务的日志、进度与完成事件（含 log、progress、basic.done、edl.done、ouga.done、vf.done、twrp.done、payload.done、patch.done、repair.done、repair.confirm、module.done、transfer.done、avb.done、downgrade.done、romExtract.done 等）；afterSeq 传上次返回的 lastSeq 只取新增事件，不填返回全部事件（最多 2000 条）；事件 args 结构：log 为 { channel, level, message }，progress 为 { percent, operationId? }，*.done 为 { ok, error?, operationId?, subOperation?, operation?, epoch? }，repair.confirm 为 { requestId, message } 并需配合 repair_confirm 应答

| 参数 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `afterSeq` | number | 否 | 只返回序号大于 afterSeq 的事件；不填返回全部事件（最多 2000 条） |
