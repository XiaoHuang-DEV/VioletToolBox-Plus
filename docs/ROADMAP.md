# 后续工作清单

记录 3.3.1 收口后仍未完成的事项、已定方案与验收口径。版本功能以 `CHANGELOG.md` 为准，本文件只列缺口。

## 界面语言

已完成。页面、壳层组件与共享工具函数（路径与名称校验、修补方案提示、完成回执提示）全部走 `zh` / `en` 字典，标题栏可切换语言，扫描口径覆盖 `src/**/*.{ts,tsx}`。

- 残留检查：`node frontend/scripts/check-i18n.mjs --strict`，有残留即失败
- 键覆盖检查：`node scripts/check-i18n-keys.mjs frontend`，缺键或两侧键集不等即失败
- 后端日志与异常文本仍为中文，属开发者可见内容，不随界面语言切换

## 功能缺口

以下来自 `docs/CHANGES-SINCE-3.2.321.md` 的「尚未覆盖」，按当前代码核对后的实际状态：

| 能力 | 状态 |
| --- | --- |
| GKI 制作入口 | 未提供。上游同样只有 SukiSU GKI 开关，缺 `magiskboot.exe` 时 Alpha 脱机修补无法完成 |
| EDL 云端编程器目录 | 未提供，仍只用本地文件或内置 loader |
| 多设备串口路由 | 未提供。`src/Bridge` 内 21 处 adb 调用未带 `-s`，全局只有 2 处按参数取串号；需统一入口后再放开多设备 |
| ROOT 根目录浏览 | 已具备：`fs.ts` 的 `root` 预设（`/`）配后端 `fs.rootProbe`，无需新增 |
| DNS 提权改写 | 已具备：`rom.repairNetwork`，确认词 `NETWORK-REPAIR`，改 `223.5.5.5` / `1.1.1.1` 后 flushdns 并解析 `violettool.top` 验证；授权等待上限 3 分钟 |
| 投屏截屏 | 已具备：`mirror.screenshot`，`screencap` → `pull` 到「图片/VioletToolBox」，设备侧临时文件清理 |
| 全自动投屏 | 未提供，现为手动启动 + 断线自动重连 |

## 发布

- 安装包在 Linux 侧用 Inno Setup 6.4.3 编译（Wine 10 wow64 承载 `ISCC.exe`），产物为 `dist/installer/VioletToolBox-<版本>-x64-Setup.exe`
- 只提供安装包，不提供免安装的便携包；`dist/publish` 是安装包的打包来源
- 安装包未签名，首次运行会有 SmartScreen 提示；代码签名证书到位后再补签名步骤
- `dist/` 只作构建输出，不纳入版本库；`scripts/` 下的导出与检查脚本随仓库维护

## 公开库

- 公开库是导出镜像，源仓库为开发库；同步走 `scripts/export-public.sh <ref> <dir> --exclude-proprietary`，导出树通过构建与测试后再推送
- 高通专有工具不进入公开库与安装包，运行时缺失由 EDL 流程给出提示，用户自备
