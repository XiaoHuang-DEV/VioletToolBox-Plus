**語言 / Languages：** [简体中文](../README.md) · [繁體中文](README.zh-TW.md) · [English](README.en.md) · [日本語](README.ja.md) · [हिन्दी](README.hi.md) · [Tiếng Việt](README.vi.md) · [한국어](README.ko.md)

# VioletToolBox-Plus

本專案是 [Smart-Paocai/VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox) 的衍生專案，基於原作者 Smart-Paocai 與專案貢獻者的程式碼繼續開發，不是獨立立項的新專案。原專案的設計、實作與裝置操作邏輯版權歸原作者及貢獻者所有，本專案按 GPL-3.0 開源，具體改動見 [NOTICE](../NOTICE)。

相比原專案的主要升級：

- 整合 MCP stdio 服務，把裝置操作封裝為受控工具，可接入相容 MCP 的 Agent 客戶端
- 採用 WPF 宿主加 WebView2/React 介面，頁面經 Bridge 統一呼叫裝置能力，互動與狀態回饋完整
- 發布形態由便攜包改為常規 Windows 安裝應用，提供安裝精靈、開始功能表與桌面捷徑及解除安裝入口
- 刷寫鏈路增加獨立安全門禁，關鍵與未知分割區預設拒絕，破壞性操作介面與程式雙重確認，寫入前重讀分割區表並核對序號

Windows 10/11 x64 上的 Android 裝置刷寫與維修工具。把 Fastboot、ADB、TWRP、高通 EDL 9008、OFP/OPS/Payload 解包、Super 修復、模組安裝、投屏和 MCP 接入整合進一個桌面介面。介面支援簡體中文、English、日本語切換，語言選擇保存在本機設定中。

目前版本：4.1.0

## 功能

| 分類 | 能力 |
|---|---|
| 刷寫 | 基本刷入、可視刷寫（ADB / Fastboot 分割區工作區）、歐加線刷、歐加 EDL、通用 EDL |
| 分割區與系統 | Fastboot 分割區讀寫、TWRP 刷寫與備份、GPT 槽位、分割區備份與還原 |
| 韌體處理 | OFP/OPS 解包、Payload 解包、Super 合併、脫機修補 |
| 裝置管理 | ADB 應用管理、檔案傳輸、投屏與截圖、模組專區、下載專區與網路修復、ColorOS 降級 |
| 自動化 | 整合 MCP stdio 服務與 Agent 刷機 Skill，可透過外部 Agent 呼叫裝置操作 |

可視刷寫頁面透過 ADB 或 Fastboot 讀取裝置目前分割區表，支援分割區回讀、選定分割區寫入 / 擦除，以及 GPT 與 rawprogram XML 匯出。寫入前會重新讀取裝置分割區表並核對序號，避免把一台裝置的分割區資料寫到另一台裝置。

倉庫內的 [Agent 刷機 Skill](../skills/violet-toolbox-flash/SKILL.md) 面向相容 MCP 的 Agent 客戶端，提供接入方式、刷機路徑選擇、工具參數、確認詞、長任務事件輪詢與安全邊界說明。

## 下載與安裝

從 [GitHub Releases](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/releases) 下載最新一版的安裝包（檔名形如 `VioletToolBox-<版本>-x64-Setup.exe`）。發行頁同時提供 `SHA256SUMS.txt`，覆蓋安裝包與隨包檔案，可用 `certutil -hashfile` 或 `sha256sum` 核對。

執行環境：

- Windows 10/11 x64
- Microsoft Edge WebView2 Runtime
- 高通 9008 驅動按機型自備
- 高通專有工具 `fh_loader.exe`、`QSaharaServer.exe` 需自行放入安裝目錄的 `Tools\`（EDL 功能），`Neko.exe`、`NDM.exe` 放入 `exe\`（下載專區）；安裝包不隨附，缺件時介面會提示安裝可能不完整
- 安裝包自帶 .NET 執行階段；從原始碼執行需要 .NET 10 SDK 與 Node.js 22

發布包只包含程式執行所需的檔案，不包含原始碼、文件、測試、建置快取或倉庫中繼資料。韌體與 ROM 不在倉庫和安裝包內提供。

## 安全邊界

寫入、擦除、格式化和 GPT / Super 操作前，請先讀取 [裝置寫入安全](DEVICE-SAFETY.md)。

- 關鍵分割區與未知分割區的寫入、擦除預設拒絕
- `persist`、`sns`、`secdata` 擦除拒絕；LUN0 格式化拒絕
- 破壞性操作需要輸入確認詞，程式提交時再校驗一次
- 歐加 EDL 進入 Firehose 必須同時提供程式設計器、摘要和簽章檔案
- EDL 的 `patch*.xml` 由 `fh_loader` 直接執行，未逐條語義校驗；只使用原廠包

刷機有風險。操作前請備份資料，並確認韌體、機型與裝置狀態相符。

## 從原始碼建置

```powershell
npm ci --prefix frontend
dotnet build VioletToolBox.sln -c Release
```

主產物位於 `src\bin\Release\net10.0-windows\VioletToolBox.exe`。首次建置時，專案會自動安裝前端依賴並執行 `npm run build`。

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

輸出 `dist\installer\VioletToolBox-4.1.0-x64-Setup.exe`。打包腳本只讀取 `dist\publish` 發布目錄，不從倉庫根目錄取檔案；發布前會清理 PDB、XML、原始碼、專案檔案、多架構執行階段、非中文語言資源與未使用的 vendor 腳本，並校驗發布目錄中不存在倉庫目錄或建置快取。

發布包規則與驗收步驟見 [PACKAGING.md](PACKAGING.md)。

## 文件

全部文件按讀者和主題列在 [文件目錄](_index.md)。常用的幾篇：

- [裝置寫入安全](DEVICE-SAFETY.md)
- [MCP 接入說明](MCP.md)
- [Agent 刷機 Skill 呼叫指南](../skills/violet-toolbox-flash/SKILL.md)
- [安裝與打包](PACKAGING.md)
- [架構](ARCHITECTURE.md)
- [參與開發](../CONTRIBUTING.md)

## 授權

GPL-3.0，見 [LICENSE](../LICENSE)。原專案來源與年份見 [NOTICE](../NOTICE)；隨包第三方元件與高通工具的重分發限制見 [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md)。
