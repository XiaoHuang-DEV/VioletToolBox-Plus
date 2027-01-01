**語言 / Languages：** [简体中文](../README.md) · [繁體中文](README.zh-TW.md) · [English](README.en.md) · [日本語](README.ja.md) · [हिन्दी](README.hi.md) · [Tiếng Việt](README.vi.md) · [한국어](README.ko.md)

# VioletToolBox-Plus

[![Release](https://img.shields.io/github/v/release/XiaoHuang-DEV/VioletToolBox-Plus?label=Release)](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/releases)
[![License: GPL-3.0](https://img.shields.io/badge/License-GPL--3.0-blue.svg)](../LICENSE)
![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20%7C%20MacOS%2012%2B-2ea44f)
[![Stars](https://img.shields.io/github/stars/XiaoHuang-DEV/VioletToolBox-Plus?label=Stars)](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/stargazers)

> [!WARNING]
> **目前專案仍處於不穩定階段，可能出現導致裝置故障的風險，在使用之前請自行了解風險後再使用**
>
> 刷寫、分割區表修改、GPT / Super 寫入、AVB 重簽與 EDL 操作可能導致裝置無法開機、資料遺失或硬體損壞；使用前請閱讀[安全邊界](#安全邊界)與[裝置寫入安全](DEVICE-SAFETY.md)，確認機型、韌體版本與槽位相符，並提前備份重要資料

## 專案簡介

Windows 10/11 x64 與 MacOS 12 以上（Apple 晶片）平台的 Android 裝置刷寫與維修工具，整合 Fastboot、ADB、TWRP、高通 EDL 9008、OFP/OPS/Payload 解包、Super 修復、模組安裝、投屏與 MCP 接入；介面支援簡體中文、English、日本語切換，語言選擇儲存於本機設定

目前版本：4.2.0

## 專案來源

VioletToolBox-Plus 為 [Smart-Paocai/VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox) 的衍生專案，基於原作者 Smart-Paocai 與專案貢獻者的程式碼持續維護，非獨立立項的新專案；原專案設計、實作與裝置操作邏輯的著作權歸原作者及貢獻者所有，本專案按 GPL-3.0 開源，具體改動見 [NOTICE](../NOTICE)

## 相對原專案的主要改進

- 整合 MCP stdio 服務，將裝置操作封裝為受控工具，可接入相容 MCP 的 Agent 客戶端
- Windows 採用 WPF 宿主與 WebView2，MacOS 採用 Avalonia 宿主與 WKWebView，兩平台共用 React 介面與同一套 Bridge，提供一致的互動與狀態回饋
- 發布形式由便攜包改為 Windows 安裝應用，提供安裝精靈、開始功能表與桌面捷徑及解除安裝入口
- 刷寫鏈路增加獨立安全門禁：關鍵分割區與未知分割區預設拒絕，破壞性操作採用介面與程式雙重確認，寫入前重讀分割區表並核對序號

## 功能概覽

| 分類 | 能力 |
| --- | --- |
| 刷寫 | 基本刷入、可視刷寫（ADB / Fastboot 分割區工作區）、歐加線刷、歐加 EDL、通用 EDL |
| 分割區與系統 | Fastboot 分割區讀寫、TWRP 刷寫與備份、GPT 槽位、分割區備份與還原 |
| 韌體處理 | OFP/OPS 解包、Payload 解包、Super 合併、脫機修補 |
| 裝置管理 | ADB 應用管理、檔案傳輸、投屏與截圖、模組專區、下載專區與網路修復、ColorOS 降級 |
| 自動化 | 整合 MCP stdio 服務與 Agent 刷機 Skill，支援外部 Agent 呼叫裝置操作 |

### 可視刷寫

透過 ADB 或 Fastboot 讀取裝置目前分割區表，支援分割區回讀、選定分割區寫入或擦除，以及 GPT 與 rawprogram XML 匯出；寫入前重新讀取裝置分割區表並核對序號，避免跨裝置誤寫

### Agent 刷機 Skill

倉庫內建 [Agent 刷機 Skill](../skills/violet-toolbox-flash/SKILL.md)，面向相容 MCP 的 Agent 客戶端，提供接入方式、刷機路徑選擇、工具參數、確認詞、長任務事件輪詢與安全邊界說明；桌面端「Agent 接入」頁同樣提供該 Skill，支援預覽、複製或匯出 ZIP 檔案

## 下載與安裝

從 [GitHub Releases](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/releases) 下載 Windows 安裝包，檔名格式為 `VioletToolBox-<版本>-x64-Setup.exe`；MacOS 版本在 Apple 晶片的 MacOS 主機執行 `scripts/macos/package-macos.sh` 建置，產物為 `VioletToolBox.app` 與 `VioletToolBox-<版本>-arm64.dmg`；發行頁提供對應包的 `SHA256SUMS.txt` 時，可透過 `certutil -hashfile` 或 `sha256sum` 校驗

### 執行環境

- Windows 10/11 x64
- Microsoft Edge WebView2 Runtime
- 高通 9008 驅動按機型自備
- 高通專有工具：`fh_loader.exe`、`QSaharaServer.exe` 放入安裝目錄 `Tools\`，用於 EDL 功能；`Neko.exe`、`NDM.exe` 放入 `exe\`，用於下載專區；安裝包不隨附上述工具，缺失時介面提示安裝可能不完整
- MacOS 12 以上，Apple 晶片；應用包內建 .NET 執行階段與 libusb，adb、fastboot、scrcpy、ksud 可在介面中按需下載，kptools 與 magiskboot 需使用 `scripts/macos/build-roottools.sh` 自建後放入使用者工具目錄
- 安裝包內建 .NET 執行階段；從原始碼執行需要 .NET 10 SDK 與 Node.js 22

### 發布包範圍

- 發布包僅包含程式執行所需檔案，不包含原始碼、文件、測試、建置快取或倉庫中繼資料
- 韌體與 ROM 不在倉庫或安裝包內提供
- MacOS 包不包含 Windows 可執行檔、批次腳本與僅限 Windows 的專有工具

## 安全邊界

執行寫入、擦除、格式化及 GPT / Super 操作前，請閱讀 [裝置寫入安全](DEVICE-SAFETY.md)

- 關鍵分割區與未知分割區的寫入、擦除預設拒絕
- 拒絕擦除 `persist`、`sns`、`secdata`，拒絕格式化 LUN0
- 破壞性操作需輸入確認詞，程式提交前再次校驗
- 歐加 EDL 進入 Firehose 必須同時提供程式設計器、摘要與簽章檔案
- EDL 的 `patch*.xml` 由 `fh_loader` 直接執行，未逐條做語義校驗；僅使用原廠包

刷機存在風險，操作前請備份資料，並確認韌體、機型與裝置狀態相符

## 從原始碼建置

```powershell
npm ci --prefix frontend
dotnet build VioletToolBox.sln -c Release
```

主產物位於 `src\bin\Release\net10.0-windows\VioletToolBox.exe`；首次建置時自動安裝介面依賴並執行 `npm run build`

## 測試

```powershell
dotnet test tests\VioletToolBox.Tests\VioletToolBox.Tests.csproj -c Release
cd frontend
npm run lint
npx tsc --noEmit
npm test
npm run build
```

## 打包發布

```powershell
pwsh -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

輸出 `dist\installer\VioletToolBox-4.2.0-x64-Setup.exe`；打包腳本僅讀取 `dist\publish` 發布目錄，不從倉庫根目錄取檔案；發布前清理 PDB、XML、原始碼、專案檔案、多架構執行階段、非中文語言資源與未使用的 vendor 腳本，並校驗發布目錄中不存在倉庫目錄或建置快取

發布包規則與驗收步驟見 [docs/PACKAGING.md](PACKAGING.md)

## 文件

完整文件按讀者與主題列於 [文件目錄](_index.md)，常用文件如下：

- [裝置寫入安全](DEVICE-SAFETY.md)
- [MCP 接入說明](MCP.md)
- [Agent 刷機 Skill 呼叫指南](../skills/violet-toolbox-flash/SKILL.md)
- [安裝與打包](PACKAGING.md)
- [架構](ARCHITECTURE.md)
- [參與開發](../CONTRIBUTING.md)

## 授權

GPL-3.0，見 [LICENSE](../LICENSE)；原專案來源與年份見 [NOTICE](../NOTICE)，隨包第三方元件與高通工具的重分發限制見 [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md)