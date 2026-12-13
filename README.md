# VioletToolBox-Plus

VioletToolBox-Plus（中文名：紫罗兰工具箱）基于原作者 [Smart-Paocai](https://github.com/Smart-Paocai) 的开源项目 [VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox) 开发，是在上游代码基础上的衍生版本，不是独立立项的新项目。原始设计、实现与设备操作逻辑的版权归原作者及上游贡献者所有，本项目按 GPL-3.0 继续开源，具体改动见 [NOTICE](NOTICE)。

Windows 10/11 x64 上的 Android 设备刷写与维修工具。把 Fastboot、ADB、TWRP、高通 EDL 9008、OFP/OPS/Payload 解包、Super 修复、模块安装、投屏和 MCP 接入整合进一个桌面界面。

当前版本：4.0.0

## 功能

| 分类 | 能力 |
|---|---|
| 刷写 | 基本刷入、可视刷写（ADB / Fastboot 分区工作区）、欧加线刷、欧加 EDL、通用 EDL |
| 分区与系统 | Fastboot 分区读写、TWRP 刷写与备份、GPT 槽位、分区备份与恢复 |
| 固件处理 | OFP/OPS 解包、Payload 解包、Super 合并、脱机修补 |
| 设备管理 | ADB 应用管理、文件传输、投屏与截屏、模块专区、下载专区与网络修复、ColorOS 降级 |
| 自动化 | 内置 MCP stdio 服务，可通过外部 Agent 调用设备操作 |

可视刷写页面通过 ADB 或 Fastboot 读取设备当前分区表，支持分区回读、选定分区写入 / 擦除，以及 GPT 与 rawprogram XML 导出。写入前会重新读取设备分区表并核对序列号，避免把一台设备的分区数据写到另一台设备。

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
- 设备侧行为未在本项目中完成真机验证，本机测试与构建结果不等同真机验收

刷机有风险。操作前请备份数据，并确认固件、机型与设备状态匹配。

## 从源码构建

```powershell
npm ci --prefix frontend
dotnet build VioletToolBox.sln -c Release
```

主产物位于 `src\bin\Release\net10.0-windows\win-x64\VioletToolBox.exe`。首次构建时，项目会自动安装前端依赖并执行 `npm run build`。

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
powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

输出 `dist\installer\VioletToolBox-4.0.0-x64-Setup.exe`。打包脚本只读取 `dist\publish` 发布目录，不从仓库根目录取文件；发布前会清理 PDB、XML、源码、项目文件、多架构运行时、非中文语言资源与未使用的 vendor 脚本，并校验发布目录中不存在仓库目录或构建缓存。

发布包规则与验收步骤见 [docs/PACKAGING.md](docs/PACKAGING.md)。

## 文档

全部文档按读者和主题列在 [文档目录](docs/_index.md)。常用的几篇：

- [设备写入安全](docs/DEVICE-SAFETY.md)
- [安装与打包](docs/PACKAGING.md)
- [架构](docs/ARCHITECTURE.md)
- [参与开发](CONTRIBUTING.md)

## 与上游的差异

本项目是基于 [Smart-Paocai/VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox)（GPL-3.0）的派生重写，主要差异：

- 界面由单体 WPF 重写为 WPF 宿主加 WebView2/React 前端，页面与后端通过 Bridge 方法统一调用
- 写入链路加了独立的安全门禁：关键与未知分区默认拒绝、破坏性操作前后端双重确认词、可视刷写写入前重读分区表并核对序列号
- 内置 MCP stdio 服务，可供外部 Agent 调用设备操作
- 资源与依赖收口在 `vendor/`，发布包按白名单组装

本项目与上游作者无隶属关系，也未获上游官方背书；上游不对本项目的代码质量、设备兼容性或刷写结果负责。

## 许可

GPL-3.0，见 [LICENSE](LICENSE)。上游来源与年份见 [NOTICE](NOTICE)；随包第三方组件与高通工具的重分发限制见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

本项目使用生成式人工智能辅助开发。代码经过构建、静态检查和自动化测试，但不构成对设备兼容性或刷写结果的保证。
