# 设备侧验收清单（4.x）

本清单用于设备侧行为验收，所有条目均涉及实际设备操作。仓库内的构建、单元测试与门禁测试验证代码路径与守卫生效，不替代设备侧结果。网络修复、截屏与多设备路由不改变下列写入路径的判定标准。

逐条填写结论，任一失败项都在提交发布前修掉或明确降级说明。每项都给出失败判据，不要只写「通过」。

通用前置：

- Windows 10/11 x64，安装待发布安装包，`platform-tools` 与本包 `vendor` 目录齐全
- 设备已解锁（需要写分区的项目），USB 数据线直连，关闭第三方手机助手
- 开始前记录设备型号、系统版本、内核版本、当前槽位
- 破坏性项目一律在**不承载用户数据**的机器或已备份的机器上做

---

## 1. misc 补丁重启到 Recovery

- 入口：主页 →「misc 补丁重启（仅 ADB + root）」→ 强制重启到 Recovery（misc 补丁）
- 前置：设备已 root，ADB 连接正常（`adb devices` 为 `device`）
- 步骤：选择该项 → 输入确认词 `MISC-REBOOT` → 确认
- 预期：日志依次出现 dd 备份、备份大小校验、补丁推送与 2048 字节校验、写入、`sync`、回读逐字节一致；随后设备重启进入 Recovery
- 失败判据：任一环节报错却仍显示成功；回读不一致却没有回滚日志；设备重启后仍进系统
- 覆盖：`edl.rebootToRecovery`（`src/Bridge/WebUIBridge.Edl.cs`）、`MiscImageBuilder`、`WebUISafety.GuardBuiltinMiscWrite`

## 2. misc 补丁重启到 FastbootD 与通用写 misc 必须仍被拒

- 入口 A：同上，选「强制重启到 FastbootD（misc 补丁）」→ `MISC-REBOOT`
- 预期 A：写入与校验过程和第 1 项一致，设备进入 fastbootd（`fastboot devices` 可见）
- 入口 B：通用 EDL → 选定分区刷写，把 `misc` 选进去，输入 `FLASH-BOOT`
- 预期 B：程序直接拒绝并提示 `misc` 属于数据/状态分区；TWRP 用户镜像写 `misc` 同样拒绝
- 失败判据：入口 B 竟然写成功；入口 A 的回滚路径在故意断开数据线时不触发
- 覆盖：`GuardPartitionWrite`（通用拒绝）与 `GuardBuiltinMiscWrite`（受控例外）互不影响

## 3. 通用 EDL 分区刷写、擦除与 LUN 格式化口径

- 入口：通用 EDL
- 步骤：① 读分区表 → 选定 1 个非关键分区刷入 → `FLASH-BOOT`；② 擦除 1 个可重建分区 → `ERASE`；③ 对非 0 LUN 执行格式化 → `FORMAT-LUN<n>`
- 预期：① 写入成功、回读校验通过；② 擦除成功；③ 非 0 且条目全为数据/状态的 LUN 放行，LUN0 与含引导条目的 LUN 被拒
- 失败判据：关键分区（super/system/GPT/abl/xbl/tz/modem/vbmeta 等）任何一条被放行；擦除 `persist`/`sns`/`secdata` 被放行
- 覆盖：EDL 写入/擦除/格式化闸门，`EdlPartitionRules`

## 4. 可视刷写两种模式

- 入口：可视刷写
- ADB 模式：读物理 GPT → 备份 GPT bin 与 rawprogram XML → 选 1 个分区回读 → 选 1 个分区写入 → 停止
- Fastboot 模式：`getvar all` 读分区容量 → 回读 1 个分区
- 预期：GPT 主备 header 与条目 CRC 校验通过；回读文件名按 `LUN{lun}_{partition}` 生成；停止按钮在写入中不产生半写
- 失败判据：GPT 校验失败仍继续；多 LUN 同名文件互相覆盖
- 覆盖：`vf.*` 调用入口与 `VF.done` 契约（`docs/VISUAL-FLASH.md`）

## 5. 欧加 FBD 修复与 MTK 设备拒绝

- 入口：欧加工具 → 修复 FastbootD
- 步骤：选同版本全量包目录 → `OUGA-FBD-FIX`
- 预期：QC 五件 / MTK 六件关键分区齐全时通过并双槽写入后重启 fastbootd；缺分区直接拒绝；MTK（`lk` 类）设备在刷写前被终止并给出平台判定
- 失败判据：缺 `boot`/`vbmeta` 仍继续；MTK 设备被当 QC 刷写
- 覆盖：`ouga.fixFastbootD`、`OugaPlatformClassifier`、`FixFastbootDImageResolver`

## 6. 欧加整包与自动恢复

