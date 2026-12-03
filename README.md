# 紫罗兰工具箱

Android 刷写与维修工具
Windows 10/11 x64
版本 3.2.320

Fastboot、ADB、TWRP、EDL 9008、OFP/OPS/Payload 解包、Super 修复、模块安装、投屏、MCP 接入

## 功能

- 基本刷入 / 可视刷写 / 欧加线刷 / 欧加 EDL / 通用 EDL
- Fastboot 分区读写 / TWRP 刷写与备份 / GPT 槽位
- OFP/OPS 解包 / Payload 解包 / Super 合并 / 脱机修补
- 小米、欧加整包机型绑定 / 解锁态 / anti 校验
- ADB 应用管理 / 文件传输 / 备份恢复 / 投屏
- 模块专区 / 断点续传 / 下载专区 / ColorOS 降级
- MCP stdio 服务，76 个桥接工具

## 安全

写入、擦除、格式化、GPT、Super 操作前先读 [docs/DEVICE-SAFETY.md](docs/DEVICE-SAFETY.md)
关键分区、未知分区写擦拒绝
`persist`、`sns`、`secdata` 擦除拒绝
LUN0 格式化拒绝
破坏性操作需要确认词，后端 `RequireConfirm` 再校验
EDL `patch*.xml` 仍由 `fh_loader` 直接执行，未逐条语义校验，只用原厂包
设备侧行为未实测，本机测试不等于真机验收
刷机有风险，操作前备份数据并确认固件与机型匹配

## 环境

Windows 10/11 x64
Microsoft Edge WebView2 Runtime
安装包自带 .NET 运行时，源码运行需要 .NET 10 SDK、Node.js 22
高通 9008 驱动按机型自备
`vendor` 含 adb、fastboot、fh_loader、QSaharaServer、scrcpy

## 构建

```powershell
npm ci --prefix frontend
dotnet build VioletToolBox.sln -c Release
```

主产物 `src\bin\Release\net10.0-windows\win-x64\VioletToolBox.exe`
首次构建会自动装前端依赖并执行 `npm run build`

## 测试

```powershell
dotnet test tests\VioletToolBox.Tests\VioletToolBox.Tests.csproj -c Release
npm --prefix frontend run lint
npm --prefix frontend test
```

后端 688 项，前端 43 项，lint 通过

## 安装包

```powershell
powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

输出 `dist\installer\VioletToolBox-3.2.320-x64-Setup.exe`
安装包只收运行文件，排除 PDB、XML、设计器程序集、调试器文件、非中文资源、未使用的 vendor 脚本
安装包放在 GitHub Releases，`dist` 不进仓库

## 文档

[设备安全](docs/DEVICE-SAFETY.md) / [架构](docs/ARCHITECTURE.md) / [MCP](docs/MCP.md) / [UI](docs/UI.md) / [目录](docs/PROJECT_LAYOUT.md) / [变更日志](CHANGELOG.md)

## 许可

GPL-3.0，见 [LICENSE](LICENSE)
第三方组件与高通工具限制见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)
