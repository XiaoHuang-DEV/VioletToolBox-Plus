# 后续工作清单

记录 3.3.1 收口后仍未完成的事项、已定方案与验收口径。版本功能以 `CHANGELOG.md` 为准，本文件只列缺口。

## 界面语言

- 余下 18 个页面仍为硬编码中文，共 1615 行，需迁入 `frontend/src/i18n/{zh,en}.ts`
- 迁移基线是当前主线，旧分支 `w2-i18n` 的成果基于 3.3.0 之前的代码，单独挑拣会回退后续修复，只能重做
- 键覆盖检查：`node scripts/check-i18n-keys.mjs frontend`，缺键或两侧键集不等即退出非 0
- 页面内残留的中文注释一并按英文重写

## 功能缺口

以下来自 `docs/CHANGES-SINCE-3.2.321.md` 的「尚未覆盖」，均未实现：

- GKI 制作入口；缺少随包 `magiskboot.exe` 时 Alpha 脱机修补无法完成
- EDL 云端编程器目录；当前只用本地文件或内置 loader
- 多设备并发与统一串口路由；现为单设备操作
- ROOT 根目录浏览与 DNS 提权改写
- 投屏截屏与全自动投屏

## 发布

- 安装包在 Linux 侧用 Inno Setup 6.4.3 编译（Wine 10 wow64 承载 `ISCC.exe`），产物为 `dist/installer/VioletToolBox-<版本>-x64-Setup.exe`
- 安装包与可执行文件均未签名，首次运行会有 SmartScreen 提示；代码签名证书到位后再补签名步骤
- `dist/` 只作构建输出，不纳入版本库；`scripts/` 下的导出与检查脚本随仓库维护

## 公开库

- 公开库是导出镜像，源仓库为开发库；同步走 `scripts/export-public.sh <ref> <dir> --exclude-proprietary`，导出树通过构建与测试后再推送
- 高通专有工具不进入公开库与安装包，运行时缺失由 EDL 流程给出提示，用户自备
