# 待办与已知限制

功能状态以 `CHANGELOG.md` 为准；打包与发布规则见 [PACKAGING.md](PACKAGING.md)

## 待办

- 安装包未做代码签名，首次运行会出现 SmartScreen 提示；代码签名证书到位后再补签名步骤
- MacOS 公开发行需 Developer ID 证书与公证账号：`scripts/macos/package-macos.sh` 的签名与公证参数、entitlements 与 CI 任务均已就位，缺证书与凭据
- MacOS 运行期交互：WebView 渲染、回环 origin、菜单与快捷键、Gatekeeper 放行以 Apple Silicon MacOS 主机体验为准
- MacOS 运行时工具下载（adb、fastboot、scrcpy、ksud）与 `scripts/macos/build-roottools.sh` 自建 kptools、magiskboot 尚未在 Apple Silicon MacOS 主机执行
- EDL 原生传输的签名摘要二段校验、ZLP 时序、Sahara 镜像下发、Firehose 应答解析与欧加 `patchN.xml` 字段已纳入自动化测试，实体设备行为不在当前验证范围，协议说明见 [EDL-PROTOCOL.md](EDL-PROTOCOL.md)

## 已知限制

- Fastboot 多设备按选中序列号以 `-s` 路由，主页设备列表与 MCP `device_select` 的 `transport` 均可区分 ADB 与 Fastboot 设备池；未选择且连接多台时仍拒绝下发
- 程序日志与异常文本为中文，不随界面语言切换（MCP 工具说明与错误文案同为中文约定）
- 界面语言仅提供简体中文、English、日本語
- 固件、ROM 与高通专有工具（`fh_loader`、`QSaharaServer`、`Neko.exe`、`NDM.exe`）不入库、不入包，运行时缺失由对应流程提示自备
- MacOS 侧 kptools 与 magiskboot 上游没有可执行产物，需用 `scripts/macos/build-roottools.sh` 从源码自建并放入用户工具目录；platform-tools、scrcpy、ksud 在界面或 `tool_install` 中下载安装，离线且无缓存时明确报错
