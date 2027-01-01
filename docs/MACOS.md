# MacOS 支持方案

面向 Apple Silicon 的原生版本，除明确列出的 Windows 专属系统入口外与 Windows 端功能一致；本文记录架构、阶段与风险，实施进度同步更新

## 现状

- 4.1.0 及之前仅支持 Windows：WPF 宿主、WebView2 渲染 React 界面、Inno Setup 打包
- 业务层与消息桥已抽到 `VioletToolBox.Core`（`net10.0`，不引用 WPF 或 Win32），宿主持有 `src/WebUIWindow.xaml.cs` 627 行与 `src/WebUIWindow.Security.cs` 89 行，只做窗口、WebView2、原生对话框与消息转发
- 路由、设备方法与长任务流程集中在 `src/Bridge/`，编译进 `VioletToolBox.Core`
- 宿主与业务层之间只通过 `IWebUIHost` 通信：窗口状态、文件与文件夹对话框、向页面推送 JSON、UI 线程调度
- 界面主体为 React，宿主职责集中在窗口、WebView 消息桥与设备探测
- MacOS 宿主 `src/VioletToolBox.Desktop` 已可交叉编译并发布为 osx-arm64 产物：Avalonia 12.1 窗口、`Avalonia.Controls.WebView`（Windows 走 WebView2，MacOS 走 WKWebView）、原生文件对话框、`--page` 与 `--mcp-stdio` 启动参数与 WPF 壳一致
- 平台差异集中在 `VioletToolBox.Core/Platform`：`PlatformInfo` 判断系统与可执行文件后缀，`ToolResolver` 按固定顺序（应用目录、用户工具目录、供给器缓存）解析 adb、fastboot、scrcpy、kptools、ksud、magiskboot，缺失时返回带位置清单、修复指引与可下载标记的中文原因；`ToolchainProvisioner` 负责 darwin 产物的下载、校验、解压、执行位恢复与缓存复用，桥接路由 `tool.install` 与 MCP 工具 `tool_install` 把下载能力接到界面和外部调用，支持进度事件与取消；自建二进制放在用户级目录 `<用户本地数据目录>/VioletToolBox/toolchain/local`
- 非 Windows 的 EDL 走自建传输层 `VioletToolBox.Core/Firehose`：libusb P/Invoke 枚举并打开 9008 端口，Sahara 完成握手与编程器下发，Firehose 按 XML 命令读写擦，回读使用 `<read>` 命令；原生传输会话在多次桥接调用之间共享；`EdlService` 内的守卫、确认词与分区白名单不做改动，只在传输最后一公里分流
- 宿主页面与桥接：前端在模块加载时完成桥接安装，WKWebView 在文档开始阶段即可发出首批请求；主窗口在导航起始阶段记录可信文档地址并用于首屏消息来源校验；`Info.plist.template` 包含本地回环 HTTP 所需的 App Transport Security 例外；回环静态服务器优先使用固定端口段，保证主题、语言与公告状态跨启动保留
- 宿主页面 origin 对齐：WPF 用 WebView2 虚拟主机，Avalonia 用进程内回环静态服务器，两者都不接受任意远端 origin，取舍见 [HOST-PARITY.md](HOST-PARITY.md)

## 目标

- 交付 Apple Silicon 原生 `.app`，首版不签名，用户右键打开运行
- 功能对等：ADB、Fastboot、TWRP、可视刷写、EDL、欧加线刷、ROOT 修补、AVB、Payload、ROM、Super 修复、投屏、MCP
- Windows 与 MacOS 共用同一套业务代码与 React 界面，避免双份维护

## 架构

| 层 | 项目 | 职责 |
|---|---|---|
| 业务层 | `VioletToolBox.Core` | 设备操作、刷写、解包、校验、消息桥、MCP 工具，`net10.0` |
| 宿主抽象 | `IWebUIHost` | 消息推送、UI 线程调度、窗口状态、文件与文件夹对话框 |
| 宿主实现 | `VioletToolBox.Desktop` | Avalonia 壳，Windows 用 WebView2、MacOS 用 WKWebView |
| 平台层 | `VioletToolBox.Core/Platform` | 系统判定、可执行文件后缀、应用根目录、按用户数据目录、进程启动参数 |
| 工具层 | `ToolResolver` | 按逻辑名解析随包二进制，缺失时给出明确错误而非静默失败 |
| EDL 传输 | `VioletToolBox.Core/Firehose` | libusb、Sahara 与 Firehose 协议，非 Windows 平台替换 `fh_loader` 与 `QSaharaServer` |

