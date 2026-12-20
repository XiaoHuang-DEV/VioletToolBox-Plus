# 确认词、事件契约与错误处理

## 1. 确认词总则

- 所有写设备、擦除、格式化、回锁、卸载、覆盖写文件的工具都要求 `confirm`；执行前会做二次校验，界面提示不是唯一防线
- MCP 的 Schema 会校验确认词的类型、枚举或固定值；不符合时调用在进入执行前就被拒绝，返回 `{ "ok": false, "error": "参数校验失败：..." }`
- 复合确认词用英文加号 `+` 连接，令牌区分大小写；不要添加空格或未知令牌；推荐按本文给出的规范顺序传入
- 用户确认后，Agent 只可补全与用户已同意选项一致的确认词；用户没有同意清数据、回锁或跳过防回滚检查时，不得自行追加 `WIPE-DATA`/`BL-LOCK`/`SKIP-ARB-CHECK`

## 2. 刷机与分区操作确认词

| 工具 | 参数/条件 | 必须传入的 `confirm` |
| --- | --- | --- |
| `edl_flash_partitions` | `formatDataAfter` 为 `false`/缺省 | `FLASH-BOOT` |
| `edl_flash_partitions` | `options.formatDataAfter: true` | `FLASH-BOOT+ERASE` |
| `edl_flash_preflight` | 仅校验语法，不要求确认词有效 | 按被检查的 `edl_flash_partitions` 调用填 `FLASH-BOOT` 或 `FLASH-BOOT+ERASE`；错误只写入 `errors` |
| `edl_flash_rom` | 整包刷写 | `FLASH-ROM` |
| `edl_erase_partitions` | 擦除选定分区 | `ERASE` |
| `edl_factory_reset` | EDL 恢复出厂设置 | `RESET` |
| `edl_force_oem` | 擦除 frp 强开 OEM | `CONFIRM-UNLOCK` |
| `edl_format_lun` | 指定 LUN | `FORMAT-LUN<lun>`（如 `FORMAT-LUN5`）；LUN0 等保留 LUN、含 GPT/关键分区的 LUN、无条目或非数据类 LUN 会被拒绝 |
| `vf_write_selected` | 可视刷写写入选定分区 | `FLASH-BOOT` |
| `vf_erase_selected` | 可视刷写擦除选定分区 | `ERASE` |
| `vf_replay_script` | 按勾选步骤与后置选项组合 | 见下方“可视刷写脚本回放确认词” |
| `twrp_write_partition` | TWRP 写分区 | `FLASH-BOOT` |
| `twrp_erase_partition` | TWRP 擦除指定分区 | 分区名本身（如 `userdata`），不是 `ERASE` |
| `ouga_flash_start` | 欧加/OPPO 整包线刷 | `OUGA-FLASH` |
| `basic_xiaomi_flash` | 小米官方线刷 | `XIAOMI-FLASH` 加选项令牌，见下方 |
| `basic_switch_mtp`、`basic_force_usb_settings`、`basic_enable_diag_port` | USB/调试配置修改 | `BASIC-USB-CONFIG` |
| `basic_adb_exec` | 仅 `pm uninstall` 写路径 | `ADB-UNINSTALL`；只读白名单命令可省略 |
| `exec_command` | `fastboot flash`/`flash:raw`、`erase`、解锁/回锁、`set_active`、`wipe`、`adb sideload`、`adb shell pm uninstall`、其它破坏性 adb shell/exec-out | 分别为 `FLASH-BOOT`、`ERASE`、`BL-UNLOCK`/`BL-LOCK`、`SWITCH-SLOT`、`WIPE-DATA`、`SIDELOAD`、`ADB-UNINSTALL`、`ADB-SHELL`；刷机任务不得用本工具绕过专用刷机入口 |
| `device_extra_reboot` | `mode` 为 `oem-edl` / `poweroff` | 分别为 `OEM-EDL` / `POWEROFF`；`sideload` 无需确认词 |
| `device_switch_slot` | Fastboot 切换活动槽位 | `SWITCH-SLOT` |
| `edl_write_gpt` | 写入 EDL 设备 GPT | `WRITE-GPT` |
| `edl_slot_switch` | 切换 EDL 设备活动槽位 | `SWITCH-SLOT` |
| `edl_reboot_to_recovery` | 写 misc 并重启到 Recovery | `MISC-REBOOT` |
| `edl_reboot_to_fastbootd` | 写 misc 并重启到 FastbootD | `MISC-REBOOT` |
| `ouga_fix_fastbootd` | 修复欧加 FastbootD 引导链 | `OUGA-FBD-FIX` |
| `ouga_auto_brick` | 欧加售后包自动恢复 | `OUGA-BRICK` |
| `patch_auto_root_run` | 自动 ROOT | `AUTOROOT` |
| `patch_flash_patched_image` | 刷入修补后的 boot / init_boot | `FLASH-BOOT` |
| `avb_sign` | 离线重签 AVB 镜像 | `AVB-SIGN` |

