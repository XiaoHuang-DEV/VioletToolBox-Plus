**语言 / Languages：** [简体中文](README.md) · [繁體中文](docs/README.zh-TW.md) · [English](docs/README.en.md) · [日本語](docs/README.ja.md) · [हिन्दी](docs/README.hi.md) · [Tiếng Việt](docs/README.vi.md) · [한국어](docs/README.ko.md)

# VioletToolBox-Plus

本项目是 [Smart-Paocai/VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox) 的衍生项目，基于原作者 Smart-Paocai 与项目贡献者的代码继续开发，不是独立立项的新项目。原项目的设计、实现与设备操作逻辑版权归原作者及贡献者所有，本项目按 GPL-3.0 开源，具体改动见 [NOTICE](NOTICE)。

相比原项目的主要升级：

- 集成 MCP stdio 服务，把设备操作封装为受控工具，支持接入兼容 MCP 的 Agent 客户端
- 采用 WPF 宿主加 WebView2/React 界面，页面通过 Bridge 统一调用，交互与状态反馈完整
- 发布形态由便携包改为常规 Windows 安装应用，提供安装向导、开始菜单与桌面快捷方式及卸载入口
- 刷写链路增加独立安全门禁，关键与未知分区默认拒绝，破坏性操作界面与程序双重确认，写入前重读分区表并核对序列号

Windows 10/11 x64 上的 Android 设备刷写与维修工具。把 Fastboot、ADB、TWRP、高通 EDL 9008、OFP/OPS/Payload 解包、Super 修复、模块安装、投屏和 MCP 接入整合进一个桌面界面。界面支持简体中文、English、日本語切换，语言选择保存在本地配置中。

当前版本：4.1.0

## 功能

| 分类 | 能力 |
|---|---|
| 刷写 | 基本刷入、可视刷写（ADB / Fastboot 分区工作区）、欧加线刷、欧加 EDL、通用 EDL |
| 分区与系统 | Fastboot 分区读写、TWRP 刷写与备份、GPT 槽位、分区备份与恢复 |
| 固件处理 | OFP/OPS 解包、Payload 解包、Super 合并、脱机修补 |
| 设备管理 | ADB 应用管理、文件传输、投屏与截屏、模块专区、下载专区与网络修复、ColorOS 降级 |
| 自动化 | 集成 MCP stdio 服务与 Agent 刷机 Skill，可通过外部 Agent 调用设备操作 |

可视刷写页面通过 ADB 或 Fastboot 读取设备当前分区表，支持分区回读、选定分区写入 / 擦除，以及 GPT 与 rawprogram XML 导出。写入前会重新读取设备分区表并核对序列号，避免把一台设备的分区数据写到另一台设备。

仓库内的 [Agent 刷机 Skill](skills/violet-toolbox-flash/SKILL.md) 面向兼容 MCP 的 Agent 客户端，提供接入方式、刷机路径选择、工具参数、确认词、长任务事件轮询与安全边界说明；桌面端「Agent 接入」页同样提供该 Skill，可直接预览、复制或导出 ZIP 包。

## 下载与安装

从 [GitHub Releases](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/releases) 下载最新一版的安装包（文件名形如 `VioletToolBox-<版本>-x64-Setup.exe`）。发行页同时提供 `SHA256SUMS.txt`，覆盖安装包与随包文件，可用 `certutil -hashfile` 或 `sha256sum` 核对。

运行环境：

- Windows 10/11 x64
- Microsoft Edge WebView2 Runtime
- 高通 9008 驱动按机型自备
- 高通专有工具 `fh_loader.exe`、`QSaharaServer.exe` 需自行放入安装目录的 `Tools\`（EDL 功能），`Neko.exe`、`NDM.exe` 放入 `exe\`（下载专区）；安装包不随附，缺件时界面会提示安装可能不完整
- 安装包自带 .NET 运行时；从源码运行需要 .NET 10 SDK 与 Node.js 22

发布包只包含程序运行所需的文件，不包含源码、文档、测试、构建缓存或仓库元数据。固件与 ROM 不在仓库和安装包内提供。

## 安全边界

写入、擦除、格式化和 GPT / Super 操作前，请先读 [设备写入安全](docs/DEVICE-SAFETY.md)。

- 关键分区与未知分区的写入、擦除默认拒绝
- `persist`、`sns`、`secdata` 擦除拒绝；LUN0 格式化拒绝
- 破坏性操作需要输入确认词，程序提交时再校验一次
- 欧加 EDL 进入 Firehose 必须同时提供编程器、摘要和签名文件
- EDL 的 `patch*.xml` 由 `fh_loader` 直接执行，未做逐条语义校验；只使用原厂包

刷机有风险。操作前请备份数据，并确认固件、机型与设备状态匹配。

## 从源码构建

```powershell
npm ci --prefix frontend
dotnet build VioletToolBox.sln -c Release
```

主产物位于 `src\bin\Release\net10.0-windows\VioletToolBox.exe`。首次构建时，项目会自动安装界面依赖并执行 `npm run build`。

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

输出 `dist\installer\VioletToolBox-4.1.0-x64-Setup.exe`。打包脚本只读取 `dist\publish` 发布目录，不从仓库根目录取文件；发布前会清理 PDB、XML、源码、项目文件、多架构运行时、非中文语言资源与未使用的 vendor 脚本，并校验发布目录中不存在仓库目录或构建缓存。

发布包规则与验收步骤见 [docs/PACKAGING.md](docs/PACKAGING.md)。

## 文档

全部文档按读者和主题列在 [文档目录](docs/_index.md)。常用的几篇：

- [设备写入安全](docs/DEVICE-SAFETY.md)
- [MCP 接入说明](docs/MCP.md)
- [Agent 刷机 Skill 调用指南](skills/violet-toolbox-flash/SKILL.md)
- [安装与打包](docs/PACKAGING.md)
- [架构](docs/ARCHITECTURE.md)
- [参与开发](CONTRIBUTING.md)

## 许可

GPL-3.0，见 [LICENSE](LICENSE)。原项目来源与年份见 [NOTICE](NOTICE)；随包第三方组件与高通工具的重分发限制见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
