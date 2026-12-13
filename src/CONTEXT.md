# src — 主程序

实现 WPF 宿主、WebUI Bridge 和 EDL、ROM、AVB、MCP 等设备能力。

## 输入

- `frontend/` 的构建产物，由 csproj 的 `BuildWebUI` 目标执行 `npm run build`
- `vendor/` 随包二进制，`assets/` 图标与版本号

## 过程

1. 设备操作先进 `Bridge/` 分卷，统一过 `WebUISafety` 的写入闸与确认词
2. EDL、分区、Super、Payload 的解析各在自己的子目录，不跨层反向调用
3. 界面能看到的错误先经 `BridgeErrorText` 脱敏，再返回前端

## 产出

- `bin/<配置>/net10.0-windows/win-x64/VioletToolBox.exe` 与 `WebUIDist/`

## 检查

`dotnet build VioletToolBox.sln -c Release -warnaserror` 零警告；写入与擦除路径有守卫测试。