`WebUIBridge` 构造时接收 `IWebUIHost`，运行期不再持有窗口或 WebView2 引用。宿主实现 `IWebUIHost` 的四个入口组：`PostJson`、`TryInvokeOnUiThread`、`Minimize` / `ToggleMaximize` / `CloseWindow`、`PickOpenFile` / `PickOpenFiles` / `PickFolder` / `PickSaveFile`。WPF 壳的对话框用 `Microsoft.Win32` 与 WinForms，Avalonia 壳换成平台原生对话框，业务代码不用改动

## 能力矩阵

组件的产物、许可与接入方式见 [MACOS-TOOLCHAIN.md](MACOS-TOOLCHAIN.md)

| 能力 | Windows 实现 | MacOS 方案 | 状态 |
|---|---|---|---|
| ADB / Fastboot | platform-tools | 官方 darwin 版 platform-tools，运行时下载（SDK 许可不授予再分发权） | 供给器与下载入口完成：HTTPS 下载、校验、原子落盘、缓存复用、执行位恢复，界面与 MCP 可触发 |
| 投屏 | scrcpy.exe | 官方 MacOS 版 scrcpy v5.2，运行时下载，校验官方 SHA256SUMS | 供给器与下载入口完成；动态库依赖链需在 MacOS 主机确认 |
| EDL | `fh_loader.exe`、`QSaharaServer.exe` | 自建 Sahara 与 Firehose 传输（libusb，LGPL-2.1），libusb 枚举端口并返回 `USB` 标识 | 传输层、协议节点、`<read>` 命令、共享会话与端口检测完成；编译与自动化测试通过 |
| 欧加线刷 | 复用 EDL 传输 | 同上 | 签名摘要链、`<patch>` 设备补丁下发、`setbootablestoragedrive` 与原生会话复用完成；本地 GPT 补丁条目按 qfil 语义跳过并记录日志 |
| ROOT 修补 | kptools、ksud、magiskboot | ksud 用官方 aarch64 产物运行时下载（GPL 义务）；kptools 与 magiskboot 上游无 MacOS 产物，由 `scripts/macos/build-roottools.sh` 从固定标签源码自建并装入用户工具目录 | ksud 供给与下载入口完成；kptools 与 magiskboot 由用户工具目录解析，缺失时给出自建指引与目录路径，不伪造产物 |
| AVB | 原生 .NET 实现 | 无需替换 | 已跨平台 |
| Payload / Super | 纯 C#、`simg2img.exe`、`lpmake.exe` | 纯 C# 托管 sparse 展开、LP metadata 生成与 Super 合并；分段镜像合并同样走托管实现 | 已完成，编译与自动化测试通过 |
| 下载专区 | aria2c、NDM、Neko | 内置 .NET 下载引擎，支持暂停、续传、SHA-256 校验与大小上限；NDM 与 Neko 启动器仅在 Windows 显示 | 已完成，编译与自动化测试通过 |
| 打包 | Inno Setup | `.app` + ad-hoc 签名 + DMG，脚本见 `scripts/macos/`；`Info.plist` 含本地回环 ATS 例外 | 脚本就绪；Developer ID 签名与公证参数已接，缺证书 |

## 阶段

