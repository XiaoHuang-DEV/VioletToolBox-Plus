# MacOS 工具链决策

面向 Apple Silicon，记录每个第三方组件的 MacOS 产物、许可与接入方式；结论来自官方仓库、官方文档与许可证原文，二手资料另行标注。配套方案见 [MACOS.md](MACOS.md)

## 决策表

| 组件 | darwin-arm64 官方产物 | 许可 | 接入方式 |
|---|---|---|---|
| platform-tools（adb、fastboot） | 有，官方 darwin 通用二进制 | Android SDK License Agreement | 运行时从官方直链下载，不随包；界面与 MCP 入口 `tool.install` |
| scrcpy | 有，v5.2 release 含 aarch64 / x86_64 归档 | Apache-2.0 | 运行时下载，校验官方 SHA-256SUMS 摘要 |
| aria2c | 官方 release 无 MacOS 二进制 | GPL-2.0-or-later | 不随包；MacOS 使用内置 .NET 下载器，Windows 保留 aria2c |
| kptools | 无，上游 release 仅发布 Android 内核模块与 kpm 样本 | GPL-2.0-only | 供给器不代为下载；用 `scripts/macos/build-roottools.sh` 从源码自建，装入用户工具目录 |
| ksud | 有，v3.3.2 含 `aarch64-apple-darwin` 与 `x86_64-apple-darwin` 原始二进制 | GPL-3.0-only | 运行时下载，摘要由本项目基于 release 二进制自算 |
| magiskboot | 上游无 MacOS 产物 | GPL-3.0 | 不提供自动安装；用 `scripts/macos/build-roottools.sh` 从源码自建或等待官方发布 |
| EDL 传输 | 无现成工具，libusb 支持 Apple Silicon | libusb LGPL-2.1-or-later | 内嵌 libusb，自研 Sahara 与 Firehose |
| 未签名 `.app` | 不适用 | 不适用 | 仅本地运行，公开发行需签名与公证 |

## 关键依据

- platform-tools 官方 darwin 包为 Intel 与 Apple Silicon 通用二进制，`https://dl.google.com/android/repository/platform-tools-latest-darwin.zip`，来源 https://developer.android.com/tools/releases/platform-tools
- Android SDK 许可第 3.4 条禁止再分发、修改与衍生，未授予闭源再分发权，来源 https://developer.android.com/studio/terms ；因此 adb、fastboot 不随包
- scrcpy v5.2 官方资产包含 `scrcpy-macos-aarch64-v5.2.tar.gz` 与 `scrcpy-macos-x86_64-v5.2.tar.gz`，归档为单顶层目录，内含 `scrcpy`、`adb`、`scrcpy-server` 与 LICENSE；摘要取自官方 `SHA256SUMS.txt`，来源 https://github.com/Genymobile/scrcpy/releases ；许可 Apache-2.0，来源 https://raw.githubusercontent.com/Genymobile/scrcpy/master/LICENSE
- aria2 1.37.0 官方资产只有 Android、win32、win64 与源码包，来源 https://api.github.com/repos/aria2/aria2/releases/tags/release-1.37.0 ；Windows 侧的 NDM、Neko 同样没有 MacOS 产物，改用 .NET 内置下载器
- ksud v3.3.2 发布 `ksud-aarch64-apple-darwin`、`ksud-x86_64-apple-darwin` 原始 Mach-O 二进制，上游未提供校验和，目录中固定的 SHA-256 由本项目基于 release 二进制自行计算；源码仓库 https://github.com/tiann/KernelSU ，GPL-3.0-only
- kptools 上游 release 仅包含 Android `.ko` 内核模块与 `.kpm` 样本，没有 MacOS 主机端二进制；供给器不会登记或下载该产物，需要时从 https://github.com/bmax121/KernelPatch 源码自建，GPL-2.0-only
- KernelPatch 标签 `0.9.0` 的 `tools/` 目录带 Makefile，`make -C tools` 在本机构建出 `tools/kptools`，不依赖 Android NDK，上游构建说明见 https://github.com/bmax121/KernelPatch/blob/0.9.0/doc/zh-CN/build.md
- Magisk 标签 `v31.1` 起支持在 Linux 与 MacOS 主机原生构建 `magiskboot`；`native/src` 为 Rust 工作区，使用 nightly 特性与 `rust-src`，并需要克隆子模块，来源 https://github.com/topjohnwu/Magisk/releases/tag/v31.1 与仓库 `native/src/.cargo/config.toml`、`native/src/boot/build.rs`
- magiskboot 上游未发布 MacOS 产物，状态接口明确返回不可用原因，不从其他平台包顶替，也不提供自动安装
- libusb 为 LGPL-2.1-or-later，未修改源码时可与专有程序动态链接；Apple Silicon 上无内核扩展，打开 USB 设备不需要 root 或 udev 规则，来源 https://libusb.info/ 与 https://github.com/libusb/libusb
- MacOS 不自带 libusb，分发包自带一份：`vendor/macos/libusb-1.0.dylib` 取自 Homebrew 官方 arm64 瓶装包 libusb 1.0.30（`arm64_sonoma`，2026-05 构建），压缩包 sha256 `74fa9ed0291e2d3e7827a06ea836a57c96d8861a7079544d47be231f08eb4c02` 与 formula 元数据一致，文件为 Mach-O 64-bit arm64 动态库，许可文本随包为 `vendor/macos/libusb-COPYING.LGPL-2.1`
- 打包脚本把该 dylib 复制到 `Contents/Frameworks/libusb-1.0.dylib`，许可文本复制到 `Contents/Resources/licenses/`；运行时先查包内副本（可执行文件同目录、`Contents/Frameworks`），再回落到系统解析，两侧都缺时报「未加载到 libusb-1.0 运行库」并列出查找位置
- Gatekeeper 在 MacOS 12 及以上对下载的未签名应用直接拦截；ad-hoc 签名只满足本机执行，`xattr` 去隔离属性属于未文档化做法，公开发行必须走 Developer ID 签名与公证，来源 https://support.apple.com/guide/security/ 与 https://developer.apple.com/documentation/security/notarizing-macos-software-before-distribution