### 可视刷写脚本回放确认词（`vf_replay_script`）

允许的令牌集合固定为：`FLASH-BOOT`、`ERASE`、`SWITCH-SLOT`、`WIPE-DATA`、`BL-LOCK`；程序根据勾选的 `selected` 步骤与选项计算必需令牌，全部必须出现，出现集合外令牌即拒绝：

- 所选步骤含 `flash` → 需要 `FLASH-BOOT`
- 所选步骤含 `erase` → 需要 `ERASE`
- 所选步骤含 `set_active`，或 `switchSlotA: true` → 需要 `SWITCH-SLOT`
- `wipeData: true` → 需要 `WIPE-DATA`
- `lockBl: true` → 需要 `BL-LOCK`

推荐按下列顺序拼接（仅包含实际需要的令牌）：

```text
FLASH-BOOT+ERASE+SWITCH-SLOT+WIPE-DATA+BL-LOCK
```

示例：仅刷写步骤 → `FLASH-BOOT`；刷写 + 擦除步骤 + 清数据 → `FLASH-BOOT+ERASE+WIPE-DATA`；擦除 + 切 A 槽 → `ERASE+SWITCH-SLOT`

### 小米线刷确认词（`basic_xiaomi_flash`）

允许令牌：`XIAOMI-FLASH`、`WIPE-DATA`、`BL-LOCK`、`SKIP-ARB-CHECK`，按 `+` 连接，顺序不限，推荐 `XIAOMI-FLASH+WIPE-DATA+BL-LOCK` 形式：

- 基础：`XIAOMI-FLASH`
- `clearData: true` ⇔ 必须包含 `WIPE-DATA`（传了 `clearData=true` 但没令牌，或没清数据却包含令牌，都会被拒绝）
- `lockBl: true` ⇔ 必须包含 `BL-LOCK`
- `SKIP-ARB-CHECK` 为高风险强确认：仅在用户明确接受防回滚风险并坚持跳过 anti 核对时追加；不要默认添加

## 3. 其它破坏性工具确认词

| 工具 | `confirm` |
| --- | --- |
| `repair_run` | 普通流程留空；仅当 Super 容量不一致且用户明确接受豁免时填 `SUPER-MISMATCH` |
| `repair_confirm` | 无确认词，参数为 `requestId` 与 `allow` |
| `downgrade_run` | 实际执行降级时 `DOWNGRADE`（`queryOnly` 查询场景见工具 Schema） |
| `module_hidden_root` | `HIDDEN-ROOT` |
| `module_install` | `MODULE-INSTALL` |
| `module_install_detect_apps` | `INSTALL-DETECT` |
| `contacts_export_vcf` | `CONTACTS-EXPORT` |
| `transfer_push` | `ADB-TRANSFER` |
| `fs_create` | `ADB-TRANSFER` |
| `fs_delete` | `FS-DELETE` |
| `app_root_install` | `INSTALL-ROOT` |
| `rom_repair_network` | `NETWORK-REPAIR` |
| `transfer_push_many` | `ADB-TRANSFER` |
| `app_install_apks` | `INSTALL-ROOT` |
| `app_freeze` | `APP-FREEZE` |
| `app_unfreeze` | `APP-UNFREEZE` |
| `app_clear_data` | `APP-CLEAR-DATA` |
| `app_freeze_miui_updater` | `MIUI-UPDATER-FREEZE` |
| `app_restore_miui_updater` | `MIUI-UPDATER-RESTORE` |

## 4. 长任务事件契约

`violet_get_events` 参数：`{ "afterSeq": <数字> }`，返回：

```json
{
  "events": [
    { "seq": 12, "method": "edl.done", "args": { "ok": true, "operationId": 3, "error": null } }
  ],
  "lastSeq": 12,
  "hasMore": false
}
```

