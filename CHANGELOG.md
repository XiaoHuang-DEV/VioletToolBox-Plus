# 变更日志

> 格式遵循 Keep a Changelog 1.1.0，版本号遵循 Semantic Versioning 2.0.0。

## 4.2.0（2027-01-02）

新增 MacOS 原生版本，完善工具状态查询、GKI 制作与错误提示；Windows 版安装包与校验文件为 `VioletToolBox-4.2.0-x64-Setup.exe` 与 `SHA256SUMS.txt`，MacOS 版为 `VioletToolBox-4.2.0-arm64.dmg`

### Windows

#### 新增

- 工具状态查询：界面与 MCP 工具 `tool_statuses` 可查询 adb、fastboot、scrcpy、kptools、ksud、magiskboot 的可用性、路径、来源、缺失原因与修复指引
- 用户工具目录：将自建的 kptools、magiskboot 等可执行文件放入 `%LOCALAPPDATA%\VioletToolBox\toolchain\local` 后会被识别，工具状态中标明来源，缺失提示附该目录路径
- 设备选择：主页「已连接设备」列表可选中 Fastboot 设备，连接多台 Fastboot 设备时按所选序列号执行 Fastboot 操作，MCP 工具 `device_select` 增加 `transport` 参数，可分别选择 ADB 或 Fastboot 设备
- 欧加线刷快捷云提取：支持直链全量包与本地 Payload，云端全量包改为按需读取所选分区，不再下载整包，提取过程中可在卡片内停止

#### 改进

- 投屏、基本刷入、脱机修补、备份助手、安卓通用、应用管理页按工具状态判断可用性，工具缺失时显示具体缺失原因与修复指引，替代原先的通用失败提示
- ROOT 修补页的 GKI 制作改由程序直接调用 magiskboot 完成解包、DTB 修补、内核解压、initramfs 标记与重打包，缺少 magiskboot 时给出缺失原因与自建方式
- 工具状态与设备列表查询增加短时缓存，切换页面与刷新设备列表响应更快
- MCP 文档与 Agent Skill 参考文档同步补充新增工具与设备选择说明

#### 修复

- 修复外部工具启动失败时显示英文系统报错与本地路径的问题，改为中文提示
- 修复文件或目录路径参数为空时显示英文参数异常的问题，改为中文提示
- 修复 ROM 目录、版本列表与下载链接查询在接口返回空内容、非 JSON 或服务端错误时显示解析异常或原始响应的问题，改为中文提示
- 修复 MCP 请求缺少工具名时返回内部错误而不是参数错误的问题
- 修复下载暂停时删除半成品与 .aria2 控制文件导致无法从断点继续的问题，暂停后保留已下载数据与控制文件
- 修复欧加线刷应用 Patch XML 时任一补丁缺失或执行失败仍继续后续补丁的问题，改为立即中止并终止流程，避免设备分区表停留在中间状态
- 修复欧加整包 rawprogram XML 中 GPT 条目的 start_sector 使用 NUM_DISK_SECTORS 表达式时无法写入或定位错误的问题，按候选 GPT 容量解析为数值扇区并校验后再写入
- 修复欧加整包刷写跳过 Patch XML、缺少全部 patch XML 或 patch XML 不含设备端 DISK 补丁时仍继续写入 GPT 的问题，改为在写入前拒绝
- 欧加整包刷写补充 Patch 应用后的设备主备 GPT 结构复核，读取主备 GPT 头与条目区校验签名、CRC32 与互指关系，复核失败时终止流程且不重启设备
- 补齐原生 rawprogram 写入预校验，缺少或非法 start_sector、缺失或非法扇区大小、sparse 标记、非零 file_sector_offset 与超过声明扇区范围的镜像均在写入前拒绝
- 补齐候选主备 GPT 头 MyLBA 与 AlternateLBA 互指一致性校验

#### 移除

- 移除随包批处理脚本 `GKIPatch.bat`

### MacOS

#### 新增

- MacOS 原生版本：面向 Apple 芯片，界面与业务功能覆盖 Windows 版，标注为 Windows 专属的系统工具除外，应用包自带运行环境
- MacOS 原生菜单栏：文件、编辑、视图、帮助四组菜单，重新加载、缩放、全屏、退出等快捷键按平台使用 Command 或 Control，缩放范围 0.5 至 2.0，关于窗口显示当前版本号
- MacOS 与 Windows 的入口差异：使用系统原生标题栏与窗口控制，页面标题栏不显示最小化、最大化、关闭按钮以及「打开 CMD 命令行」「打开设备管理器」按钮，网络修复入口仅在 Windows 显示，下载专区不显示 Neko 与 NDM 启动器，「打开保存目录」使用访达打开
- MacOS 端 EDL 与欧加线刷：新增原生 USB 传输，自动识别 9008 端口，支持 Sahara 镜像传输、Firehose 读写擦除以及欧加线刷的摘要与签名校验，所需 USB 组件随应用包提供
- MacOS 下载引擎：下载页与欧加售后包自动下载使用内置下载引擎，支持暂停、断点续传、SHA-256 校验与下载大小上限，不依赖外部下载程序
- MacOS Super 合并：分段 super 镜像与散包 Super 合并使用内置合并引擎，支持 Android sparse 镜像展开与动态分区元数据生成，不依赖外部工具
- MacOS 运行时工具下载：缺失的 adb、fastboot、scrcpy、ksud 在缺失提示中提供「下载并安装」操作，显示下载进度并支持取消，完成后自动刷新工具状态，已缓存时不重复下载，对应 MCP 工具为 `tool_install` 与 `tool_install_cancel`
- MacOS 用户工具目录：将自建的 kptools、magiskboot 等可执行文件放入 `~/Library/Application Support/VioletToolBox/toolchain/local` 后会被识别，工具状态中标明来源，缺失提示附该目录路径
- MacOS 缺失工具自建说明：对官方未提供 MacOS 产物的 kptools 与 magiskboot，缺失提示给出原因、自建方式与用户工具目录，自建完成后可被程序识别
- MacOS 文档：多语言 README 与相关文档同步补充 MacOS 版本说明