## 供给器行为

- 缓存根为 `<用户本地数据目录>/VioletToolBox/toolchain/<artifactId>`（MacOS 为 `~/Library/Application Support/VioletToolBox/toolchain/<artifactId>`）；命中缓存直接返回已校验产物，不重复联网
- 下载仅接受 HTTPS；临时文件落在 `<artifactId>.work`，校验通过后原子替换到安装目录；校验失败、解压失败、取消或网络异常都会清理半成品，不留半下载归档或半解压目录
- 归档支持 zip 与 tar.gz；解压后在非 Windows 上恢复可执行位；raw 二进制直接落盘并置执行位
- 离线或网络异常统一返回中文可读错误，原始异常保留在内部，不泄漏到界面
- HTTP 与文件系统操作经 Core 层接口抽象，单测以假实现离线覆盖缓存命中、校验失败、重定向拒绝、半成品清理、执行位与取消清理

## 运行时下载入口

- 桥接路由 `tool.install`（参数 `{ name }`）与 `tool.installCancel`；对应 MCP 工具 `tool_install`、`tool_install_cancel`；`tool_install` 同步等待安装完成，进度通过 `toolInstall.progress` 事件推送（`operationId`、`name`、`stage`、`downloadedBytes`、`totalBytes`、`percent`），已知总大小时按整 1% 节流，未知时按 1 MB 节流
- 判定集中在 `ToolInstallPolicy`：未登记名称、Windows 宿主（工具随安装包提供，不提供运行时下载）、已可用工具、上游无 MacOS 产物的 `kptools` 与 `magiskboot` 都直接拒绝并给出原因；只有可下载且当前缺失的 adb、fastboot、scrcpy、ksud 会进入 `EnsureAsync`
- 下载任务纳入既有长任务取消机制：同一时刻只允许一个安装任务，第二个请求被拒绝；`tool.installCancel` 触发取消后工作目录与半成品目录一并删除，调用方收到「已取消下载」；无活动任务时返回 `{ ok: false, cancelled: false }`
- adb、fastboot 的解析路径统一走 `ToolResolver.Resolve`，下载完成后立即生效，无需重启宿主
- 前端 `ToolInstallNotice` 组件读取 `tool.statuses`：缺失且可下载时显示「下载并安装」与进度条、可取消，成功后刷新状态；kptools、magiskboot 只展示原因与用户工具目录路径，不出现下载按钮
- `cmd.exec` 的白名单在非 Windows 上接受 `ToolResolver` 解析出的 adb、fastboot 可执行路径（位于缓存或用户工具目录），因此下载完成后设备命令可以直接经白名单运行

## 用户工具目录与自建二进制

- 用户级目录 `ToolchainPaths.LocalToolsDirectory` 为 `<用户本地数据目录>/VioletToolBox/toolchain/local`（MacOS 为 `~/Library/Application Support/VioletToolBox/toolchain/local`），与供给器缓存同级
- `ToolResolver.Resolve` 查找顺序固定为：应用目录候选（`platform-tools`、`KernelPatch`、`LKM_Patch`、`vendor/*`、应用根目录）→ 用户工具目录 → 供给器缓存 → 不支持平台判定 → 缺失原因；`ToolStatus.Source` 分别记为应用目录子目录名或「应用根目录」、「用户工具目录」、「运行时缓存」
- 自建二进制只放在用户工具目录，不改动已签名的 `.app` 包；缺失原因与修复指引都会附带该目录的绝对路径
- 单独放 kptools 到用户工具目录时，状态接口将其标为可用，`source` 为「用户工具目录」，不再要求从网络下载

