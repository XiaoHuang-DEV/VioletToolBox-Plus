# 参与开发

先读 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) 与 [docs/PROJECT_LAYOUT.md](docs/PROJECT_LAYOUT.md) 了解分层与目录职责，再动代码

## 约定

- 代码、注释、提交信息用英文；用户可见文案按简体中文、English、日本語维护
- 不提交 `bin`、`obj`、`dist`、`node_modules`、安装包、日志和临时调试文件
- 安装包只从 `dist\publish` 构建，不从仓库根目录打包；规则见 [docs/PACKAGING.md](docs/PACKAGING.md)
- 设备写入相关改动先读 [docs/DEVICE-SAFETY.md](docs/DEVICE-SAFETY.md)，并说明失败路径
- 不在代码里写未经证实的设备协议假设；无法确认的结论不得写成既定事实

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
node scripts/check-i18n.mjs --strict
node ../scripts/check-i18n-keys.mjs .
```

后端与前端测试全绿后再提交
设备写入路径的改动必须补对应的守卫测试，不能只靠 UI 确认