- 事件缓冲容量 2000 条；`hasMore: true` 表示 `afterSeq` 之前的部分事件已被覆盖
- 常见 `method`：`log`、`progress`、`download.progress`、`download.log`、`download.verified`、`download.exited`、`downgrade.progress`、`romExtract.progress`、`file.progress`，以及各通道 `*.done`/`*.confirm`
- `log` 的 `args`：`{ channel, level, message }`（`level` 常见 `info`/`warn`/`error`/`success`）
- `progress` 的 `args`：`{ percent }`，部分带 `operationId`
- `*.done` 通用尾字段：`ok`、`error?`、`operationId?`、`operation`、`epoch`；`epoch` 可用于区分旧任务的迟到事件

各通道完成事件与匹配要点：

| 通道事件 | 触发工具 | 匹配字段与额外信息 |
| --- | --- | --- |
| `edl.done` | `edl_flash_partitions`、`edl_erase_partitions`、`edl_flash_rom`、`edl_backup_partitions`、`edl_factory_reset`、`edl_backup_gpt`、`edl_backup_modem_fingerprint`、`edl_force_oem`、`edl_format_lun`、`edl_write_gpt`、`edl_slot_read`、`edl_slot_switch`、`edl_read_version_info`、`edl_reboot_to_edl` 等 | 匹配 `operationId`；`operation` 为 `edl`；`ok` / `error` |
| `vf.done` | `vf_read_partitions`、`vf_backup_gpt`、`vf_write_selected`、`vf_erase_selected`、`vf_replay_script`、`vf_backup_batch` | 匹配 `operationId` 与 `subOperation`：`read`/`backup-gpt`/`write`/`erase`/`script-replay`/`backup-batch`；成功带 `outputDir`、`files`、`xmlFiles` |
| `ouga.done` | `ouga_unpack_payload`、`ouga_flash_start`、`ouga_extract_partition`、`ouga_fix_fastbootd`、`ouga_auto_brick` | 匹配 `operationId`；部分带 `imagesDir`、`skipped`；`ok` / `error` |
| `basic.done` | `basic_xiaomi_flash`、`basic_read_partition`、`basic_backup_gpt` | 匹配 `subOperation`（`xiaomi-flash`/`read-partition`/`backup-gpt`）与 `operation`=`basic`；成功可能带 `path`/`backupPath`/`skipped` |
| `twrp.done` | `twrp_read_table` 之外的 `twrp_backup_partition`、`twrp_write_partition`、`twrp_erase_partition` | 匹配 `operationId`；`ok` / `error` |
| `repair.done`、`repair.confirm` | `repair_run` | `repair.confirm` 携带 `requestId`、`message`；需调用 `repair_confirm` 应答 |
| `payload.done` | `payload_extract` | 匹配 `operationId` |
| `module.done` | `module_hidden_root`、`module_install`、`module_install_detect_apps` | 匹配 `operationId` 或 `subOperation` |
| `transfer.done` | `transfer_push`、`transfer_pull`、`transfer_push_many`、`transfer_pull_many` | 匹配 `operationId` |
| `download.exited`、`download.verified` | `download_start` | `download.exited` 带 `exitCode`、`ok`、`verified`；`download.verified` 带校验结果与路径 |
| `downgrade.done` | `downgrade_run` | 带 `ok` / `error` |
| `patch.done` | `patch_offline_run`、`patch_auto_root_run`、`patch_flash_patched_image` | 匹配 `operationId` 与 `subOperation`：`offline-patch` / `auto-root` / `flash-patched` |
| `avb.done` | `avb_sign` | 匹配 `operationId` |
| `romExtract.done`、`romExtract.progress` | `rom_extract_partition` | 匹配 `operationId`，可用 `rom_extract_cancel` 取消；`romExtract.done` 带 `outputPath` |

补充说明：

- EDL 长任务（刷写、擦除、格式化、工厂复位、GPT/基带备份等）都会返回 `operationId`，`edl.done` 也携带同一 `operationId`；`edl_read_partition_table`、`edl_parse_xml`、`edl_detect` 为同步返回，不产生 `edl.done`
- `twrp_read_table` 与 `ouga_detect` 等是同步只读工具，直接返回结果，不产生 `*.done`
- `basic_read_partition`、`basic_backup_gpt` 目前会发送带 `subOperation` 的 `basic.done`，不再按“无完成事件”处理

## 5. 常见错误与处理

