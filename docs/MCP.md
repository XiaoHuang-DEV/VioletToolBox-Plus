# MCP

## 启动

```powershell
VioletToolBox.exe --mcp-stdio
```

stdio 传输，无窗口
首次使用先正常启动 GUI 并同意免责声明；MCP 读取 `%LocalAppData%\VioletToolBox\consent.json`，未同意或版本不符直接退出，工具调用前还会复查

## 工具

148 个设备与固件工具，加 `violet_get_events` 元工具，共 149 个
清单与 JSON Schema 以 `src/MCP/ToolRegistry.cs` 为准
工具调用复用 `WebUIBridge.InvokeBridgeAsync`，与界面同一套执行路径

界面路由与工具注册一一对应：`WebUIBridge.InvokeBridgeAsync` 的 159 条界面路由中，148 条注册为 MCP 工具，其余 11 条为桌面专属入口（`shell.minimize`、`shell.maximize`、`shell.close`、`shell.openCmd`、`shell.openDeviceManager`、`file.pick`、`file.pickMany`、`folder.pick`、`device.saveInfo`、`mcp.listTools`、`skill.export`），涉及窗口控制、原生文件对话框、界面状态与目录展示，MCP 中由路径参数、专用工具或 `tools/list` 直接替代。该对应关系由 `ToolRegistryContractTests.EveryBridgeRouteIsExposedOrDeclaredUiOnly` 校验。

可视刷写工具共 12 个：`vf_load_rom_folder`、`vf_load_rom_file`、`vf_parse_script`、`vf_detect`、`vf_read_table`、`vf_read_partitions`、`vf_backup_gpt`、`vf_write_selected`、`vf_erase_selected`、`vf_replay_script`、`vf_backup_batch`、`vf_stop`。其中 `vf_detect` / `vf_read_table` / `vf_read_partitions` / `vf_backup_gpt` / `vf_backup_batch` 只读或仅落盘备份；`vf_write_selected`、`vf_erase_selected`、`vf_replay_script` 为破坏性工具，必须携带对应确认词。

## 长任务

`tools/call` 立即返回受理结果
进度、日志、完成事件进入 2000 条环形缓冲
客户端用 `violet_get_events` 轮询

```json
{"afterSeq": 0}
```

后续传上一次返回的 `lastSeq`
按代码实际事件名消费，不要假设每个通道都有 `<通道>.progress` 或 `<通道>.confirm`：

- `log`：`{ channel, level, message }`
- `progress`：多数长任务的通用进度（`{ percent }` 或 `{ percent, operationId }`）；`download.progress`、`downgrade.progress`、`romExtract.progress`、`file.progress` 使用独立前缀
- 完成事件按通道命名：`basic.done`、`edl.done`、`ouga.done`、`vf.done`、`twrp.done`、`payload.done`、`patch.done`、`repair.done`、`module.done`、`transfer.done`、`avb.done`、`downgrade.done`、`romExtract.done`；常用字段为 `ok`、`operationId`、`operation`、`subOperation`、`epoch`、`error`
- `repair.confirm`：需要调 `repair_confirm` 应答；其余通道没有通用 `*.confirm`
- 其他专用事件：`download.log`、`download.verified`、`download.exited`、`downgrade.packages`、`cast.stopped`、`toolInstall.progress`（`{ operationId, name, stage, downloadedBytes, totalBytes, percent }`，`percent` 在总大小未知时为 null，由 `tool_install` 触发、`tool_install_cancel` 中断）

`basic.readPartition` 与 `basic.backupGpt` 会立即返回 `{ ok: true }`（不带 `operationId`），后台完成后分别发 `basic.done`（`subOperation` 为 `read-partition` 或 `backup-gpt`，成功带 `partition`/`path` 或 `path`/`backupPath`）；进度与日志以 `log`（及 `basic.done`）为准。`vf_*` 长任务的 `progress` 与 `vf.done` 携带 `operationId` 与 `subOperation`（`read` / `backup-gpt` / `write` / `erase` / `script-replay` / `backup-batch`）

## 破坏性确认

所有写入、擦除、格式化、GPT、回锁类操作必须传 `confirm`
程序入口 `RequireConfirm` 二次校验，界面确认不是唯一防线

关键确认词

