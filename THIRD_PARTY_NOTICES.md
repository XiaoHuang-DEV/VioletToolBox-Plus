# 第三方组件与再分发

## NuGet 运行时依赖

| 组件 | 版本 | 许可证 |
|---|---|---|
| Google.Protobuf | 3.33.2 | BSD-3-Clause |
| Microsoft.Web.WebView2 | 1.0.4314.35 | BSD-3-Clause |
| ModelContextProtocol | 2.3.0 | MIT |
| SharpCompress | 0.50.10 | MIT |
| ZstdSharp.Port | 0.8.7 | MIT |
| System.IO.Ports | 9.0.8 | MIT |
| System.Management | 9.0.8 | MIT |
| Newtonsoft.Json | 13.0.3 | MIT |
| BouncyCastle.Cryptography | 2.4.0 | MIT |

## 随包二进制

| 组件 | 位置 | 许可证或状态 |
|---|---|---|
| Android SDK Platform-Tools | `platform-tools/` | Android SDK 许可 |
| AdbWinApi / AdbWinUsbApi | `platform-tools/` | 随 Platform-Tools 分发，Android SDK 许可 |
| scrcpy | `platform-tools/scrcpy.exe` | Apache-2.0 |
| SDL2 | `platform-tools/SDL2.dll` | zlib 许可 |
| FFmpeg 运行库（avcodec / avformat / avutil / swresample） | `platform-tools/` | LGPL-2.1-or-later，以随附构建的声明为准 |
| libusb | `platform-tools/libusb-1.0.dll` | LGPL-2.1-or-later |
| mingw-w64 运行时 | `platform-tools/libwinpthread-1.dll` | 宽松许可，随工具链分发 |
| AOSP 构建工具（aapt-arm-pie、lpmake、simg2img） | `aapt-arm-pie`、`lpmake.exe`、`simg2img.exe` | Apache-2.0 |
| AVB 测试私钥（testkey_rsa4096.pem、testkey_rsa2048.pem） | `tests/fixtures/avb/`（仅测试夹具，不进 publish / 安装包） | Apache-2.0（AOSP `external/avb/test/data/`，经 LineageOS 镜像 `LineageOS/android_external_avb` 分支 `lineage-22.2` 获取）；发布产物不含任何私钥，仅单测使用，禁止生产设备签名，详见 `tests/fixtures/avb/README.md` |
| make_f2fs | `platform-tools/make_f2fs*.exe` | Apache-2.0（AOSP） |
| mke2fs | `platform-tools/mke2fs.exe` | GPL-2.0（e2fsprogs 移植版），以随附构建的声明为准 |
| aria2 | `exe/aria2c.exe` | GPL-2.0-or-later |
| payload-dumper | `src/PayloadDumper/` | Apache-2.0 |
| Noto Sans SC 子集 | `assets/fonts/`、`frontend/public/fonts/` | SIL Open Font License 1.1 |
| 7-Zip | `exe/7z.exe` | 当前仓库未分发；如自行提供需遵守 LGPL-2.1-or-later 与 unRAR 限制 |
| 项目自写脚本（CMD.bat、check.com、fix_usb3.bat、GKIPatch.bat 等） | `platform-tools/`、`exe/`、根目录 | 本项目原创，随本项目 GPL-3.0 分发 |
| KernelPatch 工具链（kptools.exe、akpimg、fkpimg、msys-2.0.dll、msys-z.dll） | `KernelPatch/` | 取自上游 `Smart-Paocai/VioletToolBox` 仓库 `KernelPatch/`；上游 `bmax121/KernelPatch` LICENSE 为 GPL-2.0-only，本项目未编译，仅原样随包 |
| LKM 修补资源（ksud.exe + KernelSU / ReSukiSU / SukiSU_Ultra 三系 .ko） | `LKM_Patch/` | 取自上游 `Smart-Paocai/VioletToolBox` 仓库 `LKM_Patch/`；ko 为各上游项目预编译内核对象，按 KMI（android{N}-{maj}.{min}）分档，本项目未编译、未改造，随 GPL-3.0 派生分发 |

### 运行时下载的 MacOS 工具（不随安装包分发）

下列 MacOS 工具在首次需要时由 Core 供给器通过 HTTPS 下载到用户本地数据目录的缓存根，不进入安装包；许可证与源码获取途径以源仓库为准。