## 4.1.0（2026-12-19）

4.0.0 之后的首个功能更新，包含刷机能力与 MCP 工具补齐、中文 / English / 日本語界面文案规范化、主窗口圆角修复及文档体系整理。安装包与校验文件为 `VioletToolBox-4.1.0-x64-Setup.exe` 与 `SHA256SUMS.txt`

### 新增

- 刷机前只读静态检查：新增调用入口 `edl.flashPreflight` 与 MCP 工具 `edl_flash_preflight`，按 `edl.flashSelected` 相同参数校验分区写入守卫、确认词语法（`formatDataAfter` 时需追加 `ERASE`）、分区 LUN 与容量、镜像是否存在/为空/超容量/扇区对齐、固件清单完整性及 `protectLun5` 跳过 `userdata` 的提示，返回 `{ ok, ready, errors, warnings, partitions }`，不访问设备、不写文件、无副作用，确认词不正确只写入 `errors`
- 可视刷写 MCP 工具补齐：新增 `vf_detect`、`vf_read_table`、`vf_read_partitions`、`vf_backup_gpt`、`vf_write_selected`、`vf_erase_selected`、`vf_replay_script`、`vf_backup_batch`、`vf_stop`，与既有 `vf_load_rom_folder`、`vf_load_rom_file`、`vf_parse_script` 一起覆盖可视刷写全部调用能力
- 新增刷机 Agent Skill：`skills/violet-toolbox-flash/SKILL.md`，配套 `references/tools.md`、`references/workflows.md`、`references/confirm-words.md`，覆盖 MCP 接入、刷机路径选择、逐工具参数、确认词、长任务事件轮询与安全边界
- MCP 页新增「已注册工具」卡片：显示筛选数量与工具总数，支持按工具名或确认词搜索，标注破坏性操作与确认词，列表可滚动查看
- MCP 工具与界面能力对齐：补齐设备、EDL、欧加、ROOT 修补、AVB、投屏、文件传输与应用管理共 39 个工具，`ToolRegistry` 注册 145 个设备与固件工具，另有 `violet_get_events` 事件查询工具，合计 146 个；桌面工具目录与 MCP 服务共用同一清单，Agent Skill 参考文档同步更新
- Agent 接入页集成 `violet-toolbox-flash` Skill：支持预览入口与参考文档、复制单文件或完整 Skill 文本，以及通过 `skill.export` 导出 ZIP 包；Markdown 源文件同时嵌入程序集，安装包裁剪独立 `.md` 后仍可导出
- MCP 参数校验补充嵌套对象属性的递归校验：嵌套字段的必填、类型与枚举按 Schema 声明逐项检查
- 界面新增完整日语本地化：`ja.ts` 与中文词典键集同步，标题栏按简体中文 → English → 日本語循环切换，日语词典独立分块按需加载
- 投屏页新增「自动投屏」开关：开启后每 2 秒检测已连接设备且当前无投屏会话时按当前参数自动启动，与自动重连协调并在停止投屏时一并关闭
- ROOT 修补页新增 GKI 制作入口：程序调用随包 `GKIPatch.bat` 将 `boot.img` 与可选内核重新打包为 `boot-new.img`，程序目录缺少 `magiskboot.exe` 时明确报错
- EDL 页新增云端引导包入口：移植上游 `violettool.top/firehose/` 清单获取、授权链接签名、下载解压与本地缓存（支持 oneplus 旧目录回退），加载后自动回填编程器、摘要与签名路径

### 改进