| 现象/错误关键字 | 原因 | 处理 |
| --- | --- | --- |
| `免责声明尚未同意` | 未在 GUI 同意免责声明或版本变化 | 让用户打开 GUI 同意后重试 |
| `参数校验失败` | Schema 类型/枚举/const/pattern/required 不匹配，或确认词不在允许集合 | 对照 [tools.md](tools.md) 修正；不要循环试错 |
| `参数校验失败：...未声明` / 日志里 `dropped undeclared argument key(s)` | 传了 Schema 未声明的额外参数，已被丢弃或拒绝 | 只使用文档列出的参数 |
| `未通过破坏性操作确认` | 确认词缺失、令牌错误，或与选项不匹配（如清数据未加 `WIPE-DATA`） | 按本文件第 2 节重新计算并再次向用户确认 |
| `需要输入确认词` | 没有传 `confirm` 或为空 | 同上 |
| `当前设备序列号...不一致` | 期望 `serial` 与实际连接设备不符 | 停止操作，让用户核对设备 |
| `机型校验失败` / `期望机型代号` / `机型绑定` | `expectedProduct` 与设备 `getvar product` 不符或缺失 | 核对固件包与设备，不要绕过 |
| `检测到多个...设备` | 同时连接多台 ADB/Fastboot 设备 | 请用户只保留目标设备后重试 |
| `分区...不存在于设备 GPT` / `LUN/LBA/容量与设备 GPT 不一致` | 使用了过期或其它设备的分区表，或镜像与分区不匹配 | 重新读取实时分区表；不要手动改几何字段 |
| `关键分区` / `受保护` / `已拒绝` | 安全守卫拒绝写入/擦除/格式化关键或非白名单分区 | 停止并解释限制，禁止换工具绕过 |
| `分区表校验失败` / `镜像不存在` / `镜像为空文件` / `超过...容量` | 刷机包不完整、镜像为空或过大、名称非法、路径越界 | 修复刷机包或重新选择镜像 |
| `任务通道已关闭` / `已有任务` / `请等待` | 同通道或全局有长任务占用 | 轮询事件等待结束，或先调用对应取消工具并确认完成事件 |
| `Bootloader 未解锁` / `getvar unlocked` 失败 | 设备未解锁或响应异常（fail-closed） | 停止，由用户确认设备解锁状态与连接 |
| `ARB` / `anti` 校验失败 | 防回滚版本不匹配或缺失包元数据 | 默认停止；只有用户明确担责要求跳过时，才能考虑小米的 `SKIP-ARB-CHECK` 强确认 |
| `Super 容量不一致` | 脱机修补后的 Super 与设备预期容量不一致，抛出 `repair.confirm` | 向用户解释风险；仅用户明确同意时调用 `repair_confirm {allow:true}`，否则 `{allow:false}` |
| `已取消`（`*.done` 中 `ok:false`） | 用户或工具取消，或任务被中止 | 报告已完成/未完成步骤，不自动重试 |
| `cancelled:false` | 取消工具未找到活动任务（任务已结束或未开始） | 继续用 `violet_get_events` 核对最终 `*.done` 状态 |
| `未检测到 9008`/`未检测到 ADB 或 Fastboot 设备` | 设备模式或驱动/数据线问题 | 引导用户检查连接与模式，用只读工具重新探测 |

## 6. 取消工具对照

| 通道 | 取消工具 | 终止判据 |
| --- | --- | --- |
| 可视刷写 | `vf_stop` | 对应 `vf.done`（`ok:false`，`error:"已取消"`） |
| EDL | `edl_stop` | `edl.done`（`ok:false`，`error:"操作已取消"`） |
| 欧加 | `ouga_cancel` | `ouga.done` |
| 基础/TWRP/小米 | `basic_stop` | `basic.done` 或 `twrp.done` |
| Super 修复 | `repair_stop` | `repair.done` |
| Payload | `payload_cancel` | `payload.done` |
| 模块 | `module_cancel` | `module.done` |
| 系统降级 | `downgrade_cancel` | `downgrade.done` |
| 下载 | `download_pause` | `download.exited`（暂停不是删除，可续传） |
| 文件传输 | `transfer_cancel` | `transfer.done` |
| ROM 分区提取 | `rom_extract_cancel` | `romExtract.done`（`ok:false`，`error:"已取消"`） |

取消是协作式的：已经进入底层写入/擦除的命令可能先完整落盘再停止，之后在对话中如实告知用户