| 组件 | 版本 / 产物 | 许可证 | 来源与摘要说明 |
|---|---|---|---|
| Android SDK Platform-Tools（adb、fastboot） | darwin latest 滚动 zip | Android SDK License Agreement（禁止再分发与衍生） | https://developer.android.com/tools/releases/platform-tools ；归档为滚动包，无固定 SHA-256，完整性由 HTTPS 与归档结构校验保证 |
| scrcpy | v5.2 `scrcpy-macos-aarch64-v5.2.tar.gz` / `scrcpy-macos-x86_64-v5.2.tar.gz` | Apache-2.0 | https://github.com/Genymobile/scrcpy ；摘要取自官方 `SHA256SUMS.txt`（v5.2） |
| ksud | v3.3.2 `ksud-aarch64-apple-darwin` / `ksud-x86_64-apple-darwin` 原始二进制 | GPL-3.0-only | https://github.com/tiann/KernelSU ；上游未发布校验和，固定 SHA-256 由本项目基于 v3.3.2 release 二进制自行计算；源码与许可证见源仓库 |
| kptools | 上游未提供 MacOS 主机二进制 | GPL-2.0-only | https://github.com/bmax121/KernelPatch ；上游 release 仅发布 Android 内核模块与 kpm 样本，供给器不会代为下载；需要时须从源码自建 |

- GPL 组件（ksud、kptools）无论随包还是运行时下载，都须保留许可证文本并提供源码获取途径；禁止纳入不公开对应源码的闭源商用分发
- 供给器只接受 HTTPS 下载地址；重定向链限制在同来源或 GitHub 官方 release CDN（`objects.githubusercontent.com`）范围内，跨出该范围直接拒绝


### 未随包分发的高通工具（用户自备）

| 组件 | 用途与放置位置 | 状态 |
|---|---|---|
| fh_loader.exe、QSaharaServer.exe | EDL 9008 线刷与 Firehose 会话，放入程序目录的 `Tools\` | 高通专有工具，未取得再分发授权；已从仓库跟踪与发行包移除 |
| Neko.exe、NDM.exe | 下载专区的两个下载器，放入程序目录的 `exe\` | 同上 |

- 安装包不包含上述文件，`.gitignore` 也排除了本地副本；开发者本地保留副本只用于联调，`installer/build-installer.ps1` 会在打包前从发布目录删除它们并校验其不存在。
- 运行时缺件时程序给出中文提示，说明该文件需自行准备以及应放入的目录；补齐前 EDL 与下载专区相关功能不可用，其余功能不受影响。

### KernelPatch / LKM_Patch 来源与使用说明

- 来源：上游仓库 `Smart-Paocai/VioletToolBox` 的 `KernelPatch/`、`LKM_Patch/` 目录，原样纳入，未做二次编译或二进制修改。
- `KernelPatch/`：kptools.exe 为 KernelPatch 用户态工具，akpimg / fkpimg 为对应补丁镜像，msys 运行时 DLL 随工具链提供；仅用于 APatch / FolkPatch 方案的 boot 修补。
- `LKM_Patch/`：ksud.exe 为 KernelSU 用户态工具；`.ko` 按安卓大版本与内核版本（KMI）分档存放于 `KernelSU/`、`ReSukiSU/`、`SukiSU_Ultra/` 三个子目录，分别对应 KernelSU LKM、ReSukiSU LKM、SukiSU Ultra LKM 方案；按设备 KMI 精确匹配，不跨档挑选。
- 上述第三方模块与内核对象的各自许可证以上游仓库声明为准；本项目仅在 GPL-3.0 派生条款下原样再分发，不主张对其内容的所有权。

### AVB testkey（仅记录，未随包分发）

- 项目：AOSP `external/avb` testkey（RSA 4096 / RSA 2048，PEM 内含测试私钥），Apache-2.0；经 LineageOS 镜像获取。
- RSA 4096 公钥 sha256：`6a224754880a57ab9cbd308267cd157d94cf05a1c8cb851aec4090e045d24121`
- RSA 2048 公钥 sha256：`f1d5765a2bdfb92fb08aee021107c7ac1a7a3f590dafd853771c85375ef0fbd7`
- 两份 pem 仅存放在 `tests/fixtures/avb/`，只被 AVB 单测加载；`src/VioletToolBox.csproj` 的发布内容不含该目录，publish 与安装包内无任何私钥。公开测试密钥签出的镜像不具备信任链，禁止用于生产设备签名。

## 前端依赖

React、HeroUI、Tailwind CSS、Vite、lucide-react 等见 `frontend/package.json` 与 `frontend/package-lock.json`，均为 MIT 或 Apache-2.0 等宽松许可证

## 重要提示

- 高通专有工具（fh_loader、QSaharaServer、Neko、NDM）不具备公开再分发权，已从仓库与发行包移除，改由用户自备；见「未随包分发的高通工具」
- 本项目整体采用 GPL-3.0，见 `LICENSE`；混合 GPL 与专有高通工具时先做许可证兼容性评估
- WebView2 Evergreen Runtime 由 Microsoft 分发；固定版本运行时随包时遵守其再分发条款
- aria2、7-Zip 等 GPL/LGPL 组件随包时需附对应许可证与源码获取方式
