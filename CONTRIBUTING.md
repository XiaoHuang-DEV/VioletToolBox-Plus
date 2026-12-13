# 参与开发

先读 [AGENTS.md](AGENTS.md) 的目录路由和 [CONTEXT.md](CONTEXT.md) 的构建管线与门禁，再动代码。

## 约定

- 代码、注释、提交信息用英文；用户可见文案用中文
- 不提交 `bin`、`obj`、`dist`、`node_modules`、安装包、日志和临时调试文件
- 安装包只从 `dist\publish` 构建，不从仓库根目录打包；规则见 [docs/PACKAGING.md](docs/PACKAGING.md)
- 设备写入相关改动先读 [docs/DEVICE-SAFETY.md](docs/DEVICE-SAFETY.md)，并说明失败路径
- 不在代码里写未经实测的设备协议假设；不能验证的行为标为未实测

## 本地检查

```powershell
dotnet build VioletToolBox.sln -c Debug -warnaserror
dotnet build VioletToolBox.sln -c Release -warnaserror
dotnet test tests\VioletToolBox.Tests\VioletToolBox.Tests.csproj -c Debug
dotnet test tests\VioletToolBox.Tests\VioletToolBox.Tests.csproj -c Release

cd frontend
npm run lint
npx tsc --noEmit
npm test
npm run build
```

后端与前端测试全绿后再提交
设备写入路径的改动必须补对应的守卫测试，不能只靠 UI 确认
