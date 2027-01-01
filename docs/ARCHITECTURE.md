# 架构

- WPF 宿主加载 WebView2，WebView2 映射本地 `dist/webui`；宿主窗口只保留窗口装饰、WebView2 初始化、信任边界与 `IWebUIHost` 实现
- 前端 React 19 + TypeScript，通过 `postMessage` 调 Bridge
- 业务层与 Bridge 编译进 `VioletToolBox.Core`，桥接实现在 `src/Bridge/`，统一入口是 `WebUIBridge.InvokeBridgeAsync`
- 两个宿主共用这层能力：`src/VioletToolBox.csproj` 是 Windows 的 WPF 壳，`src/VioletToolBox.Desktop` 是跨平台的 Avalonia 壳，平台差异集中在 `VioletToolBox.Core/Platform`，非 Windows 的 EDL 传输在 `VioletToolBox.Core/Firehose`
- React 产物的构建与复制由 `src/HostWebUI.targets` 统一提供，两个宿主都输出到 `WebUIDist`
- 宿主与业务层之间只有 `IWebUIHost` 一层接口：窗口状态、文件与文件夹对话框、向页面推送 JSON、UI 线程调度；业务代码不出现 WPF、Win32 或 WebView2 类型
- `WebUISafety` 集中处理分区守卫、确认词、路径与命令白名单
- EDL、Fastboot、TWRP、Super、Payload 操作在 C# 服务层执行
- `DeviceOperationGate` 串行化所有会写设备或重启设备的操作
- MCP stdio 复用同一 Bridge，`ToolRegistry` 注册 148 个设备与固件工具，`McpMetaTools` 注册 `violet_get_events` 事件查询工具，合计 149 个；`ToolCatalogView` 由同一清单生成桌面端工具目录；破坏性入口统一经过确认词与分区守卫二次校验（涵盖 EDL 分区刷写/擦除、GPT 写入、槽位切换、欧加线刷/FBD 修复/自动恢复、小米线刷、可视刷写写入/擦除/脚本回放、TWRP 写擦、模块安装、文件删除、ADB 卸载、应用管理、AVB 离线重签等）；仅窗口控制、原生文件对话框、界面状态与目录展示类 11 条界面路由由 `IWebUIHost` 实现，业务层只做转发
- 运行时工具由 `ToolResolver` 按逻辑名解析，查找顺序为应用目录（以 `AppContext.BaseDirectory` 为根，`vendor` 在发布时映射回原相对路径）、用户级工具目录、供给器缓存；`ToolchainProvisioner` 负责下载与校验，桥接路由 `tool.install` 与 MCP 工具 `tool_install` 提供界面与外部入口

不在这里展开模块细节，改动前直接读对应源文件与 `docs/DEVICE-SAFETY.md`
