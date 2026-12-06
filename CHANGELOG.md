# 变更日志

## 3.2.321（2026-12-06）

本次发布按功能域整理。

### 可视刷写

- 将原「可视刷写」EDL 整包入口替换为原版 ADB / Fastboot 分区工作区；EDL 整包仍由「通用 EDL」「欧加 EDL」页面承担
- 新增 `vf.detect`、`vf.readTable`、`vf.readPartitions`、`vf.backupGpt`、`vf.writeSelected`、`vf.eraseSelected`、`vf.stop` 桥接方法，以及 `vf.done` 完成事件契约（`operationId`、`subOperation`、`epoch`、`outputDir`、`files`、`xmlFiles`）
- ADB 模式读取物理 GPT，校验 `EFI PART`、header CRC32、entry table CRC32、主备 header / 条目一致性；Fastboot 模式从 `getvar all` 读取分区容量
- 支持分区回读、选定分区写入 / 擦除、GPT bin 与 rawprogram XML 备份；回读文件名按 `LUN{lun}_{partition}.{img|bin}` 生成，避免多 LUN 同名覆盖
- 回读生成的 rawprogram XML 只有镜像大小与 GPT 分区容量精确相等时才写入；GPT bin 输出 `gpt_backup{lun}.bin` / `gpt_main{lun}.bin`
- 写擦门禁：关键 / 未知分区拒绝；只允许写的分区禁止擦除；写入前重新读取设备 GPT，核对 LUN、起止 LBA、容量与扇区大小；设备序列号变化时拒绝继续，避免把 A 机行数据写到 B 机
- 取消策略：回读在 `dd` 阶段可取消并清理未完成文件；写入 / 擦除已开始的 `dd` / `fastboot flash` 完整落盘后再响应取消，避免半写
- 前端重做设备连接、模式与序列号展示、分区搜索 / 多选、镜像绑定、回读目录、GPT 备份、写擦确认、进度与停止；补 `vf` 长任务白名单和完成看门狗
- 新增 `docs/VISUAL-FLASH.md`，记录连接模式、GPT/XML 规则、安全门禁和真机未验证边界

### EDL 与整包刷写安全加固

- 9008 端口改为每次任务重新探测；仅当前 Firehose 会话持有的端口可跳过重新枚举，防止陈旧 UI 快照指向另一台设备
- 新增 Firehose 会话登记：已建立会话时复用，配置失败或取消时清除；整包刷写返回 `epoch`，避免旧完成事件串到新任务
- 停止操作按进程 owner 限定，`edl.stop` 只终止 EDL 自己的子进程，不再 `KillAll` 误杀其他通道
- 固件包新增 `all_files_checksum.txt` 清单校验：整包 / 选刷在写入前核对 MD5 与相对路径，缺失或任一不匹配即拒绝
- 整包 rawprogram XML 增加 GPT 专用写入路径：先校验候选主备 GPT 的 CRC、disk GUID、条目一致性、程序范围，再写 GPT；写后重读活表再校验普通分区
- rawprogram XML 与所选分区强制对齐：拒绝 XML-only 空任务、表外分区、LBA/容量不一致、镜像缺失或镜像大于声明容量；缺少 `SECTOR_SIZE_IN_BYTES` 时不再默认 512
- Patch XML 改为写前预检：整族缺失按无补丁包继续并留日志，部分缺失直接拒绝；补丁分区参与机型绑定与关键分区告警
- 整包刷写将 GPT 行从普通分区列表中剥离，避免 GPT 已替换后拿旧活表校验失败；含 GPT 的包不允许混入表外分区
- 机型 / 项目号绑定修正：纯数字项目号只匹配非数字边界后缀，`10` 不再误匹配 `110`；`expectedProduct` 增加格式校验
- `super.img` 合并失败改为 fail-closed：删除陈旧输出与半成品，`simg2img` / `lpmake` 非 0 或产物为空即失败，不再复用上一次的 `super.img`
- GPT 解析统一增加 header / entry CRC32 校验；损坏 GPT 的 rawprogram 重写从“继续使用原 XML”改为拒绝
- OFP/OPS 解包失败或取消时清理本次新建的解包目录，避免残留半成品被后续流程误用
- 分区备份增加总大小溢出检查与目标磁盘剩余空间预检（保留 256 MiB 余量）
- 镜像写盘增加扇区对齐校验；临时 flash XML 在成功、失败、取消路径统一清理
- `edl.backupPartitions`、`edl.flashRom`、`edl.flashSelected` 的写入 / 擦除 / 备份入口接入统一 owner 作用域和活动任务互斥

