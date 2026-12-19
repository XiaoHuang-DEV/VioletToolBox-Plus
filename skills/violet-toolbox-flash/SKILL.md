---
name: violet-toolbox-flash
description: 通过 VioletToolBox 随软件提供的 MCP 服务（violet-toolbox）安全完成 Android 设备刷机、分区回读/备份、可视刷写、高通 EDL、欧加/小米线刷、TWRP 操作与刷机前检查；用户提到刷机、线刷、EDL 9008、Fastboot、TWRP、可视刷写、欧加/OPPO/一加/Realme、小米线刷、分区表、分区备份、GPT 备份、MCP Agent 刷机或需要调用 violet-toolbox MCP 时使用本技能
---

# VioletToolBox 刷机 Agent 调用指南

本技能约束 AI 通过 `violet-toolbox` MCP 服务完成刷机相关任务；所有工具与 VioletToolBox 桌面端共享同一套安全门禁，Agent 不得绕过这些门禁

配套参考：

- 全部工具的参数速查：[references/tools.md](references/tools.md)
- 按场景编排的完整调用序列：[references/workflows.md](references/workflows.md)
- 确认词语法、事件契约与错误处理：[references/confirm-words.md](references/confirm-words.md)

## 1. 接入与前置条件

- 首次使用先正常启动 VioletToolBox 图形界面并同意免责声明；未同意或版本不符时 MCP 会拒绝启动或拦截工具调用
- MCP 以 stdio 启动，不带窗口：

```json
{
  "mcpServers": {
    "violet-toolbox": {
      "command": "C:\\path\\to\\VioletToolBox.exe",
      "args": ["--mcp-stdio"]
    }
  }
}
```

把 `command` 换成实际安装路径；服务名 `violet-toolbox`，所有工具名使用下划线小写形式（如 `edl_flash_partitions`）

- 当前共 146 个工具：145 个设备与固件工具，加 1 个事件查询工具 `violet_get_events`；实际可用工具以客户端 `tools/list` 为准
- 长任务受理后立即返回 `{ "ok": true, "operationId": ... }`，结果通过 `violet_get_events` 轮询获取，不要因为工具立即返回就认定刷机已经完成
- 同一时刻只允许一个设备长任务；看到“任务通道已关闭/已有任务在运行”时先等待或取消原任务，不要并行启动第二个刷写

## 2. 安全红线

1. **破坏性操作必须获得用户针对具体操作的明确同意；** 用户在对话中确认了设备、目标固件/分区、清数据与回锁选项后，才可调用 `Destructive` 工具并填写 `confirm`；不要替用户猜测或默认开启 `clearData`/`wipeData`/`lockBl`/`formatDataAfter`
2. **先只读识别，再动手；** 任何刷写前先调用对应的只读工具确认当前模式、序列号、机型代号和分区表；多台设备同时连接时停止并让用户只保留一台，不要猜 `port`、`serial` 或 `expectedProduct`
3. **先预检后写入；** EDL 选定分区刷写必须先调用 `edl_flash_preflight`，只有 `ready == true` 且 `errors` 为空时才允许进入 `edl_flash_partitions`；两次调用保持相同的分区、镜像、存储类型和后置选项，刷写调用再补上有效的 `confirm`（`expectedProduct` 不参与 preflight，在刷写阶段与设备/包项目号比对）
4. **严格使用设备实时数据；** 分区几何字段（`lun`/`start`/`end`/`size`/`firstLba`/`lastLba`/`sizeBytes`/`sectorSize`）必须原样取自当前设备的 `edl_read_partition_table`、`vf_read_table` 或 `vf_parse_script` 输出；不要手工推算、改写或沿用另一台设备的行数据
5. **不得绕过闸门；** 禁止用 `exec_command` 拼接 `adb`/`fastboot` 的写入、擦除、格式化、回锁命令绕过本技能中的受控刷写工具；`exec_command` 只用于只读排障；遇到关键分区拒绝、容量不一致、机型不符、序列号不符、确认词错误时立即停止并如实报告，不要换参数或换工具反复试探
6. **界面专属入口不要硬凑；** 文件选择对话框（`file.pick*`、`folder.pick`）、设备信息另存为、窗口控制与打开命令行/设备管理器、Skill 导出与 MCP 目录查询仅在桌面界面提供；对应能力在 MCP 中由路径参数或专用工具直接完成
7. **发现失败立即止损；** 同步错误 `{ ok: false, error }` 或异步完成事件 `*.done` 中 `ok == false` 都表示失败或取消；先报告错误与已完成步骤，不要自动重刷；写入中途取消可能延后到当前分区落盘后生效，须如实告知用户