- 入口：欧加线刷 / 欧加工具 → 自动恢复
- 步骤：整包含引导分区时填机型锚点 → `OUGA-FLASH`；自动恢复填品牌/系列/机型 → `OUGA-BRICK`
- 预期：`getvar product` 与锚点不一致时拒绝；自动恢复按版本接口取包、下载、解包、刷入，中途失败停在当前步骤不重试
- 失败判据：机型锚点不匹配仍刷；自动恢复失败后自动重试或静默继续
- 覆盖：`ouga.flashStart`、`ouga.autoBrick`、`aftersalesMode` 三态

## 7. 小米整包

- 入口：基本刷入 → 小米整包
- 步骤：填 `expectedProduct` → 按需勾选清除数据 / 回锁 / 跳过 anti → 输入 `XIAOMI-FLASH`，并按勾选项追加 `WIPE-DATA`、`BL-LOCK`、`SKIP-ARB-CHECK`
- 预期：`getvar unlocked` 非 `unlocked: yes` 时拒绝；包内 anti index 低于设备时拒绝；只有强确认才能绕过 anti
- 失败判据：未解锁仍刷；anti 检查被默认跳过
- 覆盖：`basic.xiaomiFlash`、`XiaomiFlashScriptParser`

## 8. AVB 分析与重签

- 入口：AVB工具
- 步骤：① 选 vbmeta.img 做只读分析，记录主/链式公钥指纹与算法；② 选同一批镜像按非链式 / 链式 / AOSP 三模式之一重签，输入 `AVB-SIGN`；③ 用自选密钥文件重签一次
- 预期：分析结果与 `avbtool info_image` 一致；重签产物回读验签通过；篡改 auth block 后引擎报验签失败；未选密钥时提示「未随附 AOSP 测试私钥，请选择 vbmeta 签名密钥文件（.pem/.pk8）」
- 失败判据：签名字节错误仍显示校验通过；重签后设备无法通过 vbmeta 校验（需通过 fastboot 写入设备后确认）
- 覆盖：`NativeAvbRebuilder`、`AvbSignatureVerifier`（PKCS#1 v1.5 `VerifyHash`）、`avb.sign` + `GuardAvbLocalRewrite`

## 9. 脱机修补与一加自动 ROOT

- 入口：ROOT 修补
- 步骤：① 选 boot/init_boot 与方案（Alpha / KernelSU / SukiSU / ReSukiSU / APatch / FolkPatch）→ 生成方案 → 执行脱机修补；② 选产物写入 `boot` 或 `init_boot`，输入 `FLASH-BOOT`；③ 一加设备点「识别设备」→「一加自动 ROOT」→ `AUTOROOT`
- 预期：方案能正确判定目标分区与缺失资源；kptools / ksud 真实产出 `*_patched.img` 且非空；刷入后设备可正常开机并取得 root；自动 ROOT 任一步失败停在当前步骤
- 失败判据：资源缺失仍报方案就绪；空产物被当成功；刷入后无法开机
- 覆盖：`patch.*`、`OfflinePatchPlan`、`KernelPatchResource`/`LkmPatchResource`、`RootManagerDetector`
- 说明：Alpha 方案依赖 `magiskboot.exe`，当前发布包不随附，该项应报明确错误而不是尝试执行

## 10. 设备文件读写与并发门禁

- 入口：文件传输
- 步骤：① 在 `/sdcard` 新建文件与文件夹（`ADB-TRANSFER`）；② 删除一个文件、一个目录（目录勾选递归，`FS-DELETE`）；③ 在写入进行中同时触发 EDL 刷写
- 预期：新建在只读系统分区下被拒、`/data/adb` 放开；删除不存在的目标报「目标不存在」；删除后目标仍在报失败；并发时后一个操作在 15 秒内报「有其它设备操作在进行」
- 失败判据：删除后仍报成功；并发写设备没有被拦住
- 覆盖：`fs.create` / `fs.delete`、`DeviceOperationGate`、`ProbeDeviceEntryAsync`（`stat -c` 失败回退 `ls -ld`）

---

## 附录 A：已知限制与未随包能力

- 界面语言：标题栏可切换简体中文 / English / 日本語，文案与提示走字典；程序日志与错误文本为中文，不随界面语言切换，属已知限制
- GKI 制作：入口已提供，程序调用随包 `GKIPatch.bat` 并要求自备 `magiskboot.exe`；缺失时明确报错，不尝试执行
- 云端编程器：云端目录仅作编程器、digest、sig 的来源之一，本地文件与显式指定文件优先级最高；服务端不可达时如实报错

## 附录 B：只读回归（15 分钟）

设备信息刷新与多设备列表、投屏启动与停止（`mirror.stop`）、Payload 解析与提取、模块管理器探测与安装分派、ROM 目录与下载链接、备份助手 GPT/分区备份。这些只读路径不写设备，出问题只需记录现象，不阻塞发布。