- 界面长任务白名单补充 `cmd.exec`、`edl.flashPreflight`、`edl.cloudLoaders`、`edl.cloudDownload`、`patch.gkiBuild`、`downgrade.packageMetadata`、`rom.repairNetwork`、`app.installApks`、`app.freeze`、`app.unfreeze`、`app.clearData`、`app.freezeMiuiUpdater`、`app.restoreMiuiUpdater`，避免长耗时调用提前超时
- ROOT 修补页 GKI 制作新增「修补 DTB」与「Kernel hexpatch」选项，并传递 `patchDtb` / `wantInitramfs` 参数
- EDL 与欧加线刷切换 ROM/包时清理旧分区表、raw XML 与 `expectedProduct` 绑定，避免旧包状态污染新任务
- 修复英文、日文窄窗口下页头与扩展按钮布局换行问题，并清理 3 个无引用词典键
- 主页设备信息刷新改为并发执行 5 条只读 adb 探测（属性、内存、电量、存储、CPU），并复用预编译正则解析结果
- 界面页面日志统一使用 `useLogLines`：19 个页面共用日志状态、写入与清空逻辑，日志在 16ms 窗口内合并批量刷新，保留条数受统一上限控制，降低高频输出下的整页重渲染
- EDL 输出解析优化：进度百分比与分区行匹配使用预编译正则和静态跳过表，百分比解析改用 `ValueSpan` 直接读取，trace 文件监控复用 64KB 缓冲并采用无缓冲异步读取
- MCP 调用性能优化：参数过滤按工具 Schema 缓存编译结果（最多 512 个，非法 Schema 不缓存），过滤结果由 `Utf8JsonWriter` 直接写出；工具目录改为惰性构建并复用不可变只读结果；工具 Schema 解析为独立的 `JsonElement`，去掉启动时的 `JsonNode` 往返
- 对齐 MCP 刷机工具契约：`edl_flash_partitions` 补齐 `expectedProduct` 与 `FLASH-BOOT`/`FLASH-BOOT+ERASE` 确认词枚举，`edl_flash_rom` 的 `xmls` 支持路径字符串或 `{path}` 对象，`ouga_flash_start` 补齐 `abTargetSlot` 与 `aftersalesMode` 一致性约束
- MCP 服务说明与 MCP、架构、可视刷写文档同步可视刷写工具、确认词、事件契约、未暴露入口边界与 Agent Skill 入口
- 英文与日语界面词典改为独立分块按需加载：中文词典直接加载，存在非中文语言偏好或切换语言时才加载对应语言块，加载完成前回退中文，加载失败可重试
- 简体中文、English、日本語界面文案统一改写为专业严谨表述，移除句末句号、口语、开发状态与内部实现信息；原生窗口提示与程序错误文本同步规范
- 主页设备信息新增电量百分比字段 `batteryLevel`，投屏窗口标题可选取电量
- EDL 刷机前接入只读静态预检：提交前校验分区守卫、LBA/镜像与确认词，预检未通过时不再弹出确认框；需要机型绑定的分区或 rawprogram XML 时强制要求机型/项目号
- 隐藏 ROOT 方案改为单选：程序校验必须且只能选择一个已知方案，GKI 方案输出安卓 12+ 与备份原厂内核提示
- 投屏页与 EDL 页窄窗口布局改为单列自适应，EDL 附加工具与 LUN 控件在窄屏下不再溢出
- 启动与切换性能优化：主页随壳同步加载，图标独立分包并内联碎小公共块以减少首屏和切页请求；路由空闲预取与悬停预热、已访问页面同步切换并加入轻量页面过渡；非中文词典后台预热并异步过渡切换
- WPF 启动优化：移除无消费者的 `Themes` 资源字典，免责声明显示期间并行预热 WebView2 环境，首次启动缓存清理延后到首屏加载之后执行

### 修复

- 主窗口圆角改用 DWM 抗锯齿圆角并隐藏系统边框，正常窗口与最大化状态按 DPI 更新圆角偏好；系统不支持 DWM 圆角时回退 20 DIP 区域裁切；子窗口区域按窗口状态同步清理
- 备份页读取联系人失败时显式报错并清空列表，不再保留旧数据或静默失败
- 移除界面未使用的 `upgradeCheck` 与 `vfLoadRomFolder` 包装并补齐对应测试
- 整包刷写策略补充重复分区、GPT 表条目与空关键分区守卫；缺少 `all_files_checksum.txt` 的整包不再静默跳过校验，改为计算并记录包内容 SHA-256 指纹与告警
- 降级助手补充 APK 结构校验与下载地址协议校验，拒绝越界 `pkgIndex`；跳过 ADB 推送前同时核对手机端文件大小与 MD5
- MCP 参数过滤递归剔除嵌套对象与数组元素中未声明的键并记录丢弃路径
- 修复 `cmd.exec` 原始 fastboot 守卫的绕过面：`--set-active` 不再跳过后续 flash/erase 校验，同一命令出现第二个破坏性动作时直接拒绝；`fastboot flash` 现在校验本地镜像存在、为常规非空文件、必须通过 `-s` 指定设备且不超过分区容量
- 修复 `edl.flashRom` 在写入 GPT 前缺少整包前置校验的问题：所选镜像与 rawprogram 条目补充重复项、LBA 范围、容量、扇区对齐与重叠检查；`edl.flashSelected` 写入前强制执行完整 `FlashPreflight`（含固件清单校验）
- 修复售后空 Super 修补（`repair.run`）未核对设备机型的问题：写前强制比对 `fastboot getvar product` 与所选机型，确认后刷写前再次核对序列号与机型
- 修复 ROOT 修补镜像刷写入口只做参数校验却返回成功的问题：确认后按当前槽位解析目标分区、校验分区容量并执行 fastboot 刷写
- 修复 Ouga FastbootD 修复刷写前未检查停机锁状态与镜像容量的问题
- 修复 EDL 预检、整包解析与单分区刷写校验阻塞界面线程的问题：整包 MD5 校验与参数校验移至后台线程执行
- MCP `download_start` 补齐 `outputPath` 参数声明，`outputDir` 与 `outputPath` 二选一；为设备重启、网络修复、进入 Firehose、应答修补确认等工具补标 Destructive
- 清理界面零引用的 `upgrade.check` 路由与桩处理器，补充 MCP 审计表遗漏的 `extraSusfs`/`manager` 键与工具清单说明
- 适配新版 .NET SDK 分析器规则：网络探测超时改用 `WaitAsync`，修正 Super 合并的候选路径拼接与相关测试写法
- 修正 MCP 参数校验遗漏嵌套字段的问题，嵌套对象属性的类型、枚举与必填约束现在完整生效
- 修复 `edl_flash_partitions` 将确认词固定为 `FLASH-BOOT` 导致开启 `options.formatDataAfter` 时合法 `FLASH-BOOT+ERASE` 被拒绝的冲突
- 修复 `ouga_flash_start` 在 `aftersalesMode` 与旧布尔开关同时传入且不一致时被静默覆盖的问题，改为明确拒绝冲突输入
- 补齐 `AvbTools` 页面日志处理函数的依赖，避免旧回调在依赖变更后继续使用
- 投屏页「停止投屏」只停止本工具跟踪的 scrcpy 会话，不再全局结束用户自行启动的 scrcpy
- 自动重连开关调用失败时恢复原状态并记录错误，按程序返回的启用状态同步界面
- 修复 `frontend/scripts/check-i18n.mjs` 在 Windows 路径分隔符下无法命中词典白名单、把日语与中文词典误计为残留文本的问题
- 放宽刷机前热路径测试的文件监控等待上限，避免 Windows 冷启动或高负载时偶发超时

