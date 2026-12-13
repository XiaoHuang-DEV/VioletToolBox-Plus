# 目录

| 路径 | 用途 |
|---|---|
| `AGENTS.md` | agent 入口，按任务路由到目录与文档 |
| `CONTEXT.md` | 仓库契约：构建管线、输入产出、门禁 |
| `src/` | C# 主工程，WPF 宿主、Bridge、EDL、MCP |
| `src/Bridge/` | WebUI 桥接分卷与 `WebUISafety` 写入闸 |
| `src/EdlCore/` | EDL、OFP/OPS、GPT、分区读写 |
| `src/EdlDynamicSuper/` | Super 合并与 LP metadata |
| `src/EdlVersionInfo/` | 分区内 build.prop 读取 |
| `src/PayloadDumper/` | Payload 解析与解包，程序集 `violet_payload` |
| `src/Services/` | 下载与 ColorOS 降级服务 |
| `src/MCP/` | MCP 宿主与 `ToolRegistry` |
| `frontend/` | React 前端源码、测试与构建脚本 |
| `assets/` | 图标、字体、`Version.json` |
| `vendor/` | 随包二进制，发布时映射回 `Tools/`、`platform-tools/`、`exe/` 等原路径 |
| `tests/` | xUnit 后端测试 |
| `installer/` | Inno Setup 脚本与中文语言文件 |
| `docs/` | 架构、MCP、UI、设备安全、可视刷写、打包与目录说明；入口见 `docs/_index.md` |
| `_tools/` | 工作区脚本，`links.py` 检查文档链接与契约输入 |
| `.github/` | CI 与仓库协作配置 |

`bin`、`obj`、`dist`、`node_modules`、`tsconfig.tsbuildinfo`、安装包均为生成物，不保留在源码工作区
重新生成见 `README.md` 的构建与测试命令
