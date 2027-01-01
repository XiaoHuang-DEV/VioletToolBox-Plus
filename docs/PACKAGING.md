# 打包与发布

## 目标

发布包只包含运行所需的程序、前端产物、随包工具和许可证文件。源码仓库、测试、文档、构建缓存和调试符号不进入安装包。

## 构建

```powershell
pwsh -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

脚本先执行 `dotnet publish`，输出到 `dist\publish`，再由 Inno Setup 读取该目录生成安装程序：

```text
dist\installer\VioletToolBox-<版本>-x64-Setup.exe
dist\installer\SHA256SUMS.txt
```

## 打包边界

只从 `dist\publish` 取文件，不从仓库根目录或 `src\bin` 直接打包。不要用 `Compress-Archive` 直接压缩仓库目录。

安装包保留：

- `VioletToolBox.exe`、`VioletToolBox.dll`、运行时配置与依赖清单
- `WebUIDist` 前端产物与字体
- `platform-tools`、`Tools`、`exe` 中应用实际调用的随包工具（`Tools` 仅含 `lsusb.exe`，高通专有工具不随包）
- `KernelPatch/`（kptools.exe、akpimg/fkpimg、msys 运行时）与 `LKM_Patch/`（ksud.exe 及按 KMI 分档的三系 .ko），由 csproj Content 随 publish 带出，供脱机修补 / LKM 方案使用
- `Version.json`
- `LICENSE` 与 `THIRD_PARTY_NOTICES.md`

安装包排除：

- `src`、`frontend`、`tests`、`docs`、`installer`、`.git`、`.github`、`node_modules` 等仓库目录
- `*.pdb`、`*.xml`、`*.cs`、`*.csproj`、`*.sln`、`*.map`、`*.lib`、`*.exp`、`*.ilk` 等源码或调试文件
- `runtimes\win-x86`、`runtimes\win-arm64` 等非 x64 运行时
- 中文简体之外的语言资源
- `platform-tools` 中应用不会调用的批处理、说明和终端辅助脚本
- 高通专有工具 `Tools\fh_loader.exe`、`Tools\QSaharaServer.exe`、`exe\Neko.exe`、`exe\NDM.exe`：不随包分发，由用户自备；脚本会主动删除本地副本并校验其不存在
- `dist`、安装包、构建缓存、日志和临时文件

脚本会在编译安装程序前执行发布目录校验：发现仓库目录、调试文件、源码文件、缺失的运行文件或非 x64 运行时，直接失败，不生成安装包。

非 Windows 构建机（Linux + Wine）的等价流程：

```bash
dotnet publish src/VioletToolBox.csproj -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false \
  -p:SatelliteResourceLanguages=zh-Hans -p:EnableWindowsTargeting=true -o dist/publish
# 按 build-installer.ps1 的清理与断言规则处理 dist/publish（排除 PDB/XML/源码、
# 非 x64 运行时、非中文语言资源、vendor 辅助脚本与高通专有工具），再编译安装包：
WINEPREFIX=<wine-prefix> wine64 'C:\\InnoSetup6\\ISCC.exe' '<repo>\\installer\\VioletToolBox.iss'
```

清理与断言以 `installer/build-installer.ps1` 为准，Windows 侧不提供第二份实现。MacOS 的 `.app` 组装是独立目标，规则见下节。

## MacOS

```bash
bash scripts/macos/package-macos.sh --publish-dir dist/publish-osx-arm64
```

- 输入是 `dotnet publish -r osx-arm64` 的输出，脚本只重排目录，不构建、不下载二进制
- 产出 `dist/macos/VioletToolBox.app` 与 `VioletToolBox-<版本>-arm64.dmg`，并执行 ad-hoc 签名
- 非 MacOS 主机跳过 `codesign`、`hdiutil` 与 `plutil` 校验；`--dry-run` 只组装到临时目录并打印产物树
- 发布目录含 `src`、`frontend`、`tests`、`docs`、`installer`、`node_modules`、`vendor` 等条目时脚本直接报错；只有 `VioletToolBox.exe` 的 Windows 产物同样被拒绝
- 图标取自 `assets/logo2.icns`，与 Windows 图标同源
- 未签名应用首版靠右键打开运行，具体步骤见 `scripts/macos/README.md`

### 签名与公证

默认是 ad-hoc 签名，只保证本机可执行。对外分发需要 Developer ID：

```bash
export MACOS_SIGN_IDENTITY="Developer ID Application: 名称 (TEAMID)"
export MACOS_TEAM_ID="TEAMID"
export MACOS_NOTARY_APPLE_ID="apple-id@example.com"
export MACOS_NOTARY_PASSWORD="应用专用密码"
bash scripts/macos/package-macos.sh --sign-identity "$MACOS_SIGN_IDENTITY" --notarize
```

- `--sign-identity` 走硬化运行时签名，附 `scripts/macos/entitlements.plist`（允许加载随包的 libusb 并声明 USB 访问），签名后用 `codesign --verify --deep --strict` 复核
- `--notarize` 先打成 zip 提交 `notarytool`，等待结果后给 `.app` 与 DMG 分别 stapler
- 身份不在钥匙串时脚本直接失败并给出身份名，不静默降级成 ad-hoc
- 凭据只从环境变量读取，不写入仓库、不写入 bundle；签名与公证只在本机持有证书时执行，不配置 CI Secrets

GitHub Actions 的 `macos` 任务在 `macos-15-intel` 运行器上构建 ad-hoc 签名 DMG，并上传为构建产物 `VioletToolBox-macos-arm64`（内含 `.dmg` 与 `SHA256SUMS-macos.txt`），不发布到 GitHub Release

当前状态：项目没有 Developer ID 证书，签名与公证链路只完成参数、entitlements 与文档，实际签名产物未生成，签发前需要在持有证书的机器上跑一次上述命令确认

## 发布验收

1. 在干净的 Windows 10/11 x64 环境运行安装程序，确认默认目录、快捷方式、卸载入口正常。
2. 启动后确认界面加载、WebView2 初始化、`platform-tools` 与 `Tools` 工具探测正常；未放高通专有工具时应看到中文提示，而不是闪退或空白的 EDL 页面。
3. 按 [设备写入安全](DEVICE-SAFETY.md) 做只读探测；写入类功能按目标机型单独验收。
4. 检查安装目录，确认不存在 `docs`、`tests`、`src`、`.git`、PDB 或 XML 文档文件。
5. 将 `Setup.exe` 与 `SHA256SUMS.txt` 一同上传到 GitHub Releases。

发布说明只写用户可见的功能、兼容范围、安装要求和已知限制，不附带内部复核记录、缺陷编号、修复过程或工作分支信息。