## 自建 kptools 与 magiskboot

MacOS 上 kptools 与 magiskboot 没有上游二进制，使用仓库脚本 `scripts/macos/build-roottools.sh` 在 Apple Silicon 本机从固定标签源码构建并安装到用户工具目录

```bash
bash scripts/macos/build-roottools.sh --dry-run
bash scripts/macos/build-roottools.sh
```

- 固定标签：KernelPatch `0.9.0`、Magisk `v31.1`；升级标签时同步修改脚本常量与本文件
- 前置条件：MacOS 13+ Apple Silicon、Xcode Command Line Tools（`clang`、`make`）、`git`；构建 magiskboot 还需要 nightly Rust 与 `rust-src` 组件（`rustup toolchain install nightly && rustup component add rust-src --toolchain nightly`）
- 步骤：克隆 KernelPatch 后在 `tools/` 执行 `make`，产物 `tools/kptools`；克隆 Magisk 时带 `--recurse-submodules --shallow-submodules`，在 `native/src` 以 `--target aarch64-apple-darwin` 构建 `magiskboot`；两者都以 `install -m 0755` 装入 `~/Library/Application Support/VioletToolBox/toolchain/local`，并打印 `sha256` 与许可提示
- 参数：`--only kptools|magiskboot` 只构建单个工具，`--work-dir <dir>` 指定源码目录（默认 `${TMPDIR:-/tmp}/vtb-roottools`），`--jobs <n>` 指定并行数，`--force` 覆盖已存在产物，`--dry-run` 只打印计划不执行；未知参数与非法取值以退出码 2 或 1 拒绝
- 环境变量 `VTB_GITHUB_MIRROR` 可作为克隆地址前缀（例如 `https://ghfast.top/`），未设置时直连官方 GitHub
- 许可义务：kptools 为 KernelPatch 的 GPL-2.0-only 衍生，magiskboot 为 Magisk 的 GPL-3.0 衍生物；再次分发这两个二进制须同时提供或指明对应源码（本次克隆的固定标签即对应源码），脚本在安装后打印提示
- 脚本在 Linux 上只做了 `bash -n`、参数校验与 `--dry-run` 输出检查，未在 MacOS 上实际执行；Magisk 在 MacOS 宿主机上的 cargo 构建路径尚未在 MacOS 主机验证，首次运行若编译失败需按上游构建文档排查

## vendor 目录盘点

`vendor/` 共 62 个已跟踪文件，按用途分为三类

### Windows PE 与脚本（只服务 Windows 宿主，不进入 MacOS 包）

| 位置 | 内容 | 说明 |
|---|---|---|
| `vendor/KernelPatch/` | `kptools.exe`、`msys-2.0.dll`、`msys-z.dll` | Windows 版 kptools 与 MSYS 运行库，PE32+ x86-64 |
| `vendor/LKM_Patch/ksud.exe` | Windows 版 ksud | PE32+ x86-64 |
| `vendor/exe/` | `aria2c.exe`、`check.com`、`fix_usb3.bat` | 下载引擎与 USB 修复脚本，前两者为 PE，后者为批处理 |
| `vendor/platform-tools/` | `adb.exe`、`fastboot.exe`、`AdbWinApi.dll`、`AdbWinUsbApi.dll`、`ECHOC.exe`、`SDL2.dll`、`avcodec-61.dll`、`avformat-61.dll`、`avutil-59.dll`、`libusb-1.0.dll`、`libwinpthread-1.dll`、`make_f2fs.exe`、`make_f2fs_casefold.exe`、`mke2fs.exe`、`scrcpy.exe`、`swresample-5.dll`、`CMD.bat`、`open_a_terminal_here.bat`、`scrcpy-console.bat`、`scrcpy-noconsole.vbs` | 16 个 PE 与 4 个批处理或 VBS 脚本 |
| `vendor/runtime/` | `lpmake.exe`、`simg2img.exe` | super 合并工具，PE32+ x86-64 |
| `vendor/tools/lsusb.exe` | EDL 端口枚举 | PE32 x86 |

合计 25 个 PE 文件与 5 个 Windows 脚本

### 跨平台数据（宿主可读，非宿主可执行文件）