### 工程

- 版本基线切到 4.1.0，安装包名称、文件版本与产品版本由 `installer/VioletToolBox.iss` 统一生成
- 移除未接线的 `src/EdlDynamicSuper/` 动态 Super 规划与 LP 构建模块及其专属模糊测试，保留 `src/GlobalUsings.cs` 的全局 `System.IO` 引用与仍在使用的 `LpMetadataParser` 测试
- 文档目录补充多语种 README 入口，移除公开导出脚本中对不存在文档的悬空排除项
- MCP 文档与架构文档同步工具数量：145 个设备与固件工具加 `violet_get_events`，共 146 个
- 补充刷机前检查、MCP Schema 缓存与参数过滤、输出解析、界面日志 Hook 的自动化测试
- 补充可视刷写 MCP 工具参数与确认词、`ouga_flash_start` 售后模式冲突、Agent Skill 工具清单一致性的契约测试
- 补充仓库入口与各目录契约文档，统一 README 命名与上游归属说明，移除遗留的开发快捷方式 `assets/VioletToolBox-dev.lnk`
- 补充自动投屏决策、隐藏根方案校验、EDL 云端清单解析/签名/下载缓存与 GKI 相关自动化测试
- 修正路线图与上游不符的表述，补齐 English、繁體中文、日本語、한국어、हिन्दी、Tiếng Việt 多语种 README 与语言索引
- 文档整理：历史变更汇总迁移至 `docs/_archive/`，更新根目录与多语种 README、架构、MCP、设备安全、可视刷写、打包与设备侧验收文档，移除过时计数与内部实现表述，全部文档链接通过检查
- 新增键同步到 zh/en/ja 词典与 `check-i18n` 校验脚本，日语词典纳入覆盖检查

## 4.0.0（2026-12-13）

自 v3.3.1 起的全部变化。3.3.2 曾打包装载但因界面残留内部信息撤下，未对外发布，其内容并入本版。发布物见 GitHub 发行页 v4.0.0。

4.0.0 是 3.3.x 线的收口基线：界面不再暴露内部实现细节，对外口径与随包边界一并固定下来。

### 新增

- ROM 专区「修复网络」：把所有已连接物理网卡的 DNS 改为 223.5.5.5 与 1.1.1.1，清空解析缓存后逐台解析 violettool.top 验证；需要管理员授权，VPN 与虚拟网卡不动，授权窗口 3 分钟无响应即停止等待
- 投屏页「截屏」：抓取当前画面保存到「图片\VioletToolBox」，设备侧临时文件与拉取中断都能收尾
- EDL 未指定编程器时从解压后的引导包内定位：优先 sahara 清单，其次按已知镜像集合成清单，最后回落原始 firehose；欧加包同时配对摘要与签名文件
- 多设备接入：主页选中某台设备后，文件浏览、应用管理、备份、传输等 adb 操作按该设备串号下发；只有一台时行为不变，多台未选中会提示先选设备
- 网络修复与截屏注册为 MCP 工具，网络修复保留 NETWORK-REPAIR 确认词
- 随包组件缺失统一提示「安装可能不完整，请重新安装」，不再逐项点名工具

### 改进

- 界面不再回显执行的 adb / fastboot 命令，成功时的原始工具输出不进日志，日志改为描述操作本身
- 投屏页移除命令预览面板；MCP 页与关于页只保留接入所需信息，不再展示工具清单细节与归档链接
- ROM 下载源说明不再写接口地址与解析链路，只描述可用来源与失败后的处理
- 错误提示统一脱敏：本机绝对路径替换为「当前用户 / 该路径」，可执行文件名替换为「所需组件」，不再出现裸 `*.exe`
- 拒绝覆盖类报错只带文件名，不带完整路径
- 应用管理、恢复出厂、卸载等确认框去掉 pm 命令原文，只保留操作后果与确认词
- 失败提示里的 `exit N` 统一改为「代码 N」；传输、备份联系人、投屏说明里的命令写法改为功能描述
- 下载器标签统一为「官方下载器 / 备用下载器」，与随包边界一致

### 修复

- 命令失败时保留脱敏后的工具报错（掩掉路径与文件名，保留失败原因），不再只剩退出码
- 启动异常弹窗、开启无线调试报错、EDL 装载器日志、脱机修补缺件清单不再打印本机绝对路径与可执行文件名；原始文本只写入 crash.log 与会话日志
- 桥接层输出的异常消息统一过脱敏，避免绕过前端处理直接上屏
- 合并界面文案改造时丢失的错误措辞补齐
- 脱机修补 Alpha 方案缺件提示不再点名具体工具，改为「所需组件未随本次发布提供」
- 恢复网络与截屏在 MCP 侧的参数契约，补上工具计数与确认字段描述