1. P0 业务层跨平台化：抽出 `VioletToolBox.Core`，确认在非 Windows 环境零警告编译（已完成）
2. P1 宿主拆分：定义 `IWebUIHost`，把 154 条路由与设备方法从 `WebUIWindow` 迁到 `WebUIBridge`（已完成）
3. P2 Avalonia 壳：窗口、WebView、消息桥、文件对话框，先跑通只读能力（已完成，编译与发布级）
4. P3 平台工具层：按逻辑名解析二进制、去掉 Windows 字面量、缺失时报明确原因（已完成）
5. P4 设备能力补齐：Sahara 与 Firehose 原生传输、`<read>` 命令、libusb 端口枚举与共享会话（已完成编译与自动化测试）；协议节点补齐见 [EDL-PROTOCOL.md](EDL-PROTOCOL.md)
6. P5 打包发布：`.app` 结构、应用图标、ad-hoc 签名、DMG、CI MacOS 任务与六步门禁（已完成）；Developer ID 签名与公证留待证书到位
7. P6 能力收口：运行时工具供给与下载入口、缺失原因全链路、用户工具目录、kptools 与 magiskboot 自建脚本、跨平台修补与 GKI、宿主等价、内置下载器与托管 Super 合并（已完成编译与自动化测试）

## 风险

- 当前云主机为 Linux，验证范围限于交叉编译、静态校验与自动化测试；USB 设备访问的 entitlement 细则需在签名阶段确认
- ksud（GPL-3.0）运行时下载需附许可文本与源码获取方式；kptools（GPL-2.0）与 magiskboot（GPL-3.0）上游没有 MacOS 产物，用 `scripts/macos/build-roottools.sh` 从源码自建到用户工具目录，再次分发须履行对应 GPL 义务，程序按缺失原因报错
- platform-tools 受 SDK 许可限制不能随包，只能首次使用时下载；离线环境下依赖本地缓存，缓存为空时明确报错
- 未签名应用受 Gatekeeper 拦截，ad-hoc 签名只满足本机执行；Developer ID 签名与公证参数已就位，缺证书，签发前无法生成可分发 DMG

## 进度

