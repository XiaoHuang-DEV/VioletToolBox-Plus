# 打包与发布

## 目标

发布包只包含运行所需的程序、前端产物、随包工具和许可证文件。源码仓库、测试、文档、构建缓存和调试符号不进入安装包。

## 构建

```powershell
powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

脚本先执行 `dotnet publish`，输出到 `dist\publish`，再由 Inno Setup 读取该目录生成安装程序：

```text
dist\installer\VioletToolBox-3.3.1-x64-Setup.exe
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

清理与断言以 `installer/build-installer.ps1` 为准，两侧必须保持同一套规则；不提供额外的发布脚本，避免规则出现第二份实现。

## 发布验收

1. 在干净的 Windows 10/11 x64 环境运行安装程序，确认默认目录、快捷方式、卸载入口正常。
2. 启动后确认界面加载、WebView2 初始化、`platform-tools` 与 `Tools` 工具探测正常；未放高通专有工具时应看到中文提示，而不是闪退或空白的 EDL 页面。
3. 按 [设备写入安全](DEVICE-SAFETY.md) 做只读探测；真机写入按目标机型单独验收。
4. 检查安装目录，确认不存在 `docs`、`tests`、`src`、`.git`、PDB 或 XML 文档文件。
5. 将 `Setup.exe` 与 `SHA256SUMS.txt` 一同上传到 GitHub Releases。

发布说明只写用户可见的功能、兼容范围、安装要求和已知限制，不附带内部复核记录、缺陷编号、修复过程或工作分支信息。
