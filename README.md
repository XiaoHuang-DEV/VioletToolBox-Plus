# 紫罗兰工具箱

Android 设备刷写与维修工具，Windows 桌面端
覆盖 Fastboot、TWRP、ADB、高通 EDL 9008、OFP/OPS/Payload 解包、Super 修复、模块安装与投屏
版本 3.2.320
仓库只保留源码与随包工具，不含构建产物、依赖缓存和安装包 

## 运行环境

- Windows 10/11 x64
- .NET 10 Desktop Runtime
- Microsoft Edge WebView2 Runtime
- 高通 9008 驱动按机型自备
- `vendor` 内包含 adb、fastboot、fh_loader、QSaharaServer 等随包工具

## 构建

```powershell
cd frontend
npm ci
cd ..
dotnet build VioletToolBox.sln -c Release
```

主产物为 `src\bin\Release\net10.0-windows\VioletToolBox.exe`

## 测试

```powershell
dotnet test tests\VioletToolBox.Tests\VioletToolBox.Tests.csproj -c Release
cd frontend
npm run lint
npm test
npm run build
```

当前基线：后端 688 项测试，前端 43 项单测，Debug/Release 构建 0 警告 0 错误

## 安装包

```powershell
powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

输出到 `dist\installer\VioletToolBox-3.2.320-x64-Setup.exe`
安装包与 `dist` 不进入仓库

## 设备写入

任何写入、擦除、格式化、GPT 操作前先读 [docs/DEVICE-SAFETY.md](docs/DEVICE-SAFETY.md)
破坏性操作由前端确认词与后端 `RequireConfirm` 双重校验
设备侧行为未实测，本机测试与构建结果不等同真机验收

## 文档

- [CHANGELOG.md](CHANGELOG.md)
- [CONTRIBUTING.md](CONTRIBUTING.md)
- [docs/DEVICE-SAFETY.md](docs/DEVICE-SAFETY.md)
- [docs/REVIEW.md](docs/REVIEW.md)
- [docs/MCP.md](docs/MCP.md)
- [docs/PROJECT_LAYOUT.md](docs/PROJECT_LAYOUT.md)
- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)
- [docs/UI.md](docs/UI.md)
- [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)

##免责声明

本项目使用了生成式人工智能辅助开发，不保证程序没有风险

## 许可

GPL-3.0，见 [LICENSE](LICENSE)
随包第三方组件与高通工具的重分发限制见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)