### 工程

- 新增桥接脱敏回归测试 8 项，覆盖用户目录、盘符路径、UNC、可执行文件名、堆栈帧与多行合并
- 版本基线切到 4.0.0，安装包名称、文件版本与产品版本由 `installer/VioletToolBox.iss` 统一生成
- 打包文档、路线图与验收清单的版本指代同步到 4.x；公开导出的缺口描述按实际代码改正

### 并行清查（47 处）

后端 22 处

- 18 个无参设备操作闸改为带 15 秒超时、可取消的获取方式，异常路径也能释放
- Super 合并校验返回值并按输出目录落盘；ROM 提取、分区回读、GPT 备份、截图镜像在回报成功前校验产物存在且非空
- 归档条目名加白名单，`su -c` 路径加引号
- OFP / OPS 缺少长度字段时回退扇区长度，长度非正直接报错，不再产出 0 字节文件
- AVB 重建改走工作副本加原子替换；GPT 切槽拒绝两槽 type GUID 不一致
- erofs 解压失败不再把压缩字节当内容；lp metadata extent 越界改为报错
- Sahara 清单拒绝会破坏命令行的路径；魅族 302 跳转拒绝非 http(s)
- 删除保护表补齐 7 个只读分区；降级助手释放套接字，远端判重改用精确大小比对

前端 25 处

- 基本刷入看门狗从 5 分钟改为 20 分钟并按日志续期，避免健康线刷被误判超时
- ROM 取消自身失败时释放闸门；传输失败详情进入面板
- 可视刷写取消不再重复写日志，新任务清理完成回执残留
- 投屏、修复、备份、下载的静默失败与未脱敏错误补齐
- 基本刷入页删除 9 处原始命令副标题，执行实参与逻辑未改
- zh / en 12 个键去掉「后端」「契约错误」等术语，键名与双语键集合不变

### 收口补修（四项待定项）

- 脱机修补与全自动 ROOT 的回执按实际产物判定：修补镜像未生成或校验不过、刷写链未执行时回报失败并给出原因，不再一律回报成功
- 修复 FastbootD 改为机型代号必填，写入前与设备 `getvar product` 比对，不一致直接拒绝
- 修复 FastbootD 每次写入前重读设备列表，出现第二台设备或目标串号消失即停止，避免中途换机导致写错机器
- 传输页新增「取消传输」：中断进行中的推送或拉取，终态事件仍由任务自身回报，取消回执与完成回执不会互相覆盖
- 魅族固件入口的跳转只接受 http/https 且落在 flyme.com 或 meizu.com 域名的目标；本地解析服务返回的地址拒绝内网与回环地址
- 来源校验不通过的候选链接不再交给下载器，链接面板直接略过，分区提取报「下载链接未通过来源校验」
- 新增重定向准入回归测试 8 项，后端测试总数 1358

### 已知限制

- GKI 制作仍无入口；缺少 magiskboot.exe 时 Alpha 脱机修补无法完成
- 全自动投屏未提供，现为手动启动加断线自动重连；上游同样没有自动启动入口
- fastboot 侧仍只允许单台设备连接
- 后端日志与异常文本仍为中文，不随界面语言切换
- 安装包未签名，首次运行会触发 SmartScreen 提示

## 3.3.1（2026-12-12）

### 新增

- 主页设备状态增加「系统安全 / SELinux」指标，状态区由 3 列扩展为 4 列
- 文件传输页在首次连接与重连后自动加载当前目录，空态区分「设备未连接」与「目录为空」，缩略图按可视区域懒加载并限制并发
- 界面文案改为集中式中英字典管理，页面按本地语言偏好取文案（缺省中文），已迁移脱机修补、ROOT 修补、AVB 工具、降级助手、文件传输、Payload、模块专区、备份助手等页面，后续页面沿用同一字典

### 修复

#### 窗口与界面

- 修复窗口外边框在圆角裁剪下缺失、边缘显示不完整的问题
- 窗口保留 1px 可见边框，WebView2 内容同步内缩 1px，子窗口圆角半径随外层减 1，避免原生区域裁剪吃掉边框
- 通用与欧加 EDL 的分区表移至右栏主位，Firehose 配置固定左栏，分区表获得完整可用高度
- OCDT 工具降为底部次要区并默认折叠，展开后保留离线分析与生成能力，不再与分区表争夺主操作区
- EDL 扩展功能与开始刷入收进右栏，日志固定在页面底部，减少次要工具对主流程的挤压
- 通用与欧加 EDL 的流程规则分开展示：欧加保留 devprg、摘要、签名三件套强制校验，通用允许摘要可选并保留 GPT、槽位、版本信息入口
- 通用与欧加 EDL 的页面职责与流程配置分开维护，底层分区读写、备份、擦除与日志能力共用，差异集中在 Firehose 配置、签名要求与扩展工具
- 修复欧加线刷、可视刷写和基本刷入的分区表复选框没有可点击控件、无法逐分区勾选的问题，恢复单选、多选与全选
- 修复可视刷写的小米脚本回放步骤同样无法勾选的问题，步骤选择恢复可用
- 脱机修补、ROOT 修补、AVB 工具、降级助手、ROM 专区、文件传输、Payload、可视刷写八页的长任务统一接入超时看门狗：进度事件重置预算，完成回执释放界面，超时后复位按钮并提示「状态未知，请确认设备」
- ROOT 修补的完成回执改为按操作与子任务匹配，陈旧回执不再把新任务的三个忙碌状态一起清掉
- 可视刷写进入 Firehose 不再跟随两小时的挂起预算假死，调用与超时判定竞速，超时后界面恢复可操作
- Payload、ROM 专区的取消在请求被接受时即释放界面，不再等待可能永不到达的完成事件

