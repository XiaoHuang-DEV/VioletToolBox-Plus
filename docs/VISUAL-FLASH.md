# 可视刷写（ADB / Fastboot）

`frontend/src/pages/VisualFlash.tsx` 是 ADB / Fastboot 分区工作区，不承担 EDL 整包流程；EDL 整包由「通用 EDL」「欧加 EDL」页面承担。页面通过 ADB 或 Fastboot 读取设备当前分区表，支持回读、写入、擦除，以及 GPT / rawprogram XML 备份。

## 连接模式

| 模式 | 分区表来源 | 可执行操作 |
| --- | --- | --- |
| ADB（需 root） | 物理磁盘 GPT，主备 header 与条目 CRC 校验 | 读表、回读、写入选定、擦除选定、GPT/XML 备份 |
| Fastboot | `getvar all` 中的 `partition-size:*` | 读表、写入选定、擦除选定 |

ADB 模式适合回读和 GPT 备份；Fastboot 模式不提供回读，也不生成 GPT bin。页面在设备模式或序列号变化时会清空旧分区表；回读、备份、写入和擦除还会携带当前序列号，程序再次枚举设备后若序列号不一致直接拒绝，避免把一台机器的行数据带到另一台机器。

## 调用入口

`src/Bridge/WebUIBridge.VisualFlash.cs` 提供以下调用入口，均已注册为 MCP 工具（加载 ROM 目录/文件对应 `vf_load_rom_folder` / `vf_load_rom_file`）：

- `vf.detect` → `vf_detect`（只读）
- `vf.readTable` → `vf_read_table`（只读）
- `vf.readPartitions` → `vf_read_partitions`（只读设备，落盘备份）
- `vf.backupGpt` → `vf_backup_gpt`（只读设备，落盘备份）
- `vf.writeSelected` → `vf_write_selected`（破坏性，`FLASH-BOOT`）
- `vf.eraseSelected` → `vf_erase_selected`（破坏性，`ERASE`）
- `vf.parseScript` → `vf_parse_script`（只读）
- `vf.replayScript` → `vf_replay_script`（破坏性，动态组合确认词）
- `vf.backupBatch` → `vf_backup_batch`（只读设备，落盘备份）
- `vf.stop` → `vf_stop`
- `vf.loadRomFolder` → `vf_load_rom_folder`
- `vf.loadRomFile` → `vf_load_rom_file`

`vf_write_selected` 要求 `mode` 为 `adb` 或 `fastboot`，`partitions` 每项需带完整几何字段与 `file`；`vf_replay_script` 的 `selected`、`slotA` 与 `skipCrc`/`wipeData`/`lockBl`/`switchSlotA`/`autoReboot` 为顶层参数，确认词按勾选步骤与后置选项动态组合。

## 小米线刷脚本回放（EDL-52/53/55）

`vf.parseScript` 只读解析 `flash_all*.bat`：抽取 `fastboot flash <part> <img>`、`fastboot erase <part>`、`fastboot set_active a|b`，忽略 `::` / `rem` / `@echo` / `echo` 与空行；纯解析器在 `src/EdlCore/XiaomiFlashScriptParser.cs`，镜像存在性由调用方谓词判断。`slotA` 开启时把 `_ab` 分区名映射为 `_a`，只作用于解析结果，不改用户脚本。

`vf.replayScript` 在 Fastboot 模式按脚本顺序回放勾选步骤：提交前与执行中两次逐条过 `GuardFastbootArguments` 与 `ValidateVisualPartitionName`，镜像缺失、分区名非法、路径越界按步骤号拒绝；确认词按步骤与选项组合为 `FLASH-BOOT` / `ERASE` / `SWITCH-SLOT` / `WIPE-DATA` / `BL-LOCK`，以 `+` 连接，未知令牌拒绝。后置选项按上游优先级执行：清除数据（`fastboot -w`，WIPE-DATA）→ 切 A 槽（`set_active a`，SWITCH-SLOT）→ 锁 BL（`oem lock`，BL-LOCK）→ 自动重启；跳过 CRC 只过滤 crclist/sparsecrclist 勾选；禁 DM 校验仅作用于 vbmeta，而 vbmeta 被写入门禁拒绝，故本页不提供该选项。任一步失败即停，后置失败计入汇总不静默。

