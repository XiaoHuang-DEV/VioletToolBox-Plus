# 4.2.0 更新说明

新增 MacOS 原生版本，完善工具状态查询、GKI 制作与错误提示；Windows 版安装包与校验文件为 `VioletToolBox-4.2.0-x64-Setup.exe` 与 `SHA256SUMS.txt`，MacOS 版为 `VioletToolBox-4.2.0-arm64.dmg`

## Windows

### 新增

- 工具状态查询：界面与 MCP 工具 `tool_statuses` 可查询 adb、fastboot、scrcpy、kptools、ksud、magiskboot 的可用性、路径、来源、缺失原因与修复指引
- 用户工具目录：将自建的 kptools、magiskboot 等可执行文件放入 `%LOCALAPPDATA%\VioletToolBox\toolchain\local` 后会被识别，工具状态中标明来源，缺失提示附该目录路径
- 设备选择：主页「已连接设备」列表可选中 Fastboot 设备，连接多台 Fastboot 设备时按所选序列号执行 Fastboot 操作，MCP 工具 `device_select` 增加 `transport` 参数，可分别选择 ADB 或 Fastboot 设备
- 欧加线刷快捷云提取：支持直链全量包与本地 Payload，云端全量包改为按需读取所选分区，不再下载整包，提取过程中可在卡片内停止

### 改进

- 投屏、基本刷入、脱机修补、备份助手、安卓通用、应用管理页按工具状态判断可用性，工具缺失时显示具体缺失原因与修复指引，替代原先的通用失败提示
- ROOT 修补页的 GKI 制作改由程序直接调用 magiskboot 完成解包、DTB 修补、内核解压、initramfs 标记与重打包，缺少 magiskboot 时给出缺失原因与自建方式
- 工具状态与设备列表查询增加短时缓存，切换页面与刷新设备列表响应更快
- MCP 文档与 Agent Skill 参考文档同步补充新增工具与设备选择说明

### 修复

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

### 移除

- 移除随包批处理脚本 `GKIPatch.bat`

## MacOS

### 新增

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