#### 刷写安全

- 欧加整包机型绑定由 bootloader 链扩展至 boot、init_boot、vendor_boot、dtbo、vbmeta、vbmeta_system、vbmeta_vendor、recovery、super、lk、preloader、modem，仅纯用户数据分区包豁免
- FBD 修复的分区清单对齐上游：Qualcomm 覆盖 boot、dtbo、init_boot、modem、recovery、vbmeta、vbmeta_system、vbmeta_vendor、vendor_boot，MediaTek 覆盖 boot、dtbo、init_boot、lk、vbmeta、vbmeta_system、vbmeta_vendor、vendor_boot，移除不属于该流程的 super
- FBD 写入前读取设备实时分区表，逐项解析目标槽位；无槽分区只写一次，有槽分区必须同时存在双槽，分区表为空或没有可写目标时拒绝执行
- EDL 整包在写入新 GPT 之前校验所有选中镜像：文件必须存在、非空且不超过目标分区容量，缺失、空文件或超出容量的包不再等到 GPT 已替换后才失败
- 欧加 Normal、Force、Pure FastbootD、A/B 四种模式统一改为先写目标槽、全部成功后再切换活动槽，modem 双槽写入纳入切换前的成功条件
- TWRP 可写分区的确认词由分区名统一为 FLASH-BOOT，工具参数定义、桥接校验与前端提示保持一致
- 小米防回滚校验仅针对 bootloader 链分区，仅含 boot、super 的包不再被要求提供 anti 元数据，跨机型 boot、super 仍由欧加机型绑定门禁覆盖
- EDL 切换 ROM 或 rawprogram XML 时先清空旧分区表，并把镜像目录同步到新 XML 所在目录；解析失败不再保留旧分区选择，避免旧分区列表配新镜像目录
- EDL 的 rawprogram XML 解析改为失败即报错：缺少 file/path/paths、路径不存在、XML 无法解析或没有 program 分区时均拒绝，不再静默返回空列表
- 欧加整包刷写前的解锁判定改为失败即拒绝：`getvar unlocked` 执行失败、返回空值或返回未知状态都不再放行，只有明确的 `unlocked: yes` 才允许继续，不再只拦截显式的 `unlocked: no`
- 欧加自动救砖只在刷写真正结束时上报一次结果，原先在任务入队后就回报成功，页面会在第一个分区写入前显示完成

#### 刷写链路

- root 探测顺序调整为 id、su、adb root；adbd 已 root 时直接放行，adb root 仅在 restarting adbd 时等待 2 秒，随后回读 id 确认，返回 0 不再视为成功
- shell 命令构建以 command -v su 判断是否包裹 su，兼容无 su 的 userdebug 与模拟器环境
- 分区读取与 GPT 备份在无 root 时于任务创建前同步失败，不再先返回成功后异步报错
- GPT 备份新增头部签名、头部校验和与分区条目校验和三重校验，校验失败时删除主备产物并终止任务，避免无 GPT 设备产生假成功
- root 身份判定由 uid=0(root) 放宽为 uid=0，与后续命令的 root 前缀判断保持一致
- EDL 槽位写入在单个 LUN 写入中断时保留回滚路径：写入异常不再直接逃逸，事务计划按保守结果拿到回滚依据，避免出现 GPT 已改、槽位未切换且无回滚的中间态
- OFP 解包日志只显示所用 keyset 的名称，不再输出派生的 AES 密钥与 IV；日志同时进入界面日志面板与会话缓冲，原先等同把解密材料暴露在界面和自动化上下文里

#### 文件与传输

- /sdcard 目录执行 rm -rf 遇 Text file busy（EBUSY）时回退为 find -delete 加 rmdir，兼容只读挂载与 FUSE 的删除限制
- 目录列表的根路径统一补齐尾斜杠，修复 /sdcard 无斜杠时 find 停在符号链接本身的问题
- 目录列表的 stat 改为批量执行，519 条目录项由约 7.35 秒降至约 0.68 秒
- 文件传输页修复首屏目录不自动加载、缩略图并发请求导致文件创建超时的问题，未知 hash 与根路由回落主页，内联 SVG favicon 消除 404

#### MCP

- MCP 服务端版本改为从随包版本文件读取，安装包、MCP 与升级检查不再各自维护版本号
- 参数过滤器补齐 anyOf 必选分支校验，`edl_parse_xml` 的 file、path、paths 三个入口至少提供一个，空参数在进入桥接前被拒绝
- 统一命令行工具与 ADB shell 的卸载说明：`adb shell pm uninstall` 是受 ADB-UNINSTALL 确认词约束的写路径，普通 adb uninstall 仍由专用入口拒绝
- 参数过滤器补齐工具参数的必填项校验，缺少必填参数时在进入桥接前拒绝，并返回明确的参数名
- 增加数值上下限、字符串长度与数组项数校验，覆盖开区间边界与空数组
- 嵌套对象的必填字段改为大小写不敏感匹配，与顶层参数规范化保持一致
- 保留未知参数剔除、类型、枚举、常量、格式表达式、数组元素校验与脱敏错误返回，修正版本与校验缺口
- 对全部注册工具的参数定义做必填项一致性校验，避免声明必填但未声明对应属性
- MCP 调用异常继续以结果层错误返回，文案经脱敏处理，不包含本机绝对路径

