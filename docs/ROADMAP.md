# 待办与已知限制

功能状态以 `CHANGELOG.md` 为准；打包与验收规则见 [PACKAGING.md](PACKAGING.md)，公开库导出方式见 `scripts/export-public.sh`。

## 待办

- 安装包未做代码签名，首次运行会出现 SmartScreen 提示；代码签名证书到位后再补签名步骤

## 已知限制

- Fastboot 侧仅支持单台连接；多设备串口路由只在 ADB 侧按主页选中项下发串号
- 程序日志与异常文本为中文，不随界面语言切换
- 界面语言仅提供简体中文、English、日本語
- 固件、ROM 与高通专有工具（`fh_loader`、`QSaharaServer`、`Neko.exe`、`NDM.exe`）不入库、不入包，运行时缺失由对应流程提示自备