## ADB 批量备份（EDL-54）

`vf.backupBatch` 复用 `vf.readPartitions` 的 dd + pull 回读通道与输出路径校验：未传分区清单时备份 GPT 全表（跳过 userdata），可勾选是否包含基带指纹 modemst1/modemst2；传清单时按显式选择回读。只读，不写设备。

读表、回读、GPT 备份、写入和擦除都会在异步任务中执行，通过 `vf.done` 回传 `operationId`、`subOperation`、`epoch`、`outputDir`、`files`、`xmlFiles`。界面按 `operationId` 匹配完成事件，事件早于 ack 到达时进入 `DoneBuffer`，不会被丢弃。

## GPT 读取与 XML

- 只枚举 `/sys/class/block` 下的 `sd[a-z]` 与 `mmcblk0`。
- 读取主 GPT header，校验 `EFI PART` 签名、header CRC32、entry table CRC32、entry LBA / 数量 / 大小和备份 header 位置。
- 主、备分区条目必须逐字节一致。
- 分区条目按 LBA 解析名称、起始 / 结束 LBA、容量；分区名只保留 `[A-Za-z0-9._-]` 的受控名称。
- 回读文件名使用 `LUN{lun}_{partition}.{img|bin}`，避免多 LUN 同名覆盖。
- rawprogram XML 由 `src/Core/VisualFlashXml.cs` 生成；每个镜像必须与 GPT 分区容量精确相等才会写入 XML。
- GPT bin 使用 `gpt_main{lun}.bin`、`gpt_backup{lun}.bin`，可直接用于编程器或设备恢复。

## 安全门禁

写入和擦除在提交时先经过 `GuardPartitionWrite` / `GuardPartitionErase`，后台任务开始后再次读取设备 GPT 核对 LUN、起始 LBA、结束 LBA、容量与扇区大小。ADB 回读还会核对块设备容量、设备临时文件大小和本地文件大小。

- `super`、`system`、`vendor`、GPT、引导链、基带、安全分区等关键分区禁止写擦
- `boot`、`init_boot`、`vendor_boot`、`recovery`、`persist`、`sns`、`secdata` 等只允许写入，不允许擦除
- `userdata`、`metadata`、`frp`、`cache`、`misc` 等数据 / 状态分区禁止写入，仅允许在 `ERASE` 确认后擦除
- `misc` 写入仅限 `edl.rebootToRecovery` / `edl.rebootToFastbootd` 的预置镜像受控入口，不由可视刷写提供
- 未在受控清单中的分区默认拒绝
- Fastboot 写入前读取 `partition-size:{name}`，如果无法读取容量或容量与当前分区表不一致，直接拒绝写入。
- 写入 / 擦除的取消信号只阻止后续分区；已经开始的 `dd` / `fastboot flash` 会完整落盘后再响应取消，避免半写状态。回读任务在 `dd` 阶段可以响应取消并清理未完成的本地文件。

## 测试

`tests/VioletToolBox.Tests/VisualFlashXmlTests.cs` 和 `VisualFlashCompletionTests.cs` 覆盖 XML 属性、条目排序、非法条目拒绝，以及完成事件的 `operationId` / `operation` / `epoch` 契约；设备侧行为以目标机型实际执行为准

## 边界

`flash_all*.bat` 只做逐条解析与受控勾选回放，未登记命令（`reboot`、`devices`、非登记 `oem`）一律拒绝，被门禁拒绝的步骤不可勾选。整包线刷仍由现有整包刷写入口承担。Fastboot 模式不提供回读和 GPT bin 导出。
