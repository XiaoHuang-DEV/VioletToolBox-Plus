**语言 / Languages：** [简体中文](README.md) · [繁體中文](docs/README.zh-TW.md) · [English](docs/README.en.md) · [日本語](docs/README.ja.md) · [हिन्दी](docs/README.hi.md) · [Tiếng Việt](docs/README.vi.md) · [한국어](docs/README.ko.md)

# VioletToolBox-Plus

[![Release](https://img.shields.io/github/v/release/XiaoHuang-DEV/VioletToolBox-Plus?label=Release)](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/releases)
[![License: GPL-3.0](https://img.shields.io/badge/License-GPL--3.0-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20%7C%20MacOS%2012%2B-2ea44f)
[![Stars](https://img.shields.io/github/stars/XiaoHuang-DEV/VioletToolBox-Plus?label=Stars)](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/stargazers)

> [!WARNING]
> **当前项目仍处于不稳定阶段，可能出现导致设备故障的风险，在使用之前请自行了解风险后再使用**
>
> 刷写、分区表修改、GPT / Super 写入、AVB 重签与 EDL 操作可能导致设备无法开机、数据丢失或硬件损坏；使用前请阅读[安全边界](#安全边界)与[设备写入安全](docs/DEVICE-SAFETY.md)，确认机型、固件版本与槽位匹配，并提前备份重要数据

## 项目简介

Windows 10/11 x64 与 MacOS 12 及以上（Apple 芯片）平台的 Android 设备刷写与维修工具，集成 Fastboot、ADB、TWRP、高通 EDL 9008、OFP/OPS/Payload 解包、Super 修复、模块安装、投屏与 MCP 接入；界面支持简体中文、English、日本語切换，语言选择保存于本地配置

当前版本：4.2.0

## 项目来源

VioletToolBox-Plus 为 [Smart-Paocai/VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox) 的衍生项目，基于原作者 Smart-Paocai 与项目贡献者的代码持续维护，非独立立项的新项目；原项目设计、实现与设备操作逻辑的版权归原作者及贡献者所有，本项目按 GPL-3.0 开源，改动说明见 [NOTICE](NOTICE)

## 相对原项目的主要改进

- 集成 MCP stdio 服务，将设备操作封装为受控工具，支持接入兼容 MCP 的 Agent 客户端
- Windows 采用 WPF 宿主与 WebView2，MacOS 采用 Avalonia 宿主与 WKWebView，两平台共用 React 界面与同一套 Bridge，提供一致的交互与状态反馈
- 发布形式由便携包调整为 Windows 安装应用，提供安装向导、开始菜单与桌面快捷方式及卸载入口
- 刷写链路增加独立安全门禁：关键分区与未知分区默认拒绝，破坏性操作采用界面与程序双重确认，写入前重读分区表并核对序列号

## 功能概览

| 分类 | 能力 |
| --- | --- |
| 刷写 | 基本刷入、可视刷写（ADB / Fastboot 分区工作区）、欧加线刷、欧加 EDL、通用 EDL |
| 分区与系统 | Fastboot 分区读写、TWRP 刷写与备份、GPT 槽位、分区备份与恢复 |
| 固件处理 | OFP/OPS 解包、Payload 解包、Super 合并、脱机修补 |
| 设备管理 | ADB 应用管理、文件传输、投屏与截屏、模块专区、下载专区与网络修复、ColorOS 降级 |
| 自动化 | 集成 MCP stdio 服务与 Agent 刷机 Skill，支持外部 Agent 调用设备操作 |

### 可视刷写

通过 ADB 或 Fastboot 读取设备当前分区表，支持分区回读、选定分区写入或擦除，以及 GPT 与 rawprogram XML 导出；写入前重新读取设备分区表并核对序列号，避免跨设备误写

### Agent 刷机 Skill

仓库内置 [Agent 刷机 Skill](skills/violet-toolbox-flash/SKILL.md)，面向兼容 MCP 的 Agent 客户端，提供接入方式、刷机路径选择、工具参数、确认词、长任务事件轮询与安全边界说明；桌面端「Agent 接入」页同样提供该 Skill，支持预览、复制或导出 ZIP 包

## 下载与安装

从 [GitHub Releases](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/releases) 下载 Windows 安装包，文件名格式为 `VioletToolBox-<版本>-x64-Setup.exe`；MacOS 版本在 Apple 芯片的 MacOS 主机执行 `scripts/macos/package-macos.sh` 构建，产物为 `VioletToolBox.app` 与 `VioletToolBox-<版本>-arm64.dmg`；发行页提供对应包的 `SHA256SUMS.txt` 时，可通过 `certutil -hashfile` 或 `sha256sum` 校验

### 运行环境

- Windows 10/11 x64
- Microsoft Edge WebView2 Runtime
- 高通 9008 驱动按机型自备
- 高通专有工具：`fh_loader.exe`、`QSaharaServer.exe` 放入安装目录 `Tools\`，用于 EDL 功能；`Neko.exe`、`NDM.exe` 放入 `exe\`，用于下载专区；安装包不随附上述工具，缺失时界面提示安装可能不完整
- MacOS 12 及以上，Apple 芯片；应用包内置 .NET 运行时与 libusb，adb、fastboot、scrcpy、ksud 可在界面中按需下载，kptools 与 magiskboot 需使用 `scripts/macos/build-roottools.sh` 自建后放入用户工具目录
- 安装包内置 .NET 运行时；从源码运行需要 .NET 10 SDK 与 Node.js 22

### 发布包范围

- 发布包仅包含程序运行所需文件，不包含源码、文档、测试、构建缓存或仓库元数据
- 固件与 ROM 不在仓库或安装包内提供
- MacOS 包不包含 Windows 可执行文件、批处理脚本与仅限 Windows 的专有工具

## 安全边界

执行写入、擦除、格式化及 GPT / Super 操作前，请阅读 [设备写入安全](docs/DEVICE-SAFETY.md)

- 关键分区与未知分区的写入、擦除默认拒绝
- 拒绝擦除 `persist`、`sns`、`secdata`，拒绝格式化 LUN0
- 破坏性操作需输入确认词，程序提交前再次校验
- 欧加 EDL 进入 Firehose 必须同时提供编程器、摘要与签名文件
- Windows 版 EDL 的 `patch*.xml` 由 `fh_loader` 直接执行，未逐条做语义校验；仅使用原厂包

刷机存在风险，操作前请备份数据，并确认固件、机型与设备状态匹配

## 从源码构建

```powershell
npm ci --prefix frontend
dotnet build VioletToolBox.sln -c Release
```

主产物位于 `src\bin\Release\net10.0-windows\VioletToolBox.exe`；首次构建时自动安装界面依赖并执行 `npm run build`

## 测试

```powershell
dotnet test tests\VioletToolBox.Tests\VioletToolBox.Tests.csproj -c Release
cd frontend
npm run lint
npx tsc --noEmit
npm test
npm run build
```

## 打包发布

```powershell
pwsh -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

输出 `dist\installer\VioletToolBox-4.2.0-x64-Setup.exe`；打包脚本仅读取 `dist\publish` 发布目录，不从仓库根目录取文件；发布前清理 PDB、XML、源码、项目文件、多架构运行时、非中文语言资源与未使用的 vendor 脚本，并校验发布目录中不存在仓库目录或构建缓存

MacOS 打包执行 `bash scripts/macos/package-macos.sh`，产物位于 `dist/macos/`；发布包规则与验收步骤见 [docs/PACKAGING.md](docs/PACKAGING.md)

## 文档

完整文档按读者与主题列于 [文档目录](docs/_index.md)，常用文档如下：

- [设备写入安全](docs/DEVICE-SAFETY.md)
- [MCP 接入说明](docs/MCP.md)
- [Agent 刷机 Skill 调用指南](skills/violet-toolbox-flash/SKILL.md)
- [安装与打包](docs/PACKAGING.md)
- [架构](docs/ARCHITECTURE.md)
- [参与开发](CONTRIBUTING.md)

## 许可

GPL-3.0，见 [LICENSE](LICENSE)；原项目来源与年份见 [NOTICE](NOTICE)，随包第三方组件与高通工具的重分发限制见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)
