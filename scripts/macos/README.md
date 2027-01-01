# MacOS 打包脚本

## 用途

把已完成发布的 osx-arm64 输出目录组装为 `VioletToolBox.app`，并在 MacOS 上完成 ad-hoc 签名与 DMG 生成，脚本不调用 dotnet，不下载任何二进制，输入必须是已经发布好的目录

## 文件

- `package-macos.sh`：组装 `.app`，在 MacOS 上签名并生成 DMG
- `Info.plist.template`：信息清单模板，版本号由脚本从 `assets/Version.json` 填入，包含本地回环页面所需的 App Transport Security 例外
- `../../assets/logo2.icns`：应用图标，与 Windows 的 `logo2.ico` 同源，脚本复制到 `Contents/Resources/AppIcon.icns`
- `README.md`：本说明

## 前置条件

- 已发布得到 osx-arm64 发布目录，默认位置 `dist/publish-osx-arm64`：

```bash
dotnet publish src/VioletToolBox.Desktop/VioletToolBox.Desktop.csproj \
    -c Release -r osx-arm64 --self-contained true -o dist/publish-osx-arm64
```

发布使用自包含模式，产物约 133 MB，接收方不需要预装 .NET 运行时

发布入口是 Avalonia 宿主 `src/VioletToolBox.Desktop`，WPF 工程只在 Windows 上发布；前端产物由 `src/HostWebUI.targets` 在发布过程中构建并复制为 `WebUIDist`
- 发布目录内包含原生可执行文件 `VioletToolBox`，以及随包数据：`WebUIDist`、`fonts`、`skills`、`Version.json`、.NET 运行时与宿主依赖；不包含 `Tools`、`platform-tools`、`KernelPatch`、`LKM_Patch` 等 Windows 工具目录
- 源码目录、测试目录、`node_modules` 等不得出现在发布目录中，脚本检测到这些条目会直接报错退出
- `adb`、`fastboot`、`scrcpy`、`ksud` 由运行时供给器下载到用户目录，`kptools` 与 `magiskboot` 由用户通过 `scripts/macos/build-roottools.sh` 自建到用户工具目录；下载页、Super 合并与 EDL 分别使用内置下载引擎、托管合并实现与随包 libusb 传输，不依赖 Windows 可执行文件

## 用法

```bash
bash scripts/macos/package-macos.sh
```

可选参数：

| 参数 | 说明 | 默认值 |
| --- | --- | --- |
| `--publish-dir <dir>` | 发布目录，相对路径按仓库根目录解析 | `dist/publish-osx-arm64` |
| `--output-dir <dir>` | 产物输出目录，相对路径按仓库根目录解析 | `dist/macos` |
| `--dry-run` | 在临时目录组装 bundle，打印产物树，跳过签名与 DMG | 关闭 |

MacOS 上完整产物：

- `dist/macos/VioletToolBox.app`
- `dist/macos/VioletToolBox-<版本>-arm64.dmg`

## 未签名首次打开

首版包不携带 Apple 开发者签名，也不经过公证，Gatekeeper 会拦截直接双击打开，首次使用请右键应用图标选择「打开」，在弹窗中确认放行；也可以在「系统设置 → 隐私与安全性」中允许该应用运行

ad-hoc 签名只用于保证包内二进制可被本地加载，不代表应用通过 Apple 公证，其他用户首次打开仍需按上述方式放行

## 可验证与不可验证的边界

在 Linux 或其他非 MacOS 环境：

- `--dry-run` 可以验证 bundle 目录结构、`Info.plist` 字段与随包数据布局
- 可以检查版本号取自 `assets/Version.json`
- 无法执行 `codesign` 签名与 `hdiutil` 生成 DMG，这些步骤在 MacOS 上执行

在 MacOS 上执行时，脚本会检查 `codesign`、`hdiutil`、`plutil` 是否可用，缺失时直接报错退出

## Bundle 布局

```
VioletToolBox.app/
├── Contents/
│   ├── Info.plist
│   ├── MacOS/
│   │   ├── VioletToolBox
│   │   ├── WebUIDist/
│   │   ├── fonts/
│   │   ├── skills/
│   │   ├── Version.json
│   │   └── 其余随包依赖与 .NET 运行时
│   ├── Frameworks/
│   │   └── libusb-1.0.dylib
│   └── Resources/
│       ├── AppIcon.icns
│       └── licenses/
```