- 2026-12-26：新增 `src/VioletToolBox.Core`，业务层 130 余文件在 `net10.0` 与 `osx-arm64` 下均 0 警告 0 错误
- 2026-12-26：P1 完成。桥接层 `WebUIBridge` 与 MCP 宿主迁入 `VioletToolBox.Core`，宿主通过 `IWebUIHost` 接入；`McpHost` 改为接收 `WebUIBridge`，崩溃日志与免责声明记录同时下沉到 `VioletToolBox.Core.Host`，Agent Skill 的内嵌资源改由 Core 承载
- 2026-12-26：宿主瘦身。`WebUIWindow.xaml.cs` 由 1937 行降到 627 行，`WebUIWindow.Security.cs` 由 107 行降到 89 行，窗口只剩窗口装饰、WebView2 初始化、信任边界与 `IWebUIHost` 实现
- 2026-12-26：交叉编译门禁。WPF 宿主在 `-p:EnableWindowsTargeting=true` 下于 Linux 编译通过，0 警告 0 错误；后端 1468 项测试全部通过
- 2026-12-26：打包与门禁骨架。`scripts/macos/package-macos.sh` 从发布目录组装 `.app`、ad-hoc 签名并生成 DMG，非 MacOS 主机可 `--dry-run` 校验产物结构；`scripts/verify-macos.sh` 串起 Core 双 RID 构建、测试与宿主交叉编译，CI 增加 `macos-14` 任务
- 2026-12-26：P2 完成。新增 `src/VioletToolBox.Desktop`（Avalonia 12.1.6、`Avalonia.Controls.WebView` 12.1.2，均为 MIT），`MainWindow` 实现 `IWebUIHost` 全部成员，`HeadlessWebHost` 支撑 `--mcp-stdio`；信任边界保留 `about:blank`、`WebRoot` 内 `file:`、`https://app.violet` 白名单与新窗口 scheme 拦截；三个 RID 交叉编译 0 警告 0 错误
- 2026-12-26：P3 完成。新增 `PlatformInfo`、`ToolResolver`、`ProcessLaunchSpec`，桥接层 15 处与业务层 3 处 Windows 字面量改为按平台解析；`cmd.exec` allowlist 在无后缀平台按基名比较，`explorer` 与 `taskkill` 快捷路径仅 Windows 生效
- 2026-12-26：P4 完成。新增 `Firehose`：libusb 传输、Sahara 握手与编程器下发、Firehose 的 configure、program、erase、read、power reset、format、verify ping、sha256init；`EdlService` 在非 Windows 分支切到原生传输，oplus 签名摘要与 `<patch>` 节点显式报「当前平台暂不支持」
- 2026-12-26：交付整备。Avalonia 壳加入解决方案并从 WPF 宿主 glob 排除，非 Windows 发布不带 PE 工具目录；门禁扩到六步（Core 双 RID、测试 1519 项、WPF 完整构建、Desktop 发布 osx-arm64、bundle dry-run）
- 2026-12-26：宿主线程修正。桥接调用改到线程池执行，文件对话框在 UI 线程启动、在调用线程等待结果，避免原生选择器与 UI 线程互等；窗口最小化、最大化、关闭各自完成线程切换；回包统一走 `IWebUIHost.PostJson`，信任边界的 origin 校验仍在消息入站时完成
- 2026-12-26：bundle 交付面。应用图标 `assets/logo2.icns` 与显示名 `紫罗兰工具箱` 写入 bundle，`Contents/Frameworks` 随包携带 libusb 1.0.30 arm64 动态库，`Contents/Resources/licenses` 附 LGPL 与项目许可文本；发布改为自包含模式，产物约 133 MB，接收方无需预装 .NET
- 2026-12-26：工具链定档。逐项核对 MacOS 产物与许可，结论见 [MACOS-TOOLCHAIN.md](MACOS-TOOLCHAIN.md)：platform-tools 改为运行时下载，aria2 与 NDM/Neko 由内置下载器替代，kptools 与 ksud 可随包
- 2026-12-26：运行时供给。新增 `ToolchainProvisioner`：仅 HTTPS、逐跳校验重定向（只放行 GitHub release CDN）、SHA-256 比对、zip 与 tar.gz 解压、非 Windows 恢复执行位、原子发布与失败回滚、缓存命中直返、离线中文错误；kptools 与 magiskboot 无上游 MacOS 产物时明确报缺失原因
- 2026-12-26：缺失原因全链路。桥接新增 `tool.statuses` 路由与 MCP 工具 `tool_statuses`，返回工具名、可用性、解析路径、缺失原因、修复指引与可下载标记；投屏、基础刷写、修复、备份、Android、应用管理页改用状态目录，缺工具时展示后端原因而不是泛化失败
- 2026-12-26：跨平台修补。`PatchResourceResolver` 按平台拼接工具名并校验执行位；GKI 打包改为 `GkiBuildRunner` 直接驱动 magiskboot，不再经 `cmd.exe` 与批处理，旧批处理脚本从仓库与产物移除
- 2026-12-26：宿主等价。Avalonia 宿主改用进程内回环静态服务器承载页面，origin 由 opaque 变为稳定源；补齐文件、编辑、视图、帮助菜单与主修饰键加速键，缩放经 CSS 注入实现；对照见 [HOST-PARITY.md](HOST-PARITY.md)
- 2026-12-26：协议补齐。新增 setbootablestoragedrive、`<patch>` 与 `<sig>` 节点、ufs_gpt.xml 构造解析、sparse 解包、Sahara 内存编解码、special_rw_mode 校验、签名摘要链离线校验与二段确认；端点、超时与 ZLP 时序参数化，协议细节见 [EDL-PROTOCOL.md](EDL-PROTOCOL.md)
- 2026-12-26：签名与 CI。`package-macos.sh` 增加 `--sign-identity` 与 `--notarize`，附 entitlements，身份或凭据缺失时前置失败不降级；CI 的 macos 任务补 WPF 交叉编译与文档链接检查，另加打标签才运行的签名公证任务
- 2026-12-31：运行时下载入口接到界面与 MCP。新增桥接路由 `tool.install`、`tool.installCancel` 与 MCP 工具 `tool_install`、`tool_install_cancel`，由 `ToolInstallPolicy` 拒绝未知名称、Windows、已可用与无 MacOS 产物的工具，下载带 `toolInstall.progress` 进度事件并复用长任务取消；前端 `ToolInstallNotice` 在投屏、基础刷写、修复、备份、Android、应用管理页提供「下载并安装」、进度条与取消，完成后刷新工具状态，三语词典同步
- 2026-12-31：用户工具目录。`ToolResolver` 在应用目录之后、供给器缓存之前新增 `ToolchainPaths.LocalToolsDirectory`（`<用户本地数据目录>/VioletToolBox/toolchain/local`）候选，`ToolStatus.Source` 标明「用户工具目录」，缺失原因与 `MissingToolHint` 附带该目录绝对路径
- 2026-12-31：自建脚本。新增 `scripts/macos/build-roottools.sh`，在 Apple Silicon 上按固定标签（KernelPatch `0.9.0`、Magisk `v31.1`）构建 kptools 与 magiskboot，安装到用户工具目录并打印 SHA-256 与 GPL 义务；支持 `--only`、`--work-dir`、`--jobs`、`--force`、`--dry-run` 与镜像前缀，本环境只做语法、参数校验与 dry-run 输出检查
- 2026-12-31：vendor 盘点与 `.exe` 审计。`vendor/` 62 个已跟踪文件按 Windows PE 与脚本、跨平台数据、MacOS 专用分类写入 [MACOS-TOOLCHAIN.md](MACOS-TOOLCHAIN.md)；`osx-arm64` 发布目录确认不含 PE 工具目录与 `.exe` 脚本；`cmd.exec` 白名单接受 `ToolResolver` 解析出的 adb、fastboot 路径，`explorer` 在 MacOS 映射到 `/usr/bin/open`；仅 Windows 可用的控制台、设备管理器、网络修复入口在非 Windows 直接拒绝，`tool.statuses` 返回宿主平台并让标题栏隐藏 Windows 专属按钮