## 3. 选择刷机路径

| 用户目标 | 首选工具路径 | 完成事件 |
| --- | --- | --- |
| 查看设备/ADB/Fastboot 状态 | `device_list`、`device_status`、`vf_detect` | 同步返回 |
| 通用 Fastboot/ADB 分区写入、擦除、回读、GPT 备份、脚本回放 | `vf_*` 可视刷写工具 | `vf.done` |
| 小米官方线刷包 | `basic_xiaomi_flash`；或在 `vf_parse_script` 核对后使用 `vf_replay_script` | `basic.done` / `vf.done` |
| 欧加/OPPO/一加/Realme Fastboot 整包 | `ouga_*` 欧加线刷工具 | `ouga.done` |
| 高通 EDL 9008 选定分区刷写/擦除/整包/备份 | `edl_*` 工具 | `edl.done` |
| TWRP Recovery 分区回读/写入/擦除 | `twrp_*` 工具 | `twrp.done` |
| 固件查询、下载与解包 | `rom_*`、`download_*`、`payload_*`、`vf_load_rom_folder`、`vf_load_rom_file`、`ouga_unpack_payload` | 见各工具说明 |
| Super 修复与脱机修补/ROOT | `repair_run` 流程；只读规划用 `patch_schemes`、`patch_plan_offline`、`patch_auto_root_probe`、`root_detect_manager`、`avb_analyze`；执行用 `patch_offline_run`、`patch_auto_root_run`、`patch_gki_build`、`patch_flash_patched_image`、`avb_sign` | `repair.done` / `patch.done` / `avb.done` |
| 模块、传输、文件、应用、投屏 | 对应 `module_*`、`transfer_*`、`fs_*`、`app_*`、`mirror_*` 工具 | 见 [references/tools.md](references/tools.md) |

不能确定用户要的是“整包”还是“只刷某个分区”时先追问；不要擅自把分区刷写扩大为整包刷写

## 4. 长任务与事件轮询

调用长任务后按以下循环执行：

1. 记录返回的 `operationId`（部分旧入口没有 `operationId`，见错误与事件参考）
2. 调用 `violet_get_events`：

```json
{"afterSeq": 0}
```

3. 从返回的 `events` 中读取 `method` 与 `args`；下一次把 `afterSeq` 设为返回的 `lastSeq`，只取新增事件
4. 当出现对应通道的完成事件（`edl.done`、`vf.done`、`ouga.done`、`basic.done`、`twrp.done`、`repair.done`、`payload.done`、`module.done`、`transfer.done`、`download.exited` 等）且 `args.operationId` 与本次任务一致时结束轮询；`args.ok` 为 `false` 时读取 `args.error` 并停止
5. 轮询间隔建议 1–3 秒，普通刷写不要高频空转；事件缓冲只保留最近 2000 条，`args.hasMore == true` 表示更早事件已被覆盖，此时应提示用户可能缺少日志并尽快完成当前任务
6. 收到 `repair.confirm` 事件时，把 `message` 完整告诉用户；只有用户明确同意继续时才调用 `repair_confirm` 传入 `{ "requestId": ..., "allow": true }`，否则传 `allow: false` 取消

关键事件字段：

- 日志：`method: "log"`，`args: { channel, level, message }`
- 进度：多数通道为 `method: "progress"`，`args` 含 `percent`，部分带 `operationId`；下载/降级/ROM 解压有各自 `.progress`
- 完成：`method: "<channel>.done"`，常见字段 `ok`、`error`、`operationId`、`subOperation`、`operation`、`epoch`；可视刷写完成事件还会带 `outputDir`、`files`、`xmlFiles`
- 确认请求：`method: "repair.confirm"`，`args: { requestId, message }`

取消长任务：