| 位置 | 内容 | 说明 |
|---|---|---|
| `vendor/LKM_Patch/KernelSU/`、`ReSukiSU/`、`SukiSU_Ultra/` | 23 个 `*_kernelsu.ko` | Android 设备内核模块，ARM aarch64 ELF，按 Android 版本与 KMI 分目录 |
| `vendor/KernelPatch/akpimg`、`fkpimg` | KernelPatch 内核镜像样本 | `KP1158` 头的数据文件，非可执行文件 |
| `vendor/platform-tools/` | `scrcpy-server`、`mke2fs.conf`、`icon.png`、`source.properties` | 推送到设备的 scrcpy 服务端归档、mke2fs 配置、图标与版本清单 |
| `vendor/runtime/aapt-arm-pie` | Android 32 位 ARM ELF | 推送到设备执行的 aapt，不是宿主机程序 |

合计 30 个数据文件；仅其中 `.ko` 与 `scrcpy-server`、`aapt-arm-pie` 是给 Android 设备的内容，MacOS 侧不直接执行

### MacOS 专用

| 位置 | 内容 | 许可 |
|---|---|---|
| `vendor/macos/libusb-1.0.dylib` | Mach-O 64-bit arm64 动态库（libusb 1.0.30 Homebrew arm64 瓶装） | LGPL-2.1-or-later |
| `vendor/macos/libusb-COPYING.LGPL-2.1` | 许可文本，随包复制到 `Contents/Resources/licenses/` | — |

### 非 Windows 发布包核对

- `src/VioletToolBox.Desktop/VioletToolBox.Desktop.csproj` 只含 `Version.json`、字体、Skill 文档与宿主页面，不引用 `vendor/` 下的 PE 目录；`vendor/macos/` 由 `scripts/macos/package-macos.sh` 单独复制进 bundle
- `osx-arm64` 发布目录实测不含 `platform-tools`、`exe`、`KernelPatch`、`LKM_Patch`、`Tools`、`runtime` 等目录，也没有任何 `.exe`、`.bat`、`.com`、`.vbs` 文件；目录中的 `.dll` 都是 .NET 托管程序集与运行时组件，没有 SDL2、avcodec、libusb-1.0.dll、AdbWinApi 等 Windows 原生动态库，`libusb-1.0.dylib` 由打包脚本从 `vendor/macos/` 单独复制进 bundle；`package-macos.sh` 另有一道守卫，发布目录里出现 `<bundle_name>.exe` 时直接报错退出
- 代码中的 `.exe` 字面量审计结论：
  - `WebUISafety` 的 `cmd.exec` 白名单在非 Windows 上按基名比较，`taskkill` 与 `explorer` 的快捷路径只在 Windows 生效；`explorer` 在 MacOS 映射到 `/usr/bin/open`，Linux 映射到 `/usr/bin/xdg-open`，沿用「仅允许打开一个已存在本地目录」的参数守卫
  - `ResolveAllowedExecutable` 在非 Windows 上额外接受 `ToolResolver` 为白名单工具解析出的精确路径（缓存或用户工具目录），保证下载后的 adb、fastboot 能经 `cmd.exec` 运行
  - `shell.openCmd`、`shell.openDeviceManager` 在非 Windows 直接返回「仅支持 Windows」；`rom.repairNetwork` 返回 `{ ok: false, error: "网络修复仅支持 Windows" }`；前端按宿主 `platform` 隐藏命令行控制台、设备管理器、网络修复入口、标题栏窗口控制按钮、下载专区的 NDM 与 Neko 启动器；MCP 配置示例按平台给出可执行文件路径
  - 下载页在 MacOS 使用内置 .NET 下载引擎，支持暂停、续传、SHA-256 校验与大小上限；欧加自动线刷的售后包下载在非 Windows 同样改走内置引擎；`aria2c` 仅在 Windows 使用
  - EDL 在非 Windows 使用 `UseNativeEdlTransport` 分支：端口检测通过 libusb 枚举 9008 设备并返回 `USB` 标识，不再依赖 `Tools/lsusb.exe`；Firehose 回读使用 `<read>` 命令，原生传输会话在多次桥接调用之间共享，并在复位、失败或退出时释放
  - super 分段合并与欧加散包合并：Windows 保留 `simg2img.exe` 与 `lpmake.exe` 流程，MacOS 使用纯托管 sparse 展开与 LP metadata 生成，不复制或依赖 Windows 可执行文件

## 当前环境未覆盖项

- scrcpy v5.2 归档内 ffmpeg、SDL2 动态库依赖链未在 MacOS 主机解包检查
- ksud v3.3.2 在 Apple Silicon 与 Intel MacOS 上的运行结果未验证；本地仅核实 Mach-O 二进制头与自算摘要
- USB 设备访问在签名应用中的 entitlement 细则待核实
- `scripts/macos/build-roottools.sh` 未在 MacOS 主机执行，Magisk v31.1 的 `magiskboot` 构建路径未验证