#### 命令行与启动

- 命令行启动由 UI 线程同步调用改为后台任务，点击标题栏终端入口不再阻塞界面
- 保留随包 CMD.bat 白名单与固定工作目录，不开放任意命令或路径
- 首页改为按需加载，首屏只解析应用壳层，当前路由脚本随后加载
- 未访问页面不加载对应脚本，降低首屏解析量与常驻内存
- 保留工具栏探测后台执行、WebView2 环境预热与按资源指纹清理缓存，减少重复启动开销

### 变更

#### 欧加线刷

- 页面重排为「选择刷写包、核对刷写分区、设置并开始」单列流程
- 全量包与售后包改为带说明的选择卡，云提取与本地镜像并列，提取方案收为下拉框
- 分区表空态提供「选择镜像文件夹 / 售后散包」入口，日志与进度合并到底部单一条
- 常规、强力、仅 FBD、A/B 通刷改为互斥单选，A/B 新增目标活动槽位选择，界面明确强力与仅 FBD 的写入槽位
- 新增「维护与修复」区，集中提供修复 FastbootD、ARB 熔断检测与 Super 真死修复入口，入口跳转至对应工具页，不嵌入刷写表单
- 槽位策略独立：常规保持当前槽，强力固定写 A 槽，仅 FBD 写当前槽对侧，A/B 使用显式目标槽
- 解包与云提取完成后按返回的镜像目录自动加载分区表

#### 全局布局

- 统一页面间距：卡片内边距为 16px，页头下边距为 16px，页面卡片栈与两栏网格为 12px
- 卡片增加最小宽度约束，主内容区限制横向溢出，欧加工具双栏在容器不足时自动堆叠
- 日志面板改为自适应高度：空态保留最小可读区域，内容超出后在面板内滚动
- 可视刷写页改为分区表全宽主区，回读与导出、刷写选项、使用说明改为三列辅助区
- 基本刷入页改为顶部对齐，避免空分区卡被拉高；可视刷写根容器与 AVB 工具容器宽度对齐其他页面
- 主页连接工具改为扁平容器，减少嵌套卡片与阴影叠加
- ROM 专区将分区直出移至右侧辅助列并改为单列字段，下载链接卡填满左栏
- AVB 工具将签名表单重排为左右两列，移除单独半行输出目录与底部大面积留白
- 备份助手、Payload、MCP Agent 的辅助侧栏补充底部说明块，分别说明备份规则、提取边界与接入步骤
- 关于页作者卡由居中竖排改为横向排列，头像、姓名、角色与简介单行呈现
- 降级助手将进度条并入日志标题行，删除底部独立进度卡
- 修正应用管理、模块专区、欧加工具、脱机修补、文件传输等页的窄列工具栏溢出与标签空格
- 统一「Agent 接入」「欧加 EDL」「通用 EDL」「AVB 工具」「ROM 专区」等导航文案
- 输入框与相邻操作按钮统一为 36px 控件高度，禁止按钮被长占位文本压缩，修复通用 EDL、欧加 EDL、欧加工具、断点续传等页面中 32px 按钮相对 36px 输入框的垂直漂移
- 主页无线调试与 Payload 包源、输出目录改为标签独立成行，输入框与按钮同轴对齐
- 基本刷入、可视刷写的底部操作栏按主操作、次操作、危险操作与停止分组，移除等宽拉伸与孤立分隔条
- 欧加工具改为等高卡片，主操作统一贴底，批处理编辑行的添加、槽位、输出目录与浏览按钮按同一基线排列

#### 开源公告

- 顶部公告增加关闭按钮，关闭状态按当前公告文本与链接的指纹写入本地存储，同一公告刷新后保持隐藏，内容变化后重新展示

#### 发布

- 安装包定义同步更新到 3.3.1，安装程序名称、文件版本与产品版本随版本号一并变更，避免装出来的包仍是上一版标识
- 安装包在构建机上直接编译产出：`dist/installer/VioletToolBox-3.3.1-x64-Setup.exe`

#### 仓库治理

- 发布门禁脚本纳入版本库：`scripts/export-public.sh` 负责导出公开库树，`scripts/check-i18n-keys.mjs` 校验字典键覆盖
- 删除已失效的 `src/App.config`，DPI 缩放由 WPF 自身处理，该配置无任何引用
- 新增 `docs/ROADMAP.md`，记录尚未完成的界面语言迁移与功能缺口

## 3.3.0（2026-12-11）

对照上游 `Smart-Paocai/VioletToolBox`（main `3ad0c31`，Release v3.7.0）的 215 项差异矩阵，本轮补齐缺失与部分覆盖项。受资源与真机条件限制未做的项目列在文末「边界」，不并入完成度。

### ROM 与刷机资源

- 售后包品牌集合放开魅族；catalog / versions / downloadLink 三个入口统一走 `RomBrandPolicy`，未知品牌在请求发出前拒绝
- ROM 页补充 DNS 手动修复提示，不做提权改写

### EDL 与可视刷写

- `misc` 受控例外：新增 `MiscImageBuilder`，只生成 `boot-recovery` / `boot-fastboot` 两条固定命令的 2048 字节 `bootloader_message`；`edl.rebootToRecovery` / `edl.rebootToFastbootd` 走 `MISC-REBOOT` 确认，写前 dd 备份并校验大小、推送后校验 2048 字节、写入回读逐字节比对、任一步失败自动回滚，回滚后同样回读确认
- 通用 `edl.flashSelected` 与 TWRP 用户镜像写 `misc` 仍被拒绝，受控例外不改变原有分区写闸
- 会话日志导出 `edl.exportLogs`：界面日志与 EDL 通信日志打包为本地 zip，不联网
- 可视刷写在 ADB 模式读物理 GPT、校验主备头与条目 CRC，Fastboot 模式按 `getvar all` 读容量；回读文件名按 `LUN{lun}_{partition}` 生成

