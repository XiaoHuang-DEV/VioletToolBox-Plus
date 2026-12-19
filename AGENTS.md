# VioletToolBox-Plus

Windows 10/11 x64 上的 Android 刷写与维修工具：WPF 宿主加 WebView2/React 前端，交付物是 x64 安装包。
上游来源与授权见 [README](README.md) 与 [NOTICE](NOTICE)。

## 先读

- [CONTEXT.md](CONTEXT.md)：仓库怎么构成、构建管线、门禁
- [docs/_index.md](docs/_index.md)：文档目录

## 东西在哪

| 路径 | 放什么 |
|---|---|
| `src/` | C# 主工程：WPF 宿主、Bridge、EDL、ROM、AVB、MCP |
| `frontend/` | React 前端源码、测试、i18n |
| `tests/` | xUnit 后端测试与测试夹具 |
| `installer/` | Inno Setup 脚本与语言文件 |
| `vendor/` | 随包二进制，发布时映射到 `Tools\`、`platform-tools\`、`exe\` |
| `assets/` | 图标、字体、`Version.json` |
| `scripts/` | 仓库级脚本：导出公开树、i18n 键检查 |
| `skills/` | 面向 AI Agent 的 MCP 刷机 Skill 与调用参考 |
| `docs/` | 架构、安全、打包、路线图等文档 |
| `_tools/` | 工作区脚本，`links.py` 检查链接与契约输入 |

## 按任务路由

| 如果 | 去看 | 停在哪 |
|---|---|---|
| 改设备写入、擦除、GPT、Super | [src/CONTEXT.md](src/CONTEXT.md)、[设备写入安全](docs/DEVICE-SAFETY.md) | 守卫测试通过 |
| 改界面、文案、i18n | [frontend/CONTEXT.md](frontend/CONTEXT.md) | lint、tsc、单测、i18n 检查通过 |
| 加测试或改夹具 | [tests/CONTEXT.md](tests/CONTEXT.md) | 全量测试通过 |
| 打包、改安装器 | [installer/CONTEXT.md](installer/CONTEXT.md)、[打包规则](docs/PACKAGING.md) | 剪枝断言与静默安装核对通过 |
| 新增或改文档 | [docs/CONTEXT.md](docs/CONTEXT.md) | `links.py` 通过、目录已更新 |
| 改 MCP 工具或 Agent 刷机 Skill | [MCP 文档](docs/MCP.md)、[Agent Skill](skills/violet-toolbox-flash/SKILL.md) | 工具 Schema 契约测试通过、指南与注册表一致 |
| 发版 | [发布检查单](docs/RELEASE-CHECKLIST.md) | 版本号、安装包、校验和一致 |

## 一条规则

设备写入路径的改动必须带守卫测试，并同步更新安全说明。
