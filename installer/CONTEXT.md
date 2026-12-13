# installer — 安装包

把 `dist/publish` 剪枝后打成 Inno Setup 安装包。

## 输入

- `dist/publish/`：`build-installer.ps1` 先执行 publish 得到
- `installer/VioletToolBox.iss`：文件清单、排除规则、安装选项
- `assets/logo2.ico`、`LICENSE`、`THIRD_PARTY_NOTICES.md`

## 过程

1. 发布目录只取运行所需文件，排除源码、文档、测试、构建缓存和仓库目录
2. 高通专有工具与便携包不进安装包
3. 用 Inno Setup 6 编译，输出到 `dist/installer/`

## 产出

- `VioletToolBox-<版本>-x64-Setup.exe`、`SHA256SUMS.txt`

## 检查

剪枝断言通过；静默安装后的文件清单与 `dist/publish` 一致，且不含 `.cs`、`.ts`、`.md`、`.pdb`。