### 欧加线刷

- fastboot 刷写改为按设备真实分区表：统一先进入 FastbootD（售后 FB 模式保持 bootloader），用 `getvar all` 建表并按当前槽位解析目标分区，目标不存在直接终止
- Qualcomm 双槽 `modem.img` 不再整包写 `modem`，主流程后切回 bootloader 按字节对半写 `modem_a` / `modem_b`
- 写前清理 COW 快照分区，按镜像大小升序刷写，固定延时改为 120 秒轮询确认；`current-slot` 非 a/b 直接拒绝
- FBD 修复（`OUGA-FBD-FIX`）、全自动救砖（`OUGA-BRICK`）、ARB 只读检测、散包 Super 合并、OFP/OPS 解包与分段 Super 合并、flash.bat 生成入口

### 脱机修补与 ROOT

- 新增「ROOT 修补」页：`patch.schemes`、`patch.planOffline`、`patch.offlineRun`、`patch.flashPatchedImage`、`patch.autoRootProbe`、`patch.autoRootRun` 与 `root.detectManager` 全部接通；修补镜像写入仅限 `boot` / `init_boot` 且需 `FLASH-BOOT`，一加全自动 ROOT 需 `AUTOROOT`
- 方案覆盖 Magisk Alpha、KernelSU / SukiSU / ReSukiSU LKM、APatch、FolkPatch；LKM 按 KMI 选模块，缺资源时方案直接标为不可执行
- 模块安装按已装 Root 管理器分派；隐藏环境支持 `selinux_hide` 与 `.feature_config` 处理

### AVB

- 移植纯 C# `NativeAvbRebuilder`，支持非链式 / 链式 / AOSP 三模式重签与 vbmeta 分析，不依赖 `avbtool`
- `avb_analyze` 只读进 MCP；`avb.sign` 仅前端入口，需 `AVB-SIGN`、后端二次校验、`GuardAvbLocalRewrite` 白名单（vbmeta / vbmeta_system / boot / init_boot）、写前备份与写后回读
- 引擎层对 vbmeta auth block 做 PKCS#1 v1.5 验签（哈希跟随算法，SHA-256 / SHA-512），签名写错不再显示通过；未做验签的路径日志改为「镜像结构检查完成」
- AOSP 测试私钥只放在 `tests/fixtures/avb`，发布包不含任何私钥；安装包脚本对 `*.pem` / `*.pk8` / `*.key` 与 `PRIVATE KEY` 标记直接失败

### 传输 / 应用 / 投屏 / Payload

- `fs.create` 收窄为只挡只读系统分区（含 `/bootloader`），`/data/adb` 等可写目录放开；`fs.delete` 保持严格受保护路径表
- `fs.create` / `fs.delete` 统一进入 `DeviceOperationGate`，15 秒获取超时明确报「有其它设备操作在进行」；删除前探测存在与类型，删除后回读确认，`stat -c` 不受支持时回退 `ls -ld`
- 停止投屏先走 `mirror.stop`，失败再回落到 taskkill
- Payload 解析与提取、魅族固件 302 解析、Zip 条目路径守卫、多设备列表与备份路径校验

### 界面

- 中英切换基础设施随包（类型化字典、`t()`、localStorage 持久化）；标题栏提供语言按钮，切换即时生效
- 全部页面与壳层组件的中文文案迁入字典，纯函数模块（路径与名称校验、修补方案提示、完成回执超时提示）改走同一套翻译，切语言后提示文字同步更新
- 新增「ROOT 修补」「AVB工具」「欧加工具」入口；主页补充无线调试、槽位切换与 misc 补丁重启

### 质量

- 后端 Release 构建 0 警告 0 错误，单元测试 1310 通过；前端 lint 与 tsc 0 问题、测试 66 通过、构建成功，界面中文残留 0 行
- 修正 super 分段镜像合并始终报「simg2img.exe 不存在」的定位错误：改为先按可执行文件所在目录查找，Tools 目录仅作旧布局回落
- 新增结构性契约测试：`WebUIWindow` 分发器里的每条桥接路由必须能在 `frontend/src` 找到调用方，后端做完前端没接线会直接测试失败
- MCP 桥接工具 94 个；破坏性入口不进 MCP

### 边界

- 真机未验：PE 执行（kptools / ksud / avbtool）、fastboot 刷写、ko 加载、root 授权、`misc` 写入后的实际引导效果、AVB 产物被 bootloader 接受，均需按发布验收清单在真机逐项验收
- 未提供：GKI 制作（缺 `magiskboot.exe`）、云端编程器目录（仅本地文件或内置 loader）、ROOT 根目录浏览、DNS 提权改写
- EDL 所需的高通工具（`fh_loader`、`QSaharaServer`、`NDM`、`Neko`）不再随仓库与安装包分发，缺失时 EDL 入口给出放置路径与自备说明；发布阶段断言产物内不含这些文件
- 与上游有意不同的三处欧加行为：AB 通刷仍双槽写入且不自动 `set_active`；不强制写 `tmp/my_company.img`、`tmp/my_preload.img`；强力线刷按当前槽位写而不是固定 A 槽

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
