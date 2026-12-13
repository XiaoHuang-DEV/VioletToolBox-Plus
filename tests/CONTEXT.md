# tests — 后端测试

用 xUnit 固定 Bridge 行为、安全门禁、解包结果和设备协议边界。

## 输入

- `src/` 的公开类型与内部可见成员
- `tests/fixtures/` 的测试夹具，AVB 私钥只用于单测

## 过程

1. 新增守卫要同时覆盖拒绝路径和放行路径，不能只测成功分支
2. 协议与格式解析用固定夹具，不依赖真实设备
3. 测试数据里不写真实串号、手机号和设备标识

## 产出

- 测试程序集，不产物入库

## 检查

`dotnet test tests/VioletToolBox.Tests/VioletToolBox.Tests.csproj -c Release` 全绿。
