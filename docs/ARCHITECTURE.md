# 架构

- WPF 宿主加载 WebView2，WebView2 映射本地 `dist/webui`
- 前端 React 19 + TypeScript，通过 `postMessage` 调 Bridge
- Bridge 按领域分卷，统一入口在 `WebUIWindow.InvokeBridgeAsync`
- `WebUISafety` 集中处理分区守卫、确认词、路径与命令白名单
- EDL、Fastboot、TWRP、Super、Payload 操作在 C# 服务层执行
- `DeviceOperationGate` 串行化所有会写设备或重启设备的操作
- MCP stdio 复用同一 Bridge，`ToolRegistry` 注册 94 个桥接工具与 `violet_get_events`；只读规划进 MCP，写分区/重启/卸载破坏性入口不进 MCP
- 运行时工具路径以 `AppContext.BaseDirectory` 为根，`vendor` 在发布时映射回原相对路径

不在这里展开模块细节，改动前直接读对应源文件与 `docs/DEVICE-SAFETY.md`