- `edl.flashRom`：`FLASH-ROM`；`xmls` 支持 XML 路径字符串或 `{path}` 对象
- `edl.flashSelected` / `fastboot flash`：普通为 `FLASH-BOOT`；开启 `options.formatDataAfter` 时必须是 `FLASH-BOOT+ERASE`（程序 `BoolArgOrOptions` 仍兼容顶层 `formatDataAfter`，但 MCP Schema 只声明 `options`，MCP 调用须放在 `options` 内）。含引导/系统分区且设备项目号不可读时需传 `expectedProduct`
- `edl.flashPreflight`（`edl_flash_preflight`）：刷机前只读静态检查，不访问设备、不写文件、无副作用，`confirm` 只校验语法不要求有效；按 `edl.flashSelected` 相同参数校验分区守卫、确认词（`formatDataAfter` 时需追加 `ERASE`）、镜像是否存在/为空/超容量/扇区对齐、固件清单完整性及 `protectLun5` 跳过 `userdata` 的提示，返回 `{ ok, ready, errors, warnings, partitions }`
- `edl.erasePartitions` / `fastboot erase` / `vf_erase_selected`：`ERASE`
- `vf_write_selected`：`FLASH-BOOT`；`mode` 只能是 `adb` 或 `fastboot`
- `vf_replay_script`：按勾选步骤与后置选项动态组合确认词，`flash` 需 `FLASH-BOOT`、`erase` 需 `ERASE`、`set_active` 或 `switchSlotA` 需 `SWITCH-SLOT`、`wipeData` 需 `WIPE-DATA`、`lockBl` 需 `BL-LOCK`，多个令牌用 `+` 连接，未知令牌拒绝；`selected`、`slotA` 与 `skipCrc`/`wipeData`/`lockBl`/`switchSlotA`/`autoReboot` 为顶层参数
- `edl.factoryReset`：`RESET`，擦除 `userdata`、`metadata`、`frp` 后复位设备
- `edl.forceOem`：`CONFIRM-UNLOCK`，专用强开 OEM 入口，擦除 `frp`
- `edl.formatLun`：`FORMAT-LUN<n>`，LUN0 直接拒绝
- `ouga.flashStart`：`OUGA-FLASH`，含引导分区时必须传 `expectedProduct`；`mode=Ab` 时必须传 `abTargetSlot`（`a`/`b`）；`aftersalesMode` 显式三态 `fb`/`fbd`/`brick`，与 `fbdMode`/`autoBrickRecovery` 同时传入时必须一致，冲突会被程序拒绝；未传 `aftersalesMode` 时旧布尔开关按原逻辑生效
- `basic.xiaomiFlash`：`XIAOMI-FLASH`，清除数据追加 `WIPE-DATA`，回锁加 `BL-LOCK`，跳过 anti 核对加 `SKIP-ARB-CHECK`
- `ouga.arb_check`：只读，无确认词；设备回读需 root，不写入任何 ARB 分区
- `edl_write_gpt`（`edl.writeGpt`）：`WRITE-GPT`，写入前将候选 GPT 与设备实时分区表逐项比对
- `edl_slot_switch` / `device_switch_slot`：`SWITCH-SLOT`
- `ouga_fix_fastbootd`：`OUGA-FBD-FIX`，`expectedProduct` 必填并校验解锁状态
- `ouga_auto_brick`：`OUGA-BRICK`
- `edl_reboot_to_recovery` / `edl_reboot_to_fastbootd`：`MISC-REBOOT`
- `device_extra_reboot`：`oem-edl` 为 `OEM-EDL`，`poweroff` 为 `POWEROFF`，`sideload` 无需确认词
- `app_freeze` / `app_unfreeze` / `app_clear_data`：`APP-FREEZE` / `APP-UNFREEZE` / `APP-CLEAR-DATA`
- `app_install_apks`：`INSTALL-ROOT`；`app_freeze_miui_updater` / `app_restore_miui_updater`：`MIUI-UPDATER-FREEZE` / `MIUI-UPDATER-RESTORE`
- `transfer_push_many`：`ADB-TRANSFER`
- 脱机修补与 ROOT：只读规划用 `patch_schemes`、`patch_plan_offline`、`patch_auto_root_probe`、`root_detect_manager`；执行入口 `patch_offline_run`（本地生成修补镜像，不写设备）、`patch_auto_root_run`（`AUTOROOT`）、`patch_gki_build`（本地制作 GKI 镜像）、`patch_flash_patched_image`（`FLASH-BOOT`，经 `GuardPartitionWrite` 仅放行 boot / init_boot）
- `avb_analyze`（`avb.analyze`）：只读解析 vbmeta 头部与描述符，返回主公钥/链式公钥位数与 SHA-256、方案判定；不修改文件、不访问设备
- `avb_sign`（`avb.sign`）：离线重签 vbmeta / vbmeta_system / boot / init_boot，`confirm` 为 `AVB-SIGN`，经 `GuardAvbLocalRewrite` 放行清单校验，写前备份原镜像、写后回读校验
- `repair.run`：通过 `repair.confirm` 事件请求确认并调用 `repair_confirm` 应答；`SUPER-MISMATCH` 仅用于 Super 尺寸不符的人工豁免

详细分区守卫与残余风险见 `docs/DEVICE-SAFETY.md`

## Agent Skill

仓库提供刷机专用 Agent Skill：`skills/violet-toolbox-flash/SKILL.md`，按步骤说明只读预检、设备识别、EDL/欧加/小米/可视刷写与安全确认流程；配套参考文档位于 `skills/violet-toolbox-flash/references/`（工具清单、工作流与确认词表，入口为 `tools.md`、`workflows.md`、`confirm-words.md`）。

- [violet-toolbox-flash Skill](../skills/violet-toolbox-flash/SKILL.md)
- [工具清单](../skills/violet-toolbox-flash/references/tools.md)
- [工作流](../skills/violet-toolbox-flash/references/workflows.md)
- [确认词表](../skills/violet-toolbox-flash/references/confirm-words.md)

桌面端「Agent 接入」页已集成同一份 Skill：可在页内预览各文件、复制单个文件或完整文本，并通过「导出 Skill 包」保存为 ZIP。Markdown 源文件同时嵌入程序集，安装包按发布规则裁剪独立 `.md` 文档后仍可正常导出；打包后的 Skill 内容与仓库文件保持一致。