- 可视刷写：`vf_stop`；EDL：`edl_stop`；欧加：`ouga_cancel`；基础/TWRP/小米：`basic_stop`；Super 修复：`repair_stop`；Payload：`payload_cancel`；模块：`module_cancel`；下载：`download_pause`；系统降级：`downgrade_cancel`；文件传输：`transfer_cancel`；ROM 分区提取：`rom_extract_cancel`
- 取消后仍需继续轮询对应完成事件确认任务真正终止，不能只凭取消工具的返回值判断

## 5. 标准刷机流程

详细 JSON 参数示例见 [references/workflows.md](references/workflows.md)

### 5.1 高通 EDL 选定分区

1. `edl_detect` 获取 `port`；`edl_read_partition_table`（或 `edl_parse_xml` 解析 rawprogram XML）得到分区行
2. 选择待刷分区，保留原始 `name/lun/start/end/size`，给出 `imagesPath` 或镜像 `file`，按需填写 `expectedProduct`、`storage`（`ufs`/`emmc`）、`protectLun5`、`autoReboot`、`formatDataAfter`
3. 先调用 `edl_flash_preflight`（与其对应的分区、镜像、存储类型与后置选项相同）；`ready != true` 或 `errors` 非空时停止并逐条报告
4. 用户确认后调用 `edl_flash_partitions`，补齐 `expectedProduct` 与 `confirm`：普通为 `FLASH-BOOT`；`formatDataAfter == true` 时必须是 `FLASH-BOOT+ERASE`
5. 轮询 `violet_get_events` 直到匹配本次 `operationId` 的 `edl.done`；部分 EDL 行在 `edl.done` 的 `operation`/消息里给出具体操作名，按 `operationId` 与日志匹配

### 5.2 高通 EDL 整包

1. `edl_detect`；准备 `devprg` 编程器文件或包目录，以及 `digest`/`sig`（欧加 Firehose 必选）
2. 通过 `partitions`（`{name,lun,start,end,size,file}`）和/或 `xmls` 指定刷写内容；提供 `imagesPath`、`expectedProduct` 以启用镜像与机型绑定
3. 向用户说明整包会覆盖 GPT/引导等关键分区且不可恢复，确认后调用 `edl_flash_rom`，`confirm` 必须为 `FLASH-ROM`，轮询 `edl.done`
4. 需要只读检查时，`edl_flash_rom` 前可先用 `edl_parse_xml`/镜像存在性检查核对；不要把面向选定分区刷写的 `edl_flash_preflight` 用于包含关键分区的整包

### 5.3 欧加/OPPO 线刷

1. `ouga_detect` 确认只连接一台 ADB 设备；用 `ouga_load_image_folder`（`dir`）或 `ouga_load_aftersales_folder` 加载分区清单，必要时 `ouga_unpack_payload` 或 `ouga_extract_partition`
2. 设备进入 Fastboot 后，按需用 `ouga_arb_check`（`mode: "device"` 需 ADB root；或 `mode: "image"` 检查本地 `xbl_config`）评估 ARB 风险
3. 用 `ouga_flash_start` 传入 `dir`、`mode`（`Normal`/`Ab`/`Force`/`PureFastbootd`）、`partitions`（`[{name,file}]`，文件必须位于 `dir` 内）和 `expectedProduct`；含引导/系统分区的包必须填写真实机型代号；`Ab` 模式必须传 `abTargetSlot`（`a`/`b`）指定目标活动槽
4. 售后包优先用 `aftersalesMode`（`fb`/`fbd`/`brick`）表达三态，不要同时再传与之冲突的旧布尔开关 `fbdMode`/`autoBrickRecovery`；确认后 `confirm` 传 `OUGA-FLASH`，轮询 `ouga.done`

### 5.4 小米官方线刷

1. 确认设备处于已解锁 Fastboot；获取设备 `getvar product` 作为 `expectedProduct`
2. 调用 `basic_xiaomi_flash`：`dir` 指向含 `images/*.img` 的刷机包目录，`expectedProduct` 必填，`clearData`/`lockBl` 默认 `false`
3. `confirm` 组合：基础 `XIAOMI-FLASH`；`clearData: true` 追加 `+WIPE-DATA`；`lockBl: true` 追加 `+BL-LOCK`；`SKIP-ARB-CHECK` 只有用户明确接受防回滚风险并要求跳过时才可追加
4. 轮询 `violet_get_events`，匹配 `basic.done` 且 `args.subOperation == "xiaomi-flash"` 的结果；不要使用未解锁或机型不匹配的设备尝试

