# 紫罗兰工具箱

Windows 端 Android 设备刷写与维修工具，当前版本 3.2.320。

把 Fastboot、ADB、TWRP、高通 EDL 9008、OFP/OPS/Payload 解包、Super 修复、模块安装、投屏和 MCP 接入收进一个桌面界面。前端是 React + WebView2，设备操作在 C# 层执行，所有写入统一经过安全闸。

## 功能

刷写与底层操作

- 基本刷入、可视刷写、欧加线刷、欧加 EDL、通用 EDL
- Fastboot 分区读写、TWRP 刷写与备份、GPT 槽位操作
- OFP/OPS 解包、Payload 解包、Super 合并与脱机修补
- 小米整包与欧加整包的机型绑定、解锁态与 anti 前置校验

日常工具

- ADB 应用管理、文件传输、分区备份与恢复、投屏
- 模块专区、断点续传、下载专区、Rom 专区、ColorOS 降级助手
- 内置 MCP stdio 服务，注册 76 个桥接工具，可被外部 Agent 调用

## 安全边界

任何写入、擦除、格式化、GPT 或 Super 操作前，先读 [docs/DEVICE-SAFETY.md](docs/DEVICE-SAFETY.md)。

- 关键分区与未知分区的写入、擦除一律拒绝
- `persist`、`sns`、`secdata` 擦除拒绝；LUN0 格式化拒绝
- 破坏性操作需要确认词，后端 `RequireConfirm` 会再校验一次
- EDL 的 `patch*.xml` 仍交给 `fh_loader` 直接执行，未做逐条语义校验；只使用原厂包
- 设备侧行为未实测，本机测试与构建结果不等同真机验收

## 运行环境

- Windows 10/11 x64
- Microsoft Edge WebView2 Runtime
- 安装包自带 .NET 运行时；从源码运行需要 .NET 10 SDK 和 Node.js 22
- 高通 9008 驱动按机型自备
- `vendor` 内包含 adb、fastboot、fh_loader、QSaharaServer、scrcpy 等随包工具

## 构建

```powershell
npm ci --prefix frontend
dotnet build VioletToolBox.sln -c Release
```

主产物在 `src\bin\Release\net10.0-windows\win-x64\VioletToolBox.exe`。首次构建时，项目里的 `BuildWebUI` 目标也会自动安装前端依赖并执行 `npm run build`。

## 测试

```powershell
dotnet test tests\VioletToolBox.Tests\VioletToolBox.Tests.csproj -c Release
npm --prefix frontend run lint
npm --prefix frontend test
npm --prefix frontend run build
```

当前基线：后端 688 项测试，前端 43 项单测，Debug/Release 构建 0 警告 0 错误。

## 安装包

```powershell
powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

输出到 `dist\installer\VioletToolBox-3.2.320-x64-Setup.exe`。安装包只收集发布目录中的运行文件，排除 PDB、设计器程序集、调试器文件、非中文语言资源，以及随包工具里应用不会调用的批处理和说明文件。`dist` 与安装包不进入仓库。

## 目录

| 路径 | 用途 |
|---|---|
| `src/` | C# 主工程，WPF 宿主、Bridge、EDL、MCP |
| `frontend/` | React 前端源码、测试与构建脚本 |
| `assets/` | 图标、字体、`Version.json` |
| `vendor/` | 随包二进制，发布时映射回 `Tools/`、`platform-tools/`、`exe/` 等路径 |
| `tests/` | xUnit 后端测试 |
| `installer/` | Inno Setup 脚本与中文语言文件 |
| `docs/` | 架构、MCP、UI、设备安全与目录说明 |

`bin`、`obj`、`dist`、`node_modules`、`tsconfig.tsbuildinfo` 和安装包均为生成物，不保留在源码工作区。

## 文档

- [CHANGELOG.md](CHANGELOG.md)
- [CONTRIBUTING.md](CONTRIBUTING.md)
- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)
- [docs/DEVICE-SAFETY.md](docs/DEVICE-SAFETY.md)
- [docs/MCP.md](docs/MCP.md)
- [docs/PROJECT_LAYOUT.md](docs/PROJECT_LAYOUT.md)
- [docs/REVIEW.md](docs/REVIEW.md)
- [docs/UI.md](docs/UI.md)
- [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)

## 免责声明

本项目使用了生成式人工智能辅助开发，不保证程序没有风险。刷机有风险，操作前请备份数据，并确认固件与机型匹配。

## 许可

GPL-3.0，见 [LICENSE](LICENSE)。随包第三方组件与高通工具的重分发限制见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