- 2027-01-01：发布前缺陷收口。修复免责声明窗口同意后不显示主窗口的问题；补齐本地回环页面的 ATS 例外、前端自安装桥接层与首屏消息来源校验；回环端口改为稳定端口段；标题栏与前端入口按宿主平台显示；MCP 配置示例区分平台；原生 EDL 补齐 libusb 端口枚举、`USB` 端口标识、`<read>` 回读命令与跨调用共享会话，按真实 Sahara 双向传输流程重写镜像下发并修正 Firehose 应答累积解析、超时与流式读写，按真实欧加 patchN.xml 字段下发 DISK 补丁；MacOS 下载引擎与自动线刷下载切换到内置 .NET 实现；分段 super 与欧加散包合并切换到托管引擎；Windows 下载暂停保留半成品与控制文件；`docs/MACOS.md`、`docs/MACOS-TOOLCHAIN.md` 与 `scripts/macos/README.md` 同步为实际实现

## 校验

- `dotnet build src/VioletToolBox.Core/VioletToolBox.Core.csproj -c Release` 与加 `-r osx-arm64` 均为 0 警告 0 错误
- `dotnet test tests/VioletToolBox.Tests -c Release` 1807 项通过
- `dotnet build src/VioletToolBox.csproj -c Debug -p:EnableWindowsTargeting=true` 编译通过
- `dotnet publish src/VioletToolBox.Desktop -c Release -r osx-arm64` 产物为 Mach-O arm64 可执行文件，`scripts/macos/package-macos.sh --dry-run` 可从该产物组装出完整 bundle
- `cd frontend && npm test -- --run` 73 项通过，`npm run lint`、`npm run check:i18n`、`npm run build` 通过
- `bash scripts/verify-macos.sh` 一步跑完以上六项
- `osx-arm64` 发布目录不含 `platform-tools`、`exe`、`KernelPatch`、`LKM_Patch`、`Tools`、`runtime` 与任何 `.exe`、`.bat`、`.com`、`.vbs` 文件；`scripts/macos/build-roottools.sh` 只通过 `bash -n`、参数校验与 `--dry-run` 检查，未在 MacOS 主机执行
- 当前 Linux 环境验证范围限于交叉编译、静态校验、自动化测试与 bundle dry-run；运行期渲染、USB 设备访问与 Gatekeeper 放行不在验证范围内；签名与公证需证书，CI 的 MacOS 任务需在 GitHub 上实际触发