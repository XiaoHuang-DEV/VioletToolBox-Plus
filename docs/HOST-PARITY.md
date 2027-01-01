# 宿主能力等价（WPF ↔ Avalonia）

记录 Avalonia 桌面宿主与 WPF 宿主在页面 origin、菜单快捷键、视图操作与对话框上的等价范围。业务层、Bridge 与前端不在本文范围。

## 页面 origin

### WPF 宿主

WebView2 通过 `SetVirtualHostNameToFolderMapping("app.violet", WebRoot, DenyCors)` 把打包目录映射为虚拟主机，页面运行在稳定的非 opaque origin `https://app.violet`。相对路径、fetch、localStorage 与 CSP 都以该 origin 为基准。

### Avalonia 宿主（收口前）

直接用 `file://` 加载 `WebUIDist/index.html`，file: 是 opaque origin，相对路径解析、本地存储与跨源行为与 WPF 宿主不一致。

### Avalonia 宿主（收口后）

进程内启动一个仅监听 IPv4 回环地址的静态服务器，页面导航到 `http://127.0.0.1:<随机端口>/<随机前缀>/index.html`，与 WPF 的虚拟主机等价：

- 监听端点固定为 `IPAddress.Loopback`（127.0.0.1），不绑定 `0.0.0.0` 或 IPv6 `::`，局域网与本机其他进程无法经由非回环地址访问
- 端口由系统分配为随机临时端口；路径前缀为每次会话生成的 128 位随机串，会话结束即失效
- 请求必须命中 `/{前缀}/` 路径；Origin 存在时必须精确匹配本实例的回环 origin，Referer 存在时必须匹配回环主机、端口与前缀路径
- 请求路径经规范化后必须落在 WebUIDist 目录内，拒绝绝对路径、父级段、反斜杠与解码后的穿越序列
- 仅响应白名单内的前端资源扩展名（html/js/css/json/svg/ico/png/woff2/otf/ttf/wasm）
- 窗口关闭或释放时关闭监听套接字并终止接收循环，不保留僵尸端口

### 否掉的方案

- 保留 `file://`：opaque origin 无法满足相对路径、localStorage 与 CSP 一致性要求，保留无效
- 自定义 scheme 或 `WebResourceRequested` 拦截：Avalonia WebView 包装层未暴露 scheme 注册能力，事件在 MacOS WKWebView 适配器上没有对应的可靠映射，跨平台行为不成立
- `HttpListener`：在非 Windows 平台上的托管实现不完整，行为不确定；改为原始套接字实现，避免引入平台相关的监听器差异

### 可信白名单

导航与消息入口共用同一套策略（`HostOriginPolicy`）：

- `about:blank`
- 解析在 WebUIDist 目录内的 file: URI
- `https://app.violet`（443 或默认端口）
- 本次会话的回环 origin：http、127.0.0.1、与服务器实际端口精确匹配

回环 origin 不接受 `localhost`、IPv6 回环地址或其他端口；上下文内没有服务器实例时，所有 http origin 一律拒绝。新窗口放行规则不变：仅 http/https 交系统浏览器，file、javascript、data 与自定义 scheme 保持拦截。

## 菜单与快捷键

| 分组 | 菜单项 | 快捷键 | 动作 |
|---|---|---|---|
| 文件 | 重新加载 | 主修饰键 + R | 刷新当前文档 |
| 文件 | 退出 | 主修饰键 + Q | 关闭窗口 |
| 编辑 | 复制 | 主修饰键 + C | 复制当前选择 |
| 编辑 | 粘贴 | 主修饰键 + V | 粘贴到当前输入点 |
| 编辑 | 全选 | 主修饰键 + A | 全选可编辑内容 |
| 视图 | 放大 | 主修饰键 + OemPlus | 缩放系数 +0.1 |
| 视图 | 缩小 | 主修饰键 + OemMinus | 缩放系数 -0.1 |
| 视图 | 重置缩放 | 主修饰键 + D0 | 恢复 1.0 |
| 视图 | 全屏 | 主修饰键 + Shift + F | 切换全屏 |
| 视图 | 开发者工具 | 无 | 包装层未暴露，禁用 |
| 帮助 | 关于 | 无 | 打开关于对话框 |

主修饰键取自平台 `PlatformHotkeyConfiguration.CommandModifiers`：MacOS 为 Command，Windows/Linux 为 Ctrl。MacOS 菜单经 `NativeMenu` 导出到系统菜单栏；Windows/Linux 使用窗口内 `Menu`，停靠在顶部，WebView 占据剩余布局空间。WPF 宿主原本为无边框自绘窗口、没有菜单与加速键，本页是按桌面应用惯例补齐，并非照抄 WPF。

## 缩放

Avalonia WebView 包装层没有暴露原生缩放 API，缩放通过脚本向 `document.documentElement.style.zoom` 注入系数实现，范围 0.5–2.0，步长 0.1。重载后在页面加载完成阶段重新应用当前系数。

取舍：CSS `zoom` 在 Chromium 上触发布局重排；WebKit 对该属性的支持存在，但跨引擎的实际渲染表现未在本环境验证。

## 开发者工具

当前 Avalonia WebView 版本（12.1.2）的公开面只暴露剪贴板相关命令（复制、剪切、粘贴、全选、撤销、重做），没有开发者工具或检查器入口。对应菜单项保持禁用，不静默落空。

## 关于对话框

关于对话框展示应用名与版本号，版本号读取既有 `assets/Version.json`（经 `Core.Host.BuildInfo`），宿主侧不另存版本常量。

## 新增文件

- `src/VioletToolBox.Desktop/Web/HostOriginPolicy.cs`：可信 origin 判定，纯逻辑可单测
- `src/VioletToolBox.Desktop/Web/LoopbackPathGuard.cs`：路径规范化与资源类型映射，纯逻辑可单测
- `src/VioletToolBox.Desktop/Web/LoopbackStaticServer.cs`：回环静态服务器
- `src/VioletToolBox.Desktop/Web/ZoomPolicy.cs`：缩放范围与步长策略，纯逻辑可单测
- `src/VioletToolBox.Desktop/AboutDialog.axaml` / `AboutDialog.axaml.cs`：关于对话框
- `tests/VioletToolBox.Tests/HostOriginPolicyTests.cs`
- `tests/VioletToolBox.Tests/HostLoopbackPathGuardTests.cs`
- `tests/VioletToolBox.Tests/HostZoomPolicyTests.cs`

## 测试

新增宿主层纯逻辑测试 34 个（origin 判定 11、路径与资源守卫 17、缩放策略 6），测试工程按显式 `<Compile Include>` 登记。全量 Release 测试 1807 通过、0 失败。

## 验证记录

- `dotnet build src/VioletToolBox.Desktop -c Release -r osx-arm64`：0 警告 0 错误
- `dotnet build src/VioletToolBox.csproj -c Release -p:EnableWindowsTargeting=true`：0 警告 0 错误
- `dotnet test tests/VioletToolBox.Tests -c Release`：1807 通过、0 失败
- `bash scripts/macos/package-macos.sh --dry-run`：通过，bundle 含 WebUIDist 与 Version.json
- `bash scripts/verify-macos.sh`：六步全部通过

## 未验证项

- MacOS 运行时：本机为 Linux，WKWebView 下回环 origin、CSS zoom、localStorage、菜单导出与快捷键的实际表现尚未在 MacOS 主机验证
- Windows WebView2 适配器上回环静态页面的实际加载与剪贴板命令行为尚未在 Windows 主机验证
- 开发者工具入口在包装层补齐后，视图菜单的禁用项需要对应放开
