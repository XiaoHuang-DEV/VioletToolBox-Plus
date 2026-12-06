# 可视刷写（ADB / Fastboot）

`frontend/src/pages/VisualFlash.tsx` 的定位是分区工作区，不是 EDL 整包流程。页面通过 ADB 或 Fastboot 读取设备当前分区表，支持回读、写入、擦除，以及 GPT / rawprogram XML 备份。原 EDL 整包可视刷写入口已从该页面移除，EDL 整包仍由「通用 EDL」「欧加 EDL」页面承担。

## 连接模式

| 模式 | 分区表来源 | 可执行操作 |
| --- | --- | --- |
| ADB（需 root） | 物理磁盘 GPT，主备 header 与条目 CRC 校验 | 读表、回读、写入选定、擦除选定、GPT/XML 备份 |
| Fastboot | `getvar all` 中的 `partition-size:*` | 读表、写入选定、擦除选定 |

ADB 模式适合回读和 GPT 备份；Fastboot 模式不提供回读，也不生成 GPT bin。页面在设备模式或序列号变化时会清空旧分区表；回读、备份、写入和擦除还会携带当前序列号，后台再次枚举设备后若序列号不一致直接拒绝，避免把一台机器的行数据带到另一台机器。

## 后端入口

`src/Bridge/WebUIBridge.VisualFlash.cs` 提供以下桥接方法：

- `vf.detect`
- `vf.readTable`
- `vf.readPartitions`
- `vf.backupGpt`
- `vf.writeSelected`
- `vf.eraseSelected`
- `vf.stop`

读表、回读、GPT 备份、写入和擦除都会在后台任务中执行，通过 `vf.done` 回传 `operationId`、`subOperation`、`epoch`、`outputDir`、`files`、`xmlFiles`。前端按 `operationId` 匹配完成事件，事件早于 ack 到达时进入 `DoneBuffer`，不会被丢弃。

## GPT 读取与 XML

- 只枚举 `/sys/class/block` 下的 `sd[a-z]` 与 `mmcblk0`。
- 读取主 GPT header，校验 `EFI PART` 签名、header CRC32、entry table CRC32、entry LBA / 数量 / 大小和备份 header 位置。
- 主、备分区条目必须逐字节一致。
- 分区条目按 LBA 解析名称、起始 / 结束 LBA、容量；分区名只保留 `[A-Za-z0-9._-]` 的受控名称。
- 回读文件名使用 `LUN{lun}_{partition}.{img|bin}`，避免多 LUN 同名覆盖。
- rawprogram XML 由 `src/Core/VisualFlashXml.cs` 生成；每个镜像必须与 GPT 分区容量精确相等才会写入 XML。
- GPT bin 使用 `gpt_main{lun}.bin`、`gpt_backup{lun}.bin`，可直接用于编程器或救砖。

## 安全门禁

写入和擦除在提交时先经过 `GuardPartitionWrite` / `GuardPartitionErase`，后台任务开始后再次读取设备 GPT 核对 LUN、起始 LBA、结束 LBA、容量与扇区大小。ADB 回读还会核对块设备容量、设备临时文件大小和本地文件大小。

- `super`、`system`、`vendor`、GPT、引导链、基带、安全分区等关键分区禁止写擦。
- `boot`、`init_boot`、`vendor_boot`、`recovery`、`persist`、`sns`、`secdata` 等只允许写入，不允许擦除。
- `userdata`、`metadata`、`frp`、`cache`、`misc` 等数据 / 状态分区允许写擦，但必须通过 `FLASH-BOOT` 或 `ERASE` 确认词。
- 未在受控清单中的分区默认拒绝。
- Fastboot 写入前读取 `partition-size:{name}`，如果无法读取容量或容量与当前分区表不一致，直接拒绝写入。
- 写入 / 擦除的取消信号只阻止后续分区；已经开始的 `dd` / `fastboot flash` 会完整落盘后再响应取消，避免半写状态。回读任务在 `dd` 阶段可以响应取消并清理未完成的本地文件。

## 测试

`tests/VioletToolBox.Tests/VisualFlashXmlTests.cs` 和 `VisualFlashCompletionTests.cs` 覆盖 XML 属性、条目排序、非法条目拒绝，以及完成事件的 `operationId` / `operation` / `epoch` 契约。设备侧行为（`dd`、`fastboot flash`、不同厂商 GPT 布局）未在真机上验证，交付前仍需在目标机型上做只读探测和单分区写入验收。

## 边界

本页不执行任意 `flash_all*.bat`，也不把原版 WPF 的单体脚本执行链照搬进来。脚本整包执行面仍由现有整包刷写入口承担；这里只做受控分区工作区，避免绕过 `GuardPartitionWrite` / `GuardPartitionErase` 与确认词校验。Fastboot 模式不提供回读和 GPT bin 导出。