### 欧加 EDL 三文件强制校验

- 欧加 Firehose 入口补齐第三个文件 `Sig (*.bin)`；页面现在明确要求编程器、摘要、签名三项，缺任一项时「进入 Firehose」和「开始刷入」直接禁用
- 前端编程器选择器兼容 `.mbn / .melf / .elf`，摘要选择器兼容 `.bin / .elf`；通用 EDL 保持摘要可选且不显示签名项
- 后端 `edl.enterFirehose` / `edl.flashRom` 强制校验 `digest` 与 `sig`，并按 `programmer → digest → verify → sig → sha256init → configure` 顺序发送
- `EdlService` 新增签名表发送路径，复用 `fh_loader --signeddigests`，与摘要表分两次发送，避免把两者合并
- MCP `edl_enter_firehose` / `edl_flash_rom` schema 将 `sig` 加入 `required`，并把 MCP 的 `requireDigest` / `verify` 固定为 `true`
- 修正欧加 EDL 左栏 `OFP/OPS` 按钮在窄列下的溢出，改为独立整行按钮

### MCP、前端契约与测试

- `McpArgumentFilter` 增加 `const`、`pattern`、嵌套 `required`、数组 `items` 校验，MCP 参数不再只做顶层类型检查
- 前端新增 `VfMode`、`VfPartition`、`VfDoneEvent` 等类型；`awaitDone` 增加 `vf` 分类与可重置看门狗；`bridge` 长任务白名单补齐 `vf.*`
- 新增测试：`VisualFlashXmlTests`、`VisualFlashCompletionTests`、`FirmwareIntegrityVerifierTests`；GPT 测试补齐 header / entry CRC 夹具；MCP 契约与安全测试同步 `sig`
- 验证：WPF Release 构建通过；后端 707 项测试通过；前端 lint、build 通过，43 项测试通过

### 涉及文件

- 新增：`src/Bridge/WebUIBridge.VisualFlash.cs`、`src/Bridge/VisualFlashCompletion.cs`、`src/Bridge/EdlSessionRegistry.cs`、`src/Core/VisualFlashXml.cs`、`src/EdlCore/FirmwareIntegrityVerifier.cs`、`docs/VISUAL-FLASH.md`、3 个对应测试文件
- 修改：`frontend/src/pages/VisualFlash.tsx`、`EdlFlash.tsx`、`frontend/src/lib/{api,awaitDone,bridge}.ts`、`src/Bridge/{WebUIBridge.Methods,WebUIBridge.Workflows,WebUIBridge.EdlGeneric,WebUISafety,DoneEventContract}.cs`、`src/EdlCore/{EdlService,GptParser,ProcessRunner,OfpDecryptor,RawProgramXmlProcessor,SuperMergeService,FirmwarePackageClassifier}.cs`、`src/WebUIWindow.xaml.cs`、`src/MCP/{ToolRegistry,McpArgumentFilter}.cs`、`README.md`、`docs/DEVICE-SAFETY.md`、`.editorconfig` 及对应测试

### 边界

- 设备侧 `dd`、`fastboot flash`、不同厂商 GPT 布局尚未在本轮真机验证；交付前仍需在目标机型做只读探测和单分区写入验收
- 版本 3.2.321，构建号 321

## 3.2.320

2026-11-20 发布
2026-12-03 收口

- 设备写入闸：关键分区与未知分区拒绝，GPT 回写按活表逐项校验，LUN0 格式化拒绝，persist/sns/secdata 擦除拒绝
- 整包刷写：欧加/小米增加机型绑定；小米增加 unlocked 与 anti 前置；容量表为空时引导类分区拒绝，纯数据包豁免并留日志
- TWRP：dd 与 sync 期间屏蔽取消，取消在落盘后生效；断电半写仍无自动回滚
- EDL：整包含引导分区且设备项目号不可读时，expectedProduct 必填；通用包缺项目号时同样要求显式声明
- Super：镜像尺寸与设备容量不符时默认拒绝，`SUPER-MISMATCH` 强确认可豁免
- 测试：后端 688，前端 43；Debug/Release 构建 0 警告 0 错误