### 5.5 可视刷写（ADB / Fastboot 分区工作区）

1. `vf_detect` 获取 `mode`（`adb`/`fastboot`/`none`）、`serial`、`product`、槽位/解锁状态
2. `vf_read_table` 读取实时 GPT/Fastboot 分区表，选择 `writable`/`erasable` 为 `true` 的分区，保留完整几何字段
3. 回读/备份（只读）：`vf_read_partitions`（选定分区）、`vf_backup_gpt`（主备 GPT）、`vf_backup_batch`（不传 `partitions` 时备份全表并跳过 `userdata`，可带基带指纹）；都返回 `operationId`，结果在 `vf.done` 的 `files`/`xmlFiles`
4. 写入：`vf_write_selected` 需要显式 `mode`（`adb` 或 `fastboot`，不要传 `auto`）、`serial` 绑定、`partitions`（每项带 `name`、`file` 与完整几何字段）、`confirm: "FLASH-BOOT"`，可选 `reboot`
5. 擦除：`vf_erase_selected` 需要显式 `mode`、`serial`、`partitions`、`confirm: "ERASE"`
6. 小米脚本回放：先 `vf_parse_script`（只读）查看 `steps[].index`、阻塞项和镜像缺失；用户勾选步骤后调用 `vf_replay_script`，用 `selected` 传步骤 `index` 数组，并按所选步骤与后置选项拼接 `confirm` 令牌（见 [references/confirm-words.md](references/confirm-words.md)）
7. 轮询 `vf.done` 并按 `operationId` + `subOperation`（`read`/`backup-gpt`/`write`/`erase`/`script-replay`/`backup-batch`）匹配结果

### 5.6 TWRP 分区操作

1. 设备启动到 TWRP 并具备 root/su；先 `twrp_read_table`
2. 回读：`twrp_backup_partition`（`partition`、`destDir`）
3. 写入：`twrp_write_partition`（`partition`、`file`、`confirm: "FLASH-BOOT"`）；关键分区会被拒绝
4. 擦除：`twrp_erase_partition`（`partition`，`confirm` 必须是该分区名本身）；关键/引导分区一律拒绝
5. 轮询 `twrp.done`；取消用 `basic_stop`

### 5.7 固件下载、解包与只读分析

- ROM 查询链：`rom_list_series` → `rom_list_devices` → `rom_list_versions` → `rom_get_download_link`；下载用 `download_start`，`sha256` 必填，完成后轮询 `download.exited` 与 `download.verified`
- 本地包：`.ofp`/`.ops` 用 `vf_load_rom_file`（长任务，进度走日志/事件），解包目录用 `vf_load_rom_folder`，payload 用 `payload_parse` / `payload_extract`（或 `ouga_unpack_payload`、`ouga_extract_partition`）
- 只读分析：`edl_ocdt_analyze`、`avb_analyze`、`ouga_arb_check`、`patch_schemes`、`patch_plan_offline`、`patch_auto_root_probe`、`root_detect_manager` 不写设备

## 6. 错误处理要点

- `参数校验失败`：检查必填字段、枚举、类型以及是否传了未声明的参数；参考 [references/tools.md](references/tools.md)，不要靠反复试错
- `未通过破坏性操作确认`：确认词缺失、顺序/令牌不被接受或与选项不匹配；按确认词表重新计算后向用户确认，再进行一次合法调用
- `当前设备序列号...不一致`、`机型...不匹配`、`检测到多个...设备`：立即停止，让用户核对设备与固件包，不要继续
- `分区...不存在/与设备 GPT 不一致/容量不一致`：重新执行只读表读取；仍不一致时说明设备或固件不匹配
- `关键分区/受保护/拒绝`：安全守卫按安全策略拒绝，向用户解释原因，不要改用其它工具绕过
- `任务通道`/`已有任务`：先查询事件或取消旧任务；`cancelled == false` 不代表任务在运行，仍以完成事件为准
- 免责声明未同意：提示用户先在图形界面同意免责声明，再重试 MCP 调用

更多逐工具返回结构、错误文本和确认词见 [references/confirm-words.md](references/confirm-words.md)