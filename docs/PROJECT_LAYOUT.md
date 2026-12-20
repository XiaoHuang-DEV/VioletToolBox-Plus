# 目录

| 路径 | 用途 |
|---|---|
| `AGENTS.md` | agent 入口，按任务路由到目录与文档 |
| `CONTEXT.md` | 仓库契约：构建管线、输入产出、门禁 |
| `VioletToolBox.sln`、`Directory.Build.props` | 解决方案入口与共享构建属性 |
| `src/` | C# 主工程，WPF 宿主、Bridge、EDL、ROM、AVB、MCP |
| `src/Bridge/` | WebUI 桥接分卷与 `WebUISafety` 写入闸 |
| `src/Core/` | 通用策略、路径校验、设备操作门禁与可视刷写 XML 生成 |
| `src/Avb/` | AVB 签名校验与离线重签 |
| `src/EdlCore/` | EDL、OFP/OPS、GPT、分区读写 |
| `src/EdlVersionInfo/` | 分区内 build.prop 读取 |
| `src/Ouga/` | 欧加线刷、售后包与 FastbootD 修复 |
| `src/Patch/` | 脱机修补、ROOT 方案与资源解析 |
| `src/PayloadDumper/` | Payload 解析与解包，程序集 `violet_payload` |
| `src/Rom/` | ROM 品牌策略、链接分类与联想包匹配 |
| `src/Services/` | 下载服务与 ColorOS 降级 |
| `src/SuperRepair/` | Super 修复、空 Super 构建与云端包 |
| `src/MCP/` | MCP 宿主、`ToolRegistry` 与工具目录 |
| `frontend/` | React 前端源码、测试与构建脚本 |
| `assets/` | 图标、字体、`Version.json` |
| `vendor/` | 随包二进制，发布时映射回 `Tools/`、`platform-tools/`、`exe/` 等原路径 |
| `tests/` | xUnit 后端测试 |
| `installer/` | Inno Setup 脚本、构建脚本、中文语言文件与目录契约 |
| `scripts/` | 公开树导出与 i18n 键检查脚本 |
| `skills/` | Agent 刷机 Skill 与工具、工作流、确认词参考 |
| `docs/` | 架构、MCP、UI、设备安全、可视刷写、打包与目录说明；入口见 `docs/_index.md` |
| `_tools/` | 工作区脚本，`links.py` 检查文档链接与契约输入 |
| `.github/` | CI 与仓库协作配置 |

`bin`、`obj`、`dist`、`node_modules`、`tsconfig.tsbuildinfo`、安装包均为生成物，不保留在源码工作区
重新生成见 `README.md` 的构建与测试命令