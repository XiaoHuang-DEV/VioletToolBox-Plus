# 安装包构建

```powershell
powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

脚本只从 `dist\publish` 读取运行时文件，生成：

```text
dist\installer\VioletToolBox-3.2.321-x64-Setup.exe
dist\installer\SHA256SUMS.txt
```

发布边界、排除项和验收步骤见 [docs/PACKAGING.md](../docs/PACKAGING.md)。安装包不包含源码仓库、测试、文档、PDB、XML 文档、多架构运行时或未使用的 vendor 脚本。
