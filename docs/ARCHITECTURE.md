# 架构

- WPF 宿主加载 WebView2，WebView2 映射本地 `dist/webui`
- 前端 React 19 + TypeScript，通过 `postMessage` 调 Bridge
- Bridge 按领域分卷，统一入口在 `WebUIWindow.InvokeBridgeAsync`
- `WebUISafety` 集中处理分区守卫、确认词、路径与命令白名单
- EDL、Fastboot、TWRP、Super、Payload 操作在 C# 服务层执行
- `DeviceOperationGate` 串行化所有会写设备或重启设备的操作
- MCP stdio 复用同一 Bridge，`ToolRegistry` 注册 145 个设备与固件工具，`McpMetaTools` 注册 `violet_get_events` 事件查询工具，合计 146 个；`ToolCatalogView` 由同一清单生成桌面端工具目录；破坏性入口统一经过确认词与分区守卫二次校验（涵盖 EDL 分区刷写/擦除、GPT 写入、槽位切换、欧加线刷/FBD 修复/自动恢复、小米线刷、可视刷写写入/擦除/脚本回放、TWRP 写擦、模块安装、文件删除、ADB 卸载、应用管理、AVB 离线重签等）；仅窗口控制、原生文件对话框、界面状态与目录展示类 11 条界面路由保留为桌面专属入口
- 运行时工具路径以 `AppContext.BaseDirectory` 为根，`vendor` 在发布时映射回原相对路径

不在这里展开模块细节，改动前直接读对应源文件与 `docs/DEVICE-SAFETY.md`
